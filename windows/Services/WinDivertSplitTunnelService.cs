using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

/// <summary>
/// Per-application (.exe) split tunneling for Windows using signed WinDivert 2.2.2
/// and IP_UNICAST_IF socket binding over Wintun ("include" mode) or the physical NIC ("exclude" mode).
/// </summary>
public sealed class WinDivertSplitTunnelService : IDisposable
{
    private const int IpUnicastIfOption = 31;
    private const byte ProtoTcp = 6;
    private const byte ProtoUdp = 17;

    private const uint WindivertLayerNetwork = 0;
    private const uint WindivertLayerFlow = 2;
    private const uint WindivertLayerSocket = 3;

    private const byte EventFlowEstablished = 1;
    private const byte EventFlowDeleted = 2;
    private const byte EventSocketBind = 3;
    private const byte EventSocketConnect = 4;
    private const byte EventSocketClose = 7;

    private const ulong FlagSniff = 0x0001;
    private const ulong FlagRecvOnly = 0x0004;

    private const byte AddrFlagOutbound = 0x02;
    private const byte AddrFlagLoopback = 0x04;
    private const byte AddrFlagImpostor = 0x08;
    private const byte AddrFlagIPv6 = 0x10;

    private const uint ShutdownBoth = 3;
    private static readonly IntPtr InvalidHandle = new(-1);

    private const uint ProcessQueryLimitedInfo = 0x1000;
    private const int AfInet = 2;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;

    [StructLayout(LayoutKind.Explicit, Size = 80)]
    private struct WINDIVERT_ADDRESS
    {
        [FieldOffset(0)] public long Timestamp;
        [FieldOffset(8)] public byte Layer;
        [FieldOffset(9)] public byte Event;
        [FieldOffset(10)] public byte Flags;
        [FieldOffset(11)] public byte Reserved1;
        [FieldOffset(12)] public uint Reserved2;

        // Network union view
        [FieldOffset(16)] public uint NetworkIfIdx;
        [FieldOffset(20)] public uint NetworkSubIfIdx;

        // Flow / Socket union view
        [FieldOffset(16)] public ulong FlowEndpointId;
        [FieldOffset(24)] public ulong FlowParentEndpointId;
        [FieldOffset(32)] public uint FlowProcessId;
        [FieldOffset(68)] public ushort FlowLocalPort; // host byte order in Flow/Socket layer
        [FieldOffset(70)] public ushort FlowRemotePort;
        [FieldOffset(72)] public byte FlowProtocol;

        public bool Outbound
        {
            readonly get => (Flags & AddrFlagOutbound) != 0;
            set => Flags = value ? (byte)(Flags | AddrFlagOutbound) : (byte)(Flags & ~AddrFlagOutbound);
        }

        public readonly bool IsIPv6 => (Flags & AddrFlagIPv6) != 0;
        public readonly bool IsLoopback => (Flags & AddrFlagLoopback) != 0;
        public readonly bool IsImpostor => (Flags & AddrFlagImpostor) != 0;
    }

    private sealed class TcpNatEntry
    {
        public uint OrigDstIpNet;
        public ushort OrigDstPortHost;
        public uint ClientIpNet;
        public ushort ClientPortHost;
        public uint IfIdx;
        public uint SubIfIdx;
        public long CreatedTick;
    }

    private sealed class UdpRelayEntry : IDisposable
    {
        public Socket Socket = null!;
        public uint ClientIpNet;
        public ushort ClientPortHost;
        public uint IfIdx;
        public uint SubIfIdx;
        public uint OrigDstIpNet;
        public ushort OrigDstPortHost;
        public long LastActiveTick;

        public void Dispose()
        {
            try { Socket.Close(); } catch { }
            try { Socket.Dispose(); } catch { }
        }
    }

    private static int _resolverInstalled;

    private readonly DiagnosticsService _diag;
    private readonly object _sync = new();

    private CancellationTokenSource? _cts;
    private IntPtr _socketHandle = InvalidHandle;
    private IntPtr _flowHandle = InvalidHandle;
    private IntPtr _netHandle = InvalidHandle;
    private TcpListener? _tcpProxy;
    private ushort _proxyPort;

    private Thread? _socketThread;
    private Thread? _flowThread;
    private Thread? _netThread;
    private Thread? _acceptThread;
    private Thread? _cleanupThread;
    private long _routedTcpCount;
    private long _routedUdpCount;
    private bool _firewallChecked;

    private readonly ConcurrentDictionary<(byte Proto, ushort Port), uint> _flowPids = new();
    private readonly ConcurrentDictionary<uint, string> _pidExeCache = new();
    private readonly ConcurrentDictionary<ushort, TcpNatEntry> _tcpNat = new();
    private readonly ConcurrentDictionary<ushort, UdpRelayEntry> _udpRelays = new();

    private volatile bool _isActive;
    private string _activeMode = "off";
    private int _activeAppCount;
    private string _lastError = string.Empty;

    private bool _includeMode;
    private bool _routeDns;
    private HashSet<string> _selectedApps = new(StringComparer.OrdinalIgnoreCase);
    private int _selfPid;
    private int _openVpnPid;
    private uint _vpnServerIpNet;
    private int _targetIfIdx;
    private IPAddress _targetBindIp = IPAddress.Any;
    private uint _dnsServerNet;

    public bool IsActive => _isActive;
    public string ActiveMode => _activeMode;
    public int ActiveAppCount => _activeAppCount;
    public string LastError => _lastError;
    public long RoutedTcpCount => Interlocked.Read(ref _routedTcpCount);
    public long RoutedUdpCount => Interlocked.Read(ref _routedUdpCount);

    public WinDivertSplitTunnelService(DiagnosticsService diag)
    {
        _diag = diag;
        EnsureDllResolver();
    }

    public static string? FindWinDivertDllPath()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "windivert", "WinDivert.dll");
        if (File.Exists(bundled)) return bundled;

        var devFallback = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "windivert-bin", "WinDivert.dll"));
        if (File.Exists(devFallback)) return devFallback;

        var local = Path.Combine(AppContext.BaseDirectory, "WinDivert.dll");
        if (File.Exists(local)) return local;

        return null;
    }

    public static string NormalizeExePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var clean = path.Trim().Trim('"');
        try
        {
            if (clean.Contains('\\') || clean.Contains('/'))
                return Path.GetFullPath(clean);
        }
        catch { }
        return clean;
    }

    public static bool MatchesSelectedApp(string? exePath, ISet<string> selectedNormalized)
    {
        if (string.IsNullOrWhiteSpace(exePath) || selectedNormalized.Count == 0)
            return false;
        var norm = NormalizeExePath(exePath);
        if (selectedNormalized.Contains(norm))
            return true;
        var fileName = Path.GetFileName(norm);
        return !string.IsNullOrEmpty(fileName) && selectedNormalized.Contains(fileName);
    }

    public static bool IsPrivateOrSpecialIpv4(uint ipHostOrder)
    {
        byte a = (byte)(ipHostOrder >> 24);
        byte b = (byte)((ipHostOrder >> 16) & 0xFF);
        if (a == 0 || a == 10 || a == 127) return true;
        if (a == 169 && b == 254) return true;
        if (a == 172 && b is >= 16 and <= 31) return true;
        if (a == 192 && b == 168) return true;
        if (a == 100 && b is >= 64 and <= 127) return true; // CGNAT
        if (a >= 224) return true; // Multicast & Broadcast
        return false;
    }

    public static int EncodeUnicastIfIndex(int ifIndex) => IPAddress.HostToNetworkOrder(ifIndex);

    public static byte[] BuildIpv4UdpPacket(
        uint srcIpNet,
        ushort srcPortHost,
        uint dstIpNet,
        ushort dstPortHost,
        ReadOnlySpan<byte> payload)
    {
        int totalLen = 20 + 8 + payload.Length;
        var buf = new byte[totalLen];
        buf[0] = 0x45; // IPv4, IHL=5 (20 bytes)
        buf[1] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), (ushort)totalLen);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4, 2), (ushort)Random.Shared.Next(1, 65000));
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(6, 2), 0x4000); // Don't Fragment
        buf[8] = 64; // TTL
        buf[9] = ProtoUdp;
        MemoryMarshal.Write(buf.AsSpan(12, 4), in srcIpNet);
        MemoryMarshal.Write(buf.AsSpan(16, 4), in dstIpNet);

        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(20, 2), srcPortHost);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(22, 2), dstPortHost);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(24, 2), (ushort)(8 + payload.Length));
        // UDP checksum stays 0; caller computes via WinDivertHelperCalcChecksums
        if (payload.Length > 0)
            payload.CopyTo(buf.AsSpan(28));
        return buf;
    }

    public bool Start(
        string mode,
        IEnumerable<string> exePaths,
        bool routeDns,
        string? vpnTunnelIp,
        int openVpnPid,
        string? serverRemoteHost)
    {
        Stop();

        var cleanMode = (mode ?? "off").Trim().ToLowerInvariant();
        if (cleanMode != "include" && cleanMode != "exclude")
        {
            _lastError = string.Empty;
            _activeMode = "off";
            _activeAppCount = 0;
            return false;
        }

        var selected = new HashSet<string>(
            (exePaths ?? Enumerable.Empty<string>())
                .Select(NormalizeExePath)
                .Where(s => !string.IsNullOrEmpty(s)),
            StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0)
        {
            _lastError = string.Empty;
            _activeMode = "off";
            _activeAppCount = 0;
            return false;
        }

        var dllPath = FindWinDivertDllPath();
        if (string.IsNullOrEmpty(dllPath))
        {
            _lastError = "WinDivert binary missing (windivert\\WinDivert.dll).";
            _diag.AppendOpenVpnLog("WARN: Per-App Split Tunnel skipped: " + _lastError);
            return false;
        }

        var (vpnIfIdx, vpnIp, physIfIdx, physIp) = ResolveInterfaces(vpnTunnelIp);
        bool include = cleanMode == "include";
        int targetIf = include ? vpnIfIdx : physIfIdx;
        var targetIp = include ? vpnIp : physIp;

        if (targetIf <= 0 || targetIp == null)
        {
            _lastError = include
                ? "Could not locate active Wintun adapter interface for Per-App VPN."
                : "Could not locate physical network adapter for Per-App Bypass.";
            _diag.AppendOpenVpnLog("WARN: Per-App Split Tunnel skipped: " + _lastError);
            return false;
        }

        uint serverIpNet = ResolveIpv4Net(serverRemoteHost);

        lock (_sync)
        {
            try
            {
                _selfPid = Environment.ProcessId;
                _openVpnPid = openVpnPid;
                _includeMode = include;
                _routeDns = routeDns;
                _selectedApps = selected;
                _targetIfIdx = targetIf;
                _targetBindIp = targetIp;
                _vpnServerIpNet = serverIpNet;
                _dnsServerNet = IPAddressToNet(IPAddress.Parse("1.1.1.1"));

                _flowPids.Clear();
                _pidExeCache.Clear();
                _tcpNat.Clear();
                _udpRelays.Clear();
                Interlocked.Exchange(ref _routedTcpCount, 0);
                Interlocked.Exchange(ref _routedUdpCount, 0);

                EnsureLocalProxyFirewallRule();

                _tcpProxy = new TcpListener(IPAddress.Any, 0);
                _tcpProxy.Start(128);
                _proxyPort = (ushort)((IPEndPoint)_tcpProxy.LocalEndpoint).Port;

                _socketHandle = WinDivertOpen("tcp or udp", WindivertLayerSocket, 101, FlagSniff | FlagRecvOnly);
                _flowHandle = WinDivertOpen("tcp or udp", WindivertLayerFlow, 100, FlagSniff | FlagRecvOnly);
                if (_flowHandle == InvalidHandle || _flowHandle == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException($"WinDivert flow open failed (Win32={err}). Antivirus or driver block?");
                }

                // Filter out loopback, impostor packets, and already-proxied destination localhost to keep stack fast
                string netFilter = $"outbound and (tcp or udp) and !loopback and !impostor and ip";
                if (include)
                    netFilter = "outbound and (tcp or udp) and !loopback and !impostor";

                _netHandle = WinDivertOpen(netFilter, WindivertLayerNetwork, 0, 0);
                if (_netHandle == InvalidHandle || _netHandle == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException($"WinDivert network open failed (Win32={err}). Antivirus or admin issue?");
                }

                _cts = new CancellationTokenSource();
                var token = _cts.Token;

                if (_socketHandle != InvalidHandle && _socketHandle != IntPtr.Zero)
                    _socketThread = new Thread(() => RunFlowOrSocketLoop(_socketHandle, token)) { IsBackground = true, Name = "Minab-WD-Socket" };
                _flowThread = new Thread(() => RunFlowOrSocketLoop(_flowHandle, token)) { IsBackground = true, Name = "Minab-WD-Flow" };
                _netThread = new Thread(() => RunNetLoop(token)) { IsBackground = true, Name = "Minab-WD-Net" };
                _acceptThread = new Thread(() => RunAcceptLoop(token)) { IsBackground = true, Name = "Minab-WD-Accept" };
                _cleanupThread = new Thread(() => RunCleanupLoop(token)) { IsBackground = true, Name = "Minab-WD-Cleanup" };

                _isActive = true;
                _activeMode = cleanMode;
                _activeAppCount = selected.Count;
                _lastError = string.Empty;

                _socketThread?.Start();
                _flowThread.Start();
                _netThread.Start();
                _acceptThread.Start();
                _cleanupThread.Start();

                _diag.AppendOpenVpnLog($"Per-App Split Tunnel active ({cleanMode}, {selected.Count} app(s), target IfIdx={targetIf} {targetIp}, proxyPort={_proxyPort}).");
                return true;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _diag.AppendOpenVpnLog("WARN: Per-App Split Tunnel failed to start: " + ex.Message);
                StopLocked();
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            bool wasActive = _isActive;
            StopLocked();
            if (wasActive)
                _diag.AppendOpenVpnLog("Per-App Split Tunnel stopped.");
        }
    }

    private void StopLocked()
    {
        _isActive = false;
        _activeMode = "off";
        _activeAppCount = 0;
        Interlocked.Exchange(ref _routedTcpCount, 0);
        Interlocked.Exchange(ref _routedUdpCount, 0);

        try { _cts?.Cancel(); } catch { }
        try { _tcpProxy?.Stop(); } catch { }
        _tcpProxy = null;

        if (_netHandle != InvalidHandle && _netHandle != IntPtr.Zero)
        {
            try { WinDivertShutdown(_netHandle, ShutdownBoth); } catch { }
            try { WinDivertClose(_netHandle); } catch { }
            _netHandle = InvalidHandle;
        }
        if (_socketHandle != InvalidHandle && _socketHandle != IntPtr.Zero)
        {
            try { WinDivertShutdown(_socketHandle, ShutdownBoth); } catch { }
            try { WinDivertClose(_socketHandle); } catch { }
            _socketHandle = InvalidHandle;
        }
        if (_flowHandle != InvalidHandle && _flowHandle != IntPtr.Zero)
        {
            try { WinDivertShutdown(_flowHandle, ShutdownBoth); } catch { }
            try { WinDivertClose(_flowHandle); } catch { }
            _flowHandle = InvalidHandle;
        }

        foreach (var kv in _udpRelays)
            kv.Value.Dispose();
        _udpRelays.Clear();
        _tcpNat.Clear();
        _flowPids.Clear();

        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    private void RunFlowOrSocketLoop(IntPtr handle, CancellationToken ct)
    {
        var pkt = new byte[256];
        var addr = new WINDIVERT_ADDRESS();
        while (!ct.IsCancellationRequested && handle != InvalidHandle)
        {
            if (!WinDivertRecv(handle, pkt, (uint)pkt.Length, out _, ref addr))
                break;

            if (addr.FlowLocalPort == 0) continue;
            var key = (addr.FlowProtocol, addr.FlowLocalPort);
            if (addr.Event == EventFlowEstablished ||
                addr.Event == EventSocketBind ||
                addr.Event == EventSocketConnect)
            {
                if (addr.FlowProcessId > 0)
                    _flowPids[key] = addr.FlowProcessId;
            }
            else if (addr.Event == EventFlowDeleted || addr.Event == EventSocketClose)
            {
                _flowPids.TryRemove(key, out _);
            }
        }
    }

    private void EnsureLocalProxyFirewallRule()
    {
        if (_firewallChecked) return;
        _firewallChecked = true;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            using var chk = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = "advfirewall firewall show rule name=\"MinabOpenVPN Per-App Proxy\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            var outStr = chk?.StandardOutput.ReadToEnd() ?? "";
            chk?.WaitForExit(1500);
            if (chk?.ExitCode == 0 && outStr.Contains(exe, StringComparison.OrdinalIgnoreCase))
                return;

            _ = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = "advfirewall firewall delete rule name=\"MinabOpenVPN Per-App Proxy\"",
                UseShellExecute = false,
                CreateNoWindow = true
            })?.WaitForExit(1500);

            _ = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"advfirewall firewall add rule name=\"MinabOpenVPN Per-App Proxy\" dir=in action=allow program=\"{exe}\" enable=yes profile=any",
                UseShellExecute = false,
                CreateNoWindow = true
            })?.WaitForExit(1500);
        }
        catch { }
    }

    private unsafe void RunNetLoop(CancellationToken ct)
    {
        var packet = new byte[65536];
        var addr = new WINDIVERT_ADDRESS();
        while (!ct.IsCancellationRequested && _netHandle != InvalidHandle)
        {
            if (!WinDivertRecv(_netHandle, packet, (uint)packet.Length, out uint len, ref addr))
                break;

            if (len < 20)
            {
                WinDivertSend(_netHandle, packet, len, out _, ref addr);
                continue;
            }

            if (addr.IsIPv6)
            {
                // In include mode, block IPv6 outbound from selected apps so browsers fall back to IPv4 tunnel
                if (_includeMode && ShouldDivertIpv6Packet(packet, (int)len))
                    continue;
                WinDivertSend(_netHandle, packet, len, out _, ref addr);
                continue;
            }

            byte ihl = (byte)((packet[0] & 0x0F) * 4);
            if (ihl < 20 || len < ihl + 8)
            {
                WinDivertSend(_netHandle, packet, len, out _, ref addr);
                continue;
            }

            byte proto = packet[9];
            uint srcIpNet = MemoryMarshal.Read<uint>(packet.AsSpan(12, 4));
            uint dstIpNet = MemoryMarshal.Read<uint>(packet.AsSpan(16, 4));
            ushort srcPortHost = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(ihl, 2));
            ushort dstPortHost = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(ihl + 2, 2));

            if (proto == ProtoTcp)
            {
                // Return stream from local TCP proxy -> restore original server 4-tuple and deliver inbound to client
                if (srcPortHost == _proxyPort && _tcpNat.TryGetValue(dstPortHost, out var nat))
                {
                    MemoryMarshal.Write(packet.AsSpan(12, 4), in nat.OrigDstIpNet);
                    MemoryMarshal.Write(packet.AsSpan(16, 4), in nat.ClientIpNet);
                    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(ihl, 2), nat.OrigDstPortHost);

                    addr.Outbound = false;
                    addr.NetworkIfIdx = nat.IfIdx;
                    addr.NetworkSubIfIdx = nat.SubIfIdx;
                    WinDivertHelperCalcChecksums(packet, len, ref addr, 0);
                    WinDivertSend(_netHandle, packet, len, out _, ref addr);
                    continue;
                }

                // Skip traffic to OpenVPN server or private/local LANs
                if (dstIpNet == _vpnServerIpNet || IsPrivateOrSpecialIpv4(IPToHostOrder(dstIpNet)))
                {
                    WinDivertSend(_netHandle, packet, len, out _, ref addr);
                    continue;
                }

                bool fastMatch = _tcpNat.TryGetValue(srcPortHost, out var existingNat) &&
                                 existingNat.OrigDstIpNet == dstIpNet &&
                                 existingNat.OrigDstPortHost == dstPortHost;

                if (dstPortHost != _proxyPort && (fastMatch || ShouldDivertFlow(ProtoTcp, srcPortHost)))
                {
                    if (!fastMatch)
                    {
                        _tcpNat[srcPortHost] = new TcpNatEntry
                        {
                            OrigDstIpNet = dstIpNet,
                            OrigDstPortHost = dstPortHost,
                            ClientIpNet = srcIpNet,
                            ClientPortHost = srcPortHost,
                            IfIdx = addr.NetworkIfIdx,
                            SubIfIdx = addr.NetworkSubIfIdx,
                            CreatedTick = Environment.TickCount64
                        };
                        Interlocked.Increment(ref _routedTcpCount);
                    }

                    // Reflect to local proxy (streamdump pattern): swap src <-> dst, set dstPort=_proxyPort, Outbound=false
                    MemoryMarshal.Write(packet.AsSpan(12, 4), in dstIpNet);
                    MemoryMarshal.Write(packet.AsSpan(16, 4), in srcIpNet);
                    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(ihl + 2, 2), _proxyPort);

                    addr.Outbound = false;
                    WinDivertHelperCalcChecksums(packet, len, ref addr, 0);
                    WinDivertSend(_netHandle, packet, len, out _, ref addr);
                    continue;
                }

                WinDivertSend(_netHandle, packet, len, out _, ref addr);
                continue;
            }

            if (proto == ProtoUdp)
            {
                bool isDns = dstPortHost == 53;
                bool skipSpecial = dstIpNet == _vpnServerIpNet ||
                                   (!isDns && IsPrivateOrSpecialIpv4(IPToHostOrder(dstIpNet)));
                bool divertUdp = !skipSpecial && (ShouldDivertFlow(ProtoUdp, srcPortHost) ||
                                 (isDns && _includeMode && _routeDns && IsSystemDnsClientFlow(srcPortHost)));
                if (divertUdp)
                {
                    int udpLen = (int)len - (ihl + 8);
                    if (udpLen >= 0)
                    {
                        Interlocked.Increment(ref _routedUdpCount);
                        ForwardUdpDatagram(
                            srcIpNet, srcPortHost, dstIpNet, dstPortHost,
                            addr.NetworkIfIdx, addr.NetworkSubIfIdx,
                            packet.AsSpan(ihl + 8, udpLen));
                        continue; // dropped from original path
                    }
                }
            }

            WinDivertSend(_netHandle, packet, len, out _, ref addr);
        }
    }

    private bool ShouldDivertIpv6Packet(byte[] packet, int len)
    {
        if (len < 48) return false;
        byte nextHdr = packet[6];
        if (nextHdr != ProtoTcp && nextHdr != ProtoUdp) return false;
        ushort srcPortHost = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(40, 2));
        return ShouldDivertFlow(nextHdr, srcPortHost);
    }

    private bool ShouldDivertFlow(byte proto, ushort localPortHost)
    {
        if (!_isActive || _selectedApps.Count == 0) return false;
        uint pid = ResolveProcessId(proto, localPortHost);
        if (pid == 0 || pid == 4 || pid == _selfPid || (_openVpnPid > 0 && pid == _openVpnPid))
            return false;

        var exe = GetProcessExePath(pid);
        return MatchesSelectedApp(exe, _selectedApps);
    }

    private bool IsSystemDnsClientFlow(ushort localPortHost)
    {
        if (!_isActive || _selectedApps.Count == 0) return false;
        uint pid = ResolveProcessId(ProtoUdp, localPortHost);
        if (pid == 0 || pid == 4 || pid == _selfPid || (_openVpnPid > 0 && pid == _openVpnPid))
            return false;
        var exe = GetProcessExePath(pid);
        return !string.IsNullOrEmpty(exe) &&
               Path.GetFileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase);
    }

    private uint ResolveProcessId(byte proto, ushort localPortHost)
    {
        if (_flowPids.TryGetValue((proto, localPortHost), out uint pid) && pid > 0)
            return pid;

        pid = LookupPortPidFromIpHelper(proto, localPortHost);
        if (pid > 0)
            _flowPids[(proto, localPortHost)] = pid;
        return pid;
    }

    private string? GetProcessExePath(uint pid)
    {
        if (_pidExeCache.TryGetValue(pid, out var cached))
            return string.IsNullOrEmpty(cached) ? null : cached;

        string path = string.Empty;
        IntPtr hProc = OpenProcess(ProcessQueryLimitedInfo, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(512);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref size) && size > 0)
                    path = NormalizeExePath(sb.ToString(0, (int)size));
            }
            catch { }
            finally
            {
                CloseHandle(hProc);
            }
        }
        _pidExeCache[pid] = path;
        return string.IsNullOrEmpty(path) ? null : path;
    }

    private void RunAcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                var listener = _tcpProxy;
                if (listener == null) break;
                client = listener.AcceptTcpClient();
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }
            _ = Task.Run(() => HandleTcpConnectionAsync(client, ct), ct);
        }
    }

    private async Task HandleTcpConnectionAsync(TcpClient localClient, CancellationToken ct)
    {
        using (localClient)
        {
            localClient.NoDelay = true;
            if (localClient.Client.RemoteEndPoint is not IPEndPoint clientEp) return;
            ushort clientPortHost = (ushort)clientEp.Port;
            if (!_tcpNat.TryGetValue(clientPortHost, out var nat)) return;

            var remoteIp = new IPAddress(BitConverter.GetBytes(nat.OrigDstIpNet));
            using var outbound = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                outbound.NoDelay = true;
                outbound.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IpUnicastIfOption, EncodeUnicastIfIndex(_targetIfIdx));
                outbound.Bind(new IPEndPoint(_targetBindIp, 0));
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(12000);
                await outbound.ConnectAsync(new IPEndPoint(remoteIp, nat.OrigDstPortHost), connectCts.Token);
            }
            catch
            {
                _tcpNat.TryRemove(clientPortHost, out _);
                return;
            }

            using var localStream = localClient.GetStream();
            using var remoteStream = new NetworkStream(outbound, ownsSocket: false);
            try
            {
                var t1 = localStream.CopyToAsync(remoteStream, 16384, ct);
                var t2 = remoteStream.CopyToAsync(localStream, 16384, ct);
                await Task.WhenAny(t1, t2);
            }
            catch { }
            finally
            {
                _tcpNat.TryRemove(clientPortHost, out _);
            }
        }
    }

    private void ForwardUdpDatagram(
        uint clientIpNet,
        ushort clientPortHost,
        uint origDstIpNet,
        ushort origDstPortHost,
        uint ifIdx,
        uint subIfIdx,
        ReadOnlySpan<byte> payload)
    {
        uint sendDstNet = origDstIpNet;
        ushort sendDstPort = origDstPortHost;
        if (_includeMode && _routeDns && origDstPortHost == 53)
            sendDstNet = _dnsServerNet;

        var entry = _udpRelays.GetOrAdd(clientPortHost, port =>
        {
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IpUnicastIfOption, EncodeUnicastIfIndex(_targetIfIdx));
            sock.Bind(new IPEndPoint(_targetBindIp, 0));
            var created = new UdpRelayEntry
            {
                Socket = sock,
                ClientIpNet = clientIpNet,
                ClientPortHost = port,
                IfIdx = ifIdx,
                SubIfIdx = subIfIdx,
                OrigDstIpNet = origDstIpNet,
                OrigDstPortHost = origDstPortHost,
                LastActiveTick = Environment.TickCount64
            };
            _ = Task.Run(() => PumpUdpRepliesAsync(created));
            return created;
        });

        entry.LastActiveTick = Environment.TickCount64;
        entry.OrigDstIpNet = origDstIpNet;
        entry.OrigDstPortHost = origDstPortHost;

        var ep = new IPEndPoint(new IPAddress(BitConverter.GetBytes(sendDstNet)), sendDstPort);
        try
        {
            entry.Socket.SendTo(payload.ToArray(), SocketFlags.None, ep);
        }
        catch
        {
            if (_udpRelays.TryRemove(clientPortHost, out var dead))
                dead.Dispose();
        }
    }

    private async Task PumpUdpRepliesAsync(UdpRelayEntry entry)
    {
        var recvBuf = new byte[65536];
        EndPoint anyRemote = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (_isActive && _netHandle != InvalidHandle)
            {
                var res = await entry.Socket.ReceiveFromAsync(recvBuf, SocketFlags.None, anyRemote);
                if (res.ReceivedBytes <= 0 || !_isActive || _netHandle == InvalidHandle) break;

                entry.LastActiveTick = Environment.TickCount64;
                var senderEp = (IPEndPoint)res.RemoteEndPoint;
                uint srcIpNet = entry.OrigDstPortHost == 53 && _includeMode && _routeDns
                    ? entry.OrigDstIpNet
                    : IPAddressToNet(senderEp.Address);
                ushort srcPortHost = (ushort)senderEp.Port;

                var raw = BuildIpv4UdpPacket(
                    srcIpNet, srcPortHost,
                    entry.ClientIpNet, entry.ClientPortHost,
                    recvBuf.AsSpan(0, res.ReceivedBytes));

                var addr = new WINDIVERT_ADDRESS
                {
                    Layer = (byte)WindivertLayerNetwork,
                    Outbound = false,
                    NetworkIfIdx = entry.IfIdx,
                    NetworkSubIfIdx = entry.SubIfIdx
                };
                WinDivertHelperCalcChecksums(raw, (uint)raw.Length, ref addr, 0);
                WinDivertSend(_netHandle, raw, (uint)raw.Length, out _, ref addr);
            }
        }
        catch { }
        finally
        {
            if (_udpRelays.TryRemove(entry.ClientPortHost, out var removed))
                removed.Dispose();
        }
    }

    private void RunCleanupLoop(CancellationToken ct)
    {
        while (!ct.WaitHandle.WaitOne(15000))
        {
            long now = Environment.TickCount64;
            foreach (var kv in _udpRelays)
            {
                if (now - kv.Value.LastActiveTick > 60000 && _udpRelays.TryRemove(kv.Key, out var stale))
                    stale.Dispose();
            }
            if (_pidExeCache.Count > 512)
                _pidExeCache.Clear();
        }
    }

    private static (int VpnIfIdx, IPAddress? VpnIp, int PhysIfIdx, IPAddress? PhysIp) ResolveInterfaces(string? vpnTunnelIp)
    {
        int vpnIfIdx = 0;
        IPAddress? vpnIp = null;
        int physIfIdx = 0;
        IPAddress? physIp = null;
        IPAddress? parsedTunnel = null;
        if (!string.IsNullOrWhiteSpace(vpnTunnelIp))
            IPAddress.TryParse(vpnTunnelIp.Trim(), out parsedTunnel);

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            var props = nic.GetIPProperties();
            int idx;
            try { idx = props.GetIPv4Properties()?.Index ?? 0; }
            catch { continue; }
            if (idx <= 0) continue;

            var ip = props.UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork &&
                                     !IPAddress.IsLoopback(u.Address) &&
                                     !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                ?.Address;
            if (ip == null) continue;

            if (AppController.IsVirtualVpnInterface(nic))
            {
                var desc = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                if ((parsedTunnel != null && ip.Equals(parsedTunnel)) ||
                    (vpnIfIdx == 0 && (desc.Contains("wintun") || desc.Contains("openvpn") || desc.Contains("tap-windows"))))
                {
                    vpnIfIdx = idx;
                    vpnIp = ip;
                }
            }
            else
            {
                bool hasGw = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                if (physIfIdx == 0 || hasGw)
                {
                    physIfIdx = idx;
                    physIp = ip;
                }
            }
        }
        return (vpnIfIdx, vpnIp, physIfIdx, physIp);
    }

    private static uint ResolveIpv4Net(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return 0;
        try
        {
            if (IPAddress.TryParse(host.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                return IPAddressToNet(ip);
            var addrs = Dns.GetHostAddresses(host.Trim());
            var v4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return v4 != null ? IPAddressToNet(v4) : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static uint IPAddressToNet(IPAddress ip) =>
        MemoryMarshal.Read<uint>(ip.GetAddressBytes());

    private static uint IPToHostOrder(uint ipNet) =>
        BinaryPrimitives.ReverseEndianness(ipNet);

    private static uint LookupPortPidFromIpHelper(byte proto, ushort localPortHost)
    {
        ushort wantNetPort = (ushort)IPAddress.HostToNetworkOrder((short)localPortHost);
        int bufSize = 0;
        if (proto == ProtoTcp)
        {
            _ = GetExtendedTcpTable(IntPtr.Zero, ref bufSize, false, AfInet, TcpTableOwnerPidAll, 0);
            if (bufSize <= 0) return 0;
            IntPtr mem = Marshal.AllocHGlobal(bufSize);
            try
            {
                if (GetExtendedTcpTable(mem, ref bufSize, false, AfInet, TcpTableOwnerPidAll, 0) != 0)
                    return 0;
                int count = Marshal.ReadInt32(mem);
                IntPtr rowPtr = IntPtr.Add(mem, 4);
                for (int i = 0; i < count; i++)
                {
                    // MIB_TCPROW_OWNER_PID: state(0), localAddr(4), localPort(8), remoteAddr(12), remotePort(16), owningPid(20)
                    ushort rowPort = (ushort)Marshal.ReadInt32(rowPtr, 8);
                    if (rowPort == wantNetPort)
                        return (uint)Marshal.ReadInt32(rowPtr, 20);
                    rowPtr = IntPtr.Add(rowPtr, 24);
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }
        else if (proto == ProtoUdp)
        {
            _ = GetExtendedUdpTable(IntPtr.Zero, ref bufSize, false, AfInet, UdpTableOwnerPid, 0);
            if (bufSize <= 0) return 0;
            IntPtr mem = Marshal.AllocHGlobal(bufSize);
            try
            {
                if (GetExtendedUdpTable(mem, ref bufSize, false, AfInet, UdpTableOwnerPid, 0) != 0)
                    return 0;
                int count = Marshal.ReadInt32(mem);
                IntPtr rowPtr = IntPtr.Add(mem, 4);
                for (int i = 0; i < count; i++)
                {
                    // MIB_UDPROW_OWNER_PID: localAddr(0), localPort(4), owningPid(8)
                    ushort rowPort = (ushort)Marshal.ReadInt32(rowPtr, 4);
                    if (rowPort == wantNetPort)
                        return (uint)Marshal.ReadInt32(rowPtr, 8);
                    rowPtr = IntPtr.Add(rowPtr, 12);
                }
            }
            finally { Marshal.FreeHGlobal(mem); }
        }
        return 0;
    }

    private static void EnsureDllResolver()
    {
        if (Interlocked.Exchange(ref _resolverInstalled, 1) != 0) return;
        NativeLibrary.SetDllImportResolver(typeof(WinDivertSplitTunnelService).Assembly, ResolveNative);
    }

    private static IntPtr ResolveNative(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("WinDivert.dll", StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;
        var path = FindWinDivertDllPath();
        if (path != null && NativeLibrary.TryLoad(path, out var handle))
            return handle;
        return IntPtr.Zero;
    }

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "WinDivertOpen", SetLastError = true)]
    private static extern IntPtr WinDivertOpen(
        [MarshalAs(UnmanagedType.LPStr)] string filter,
        uint layer,
        short priority,
        ulong flags);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "WinDivertRecv", SetLastError = true)]
    private static extern bool WinDivertRecv(
        IntPtr handle,
        byte[] pPacket,
        uint packetLen,
        out uint pRecvLen,
        ref WINDIVERT_ADDRESS pAddr);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "WinDivertSend", SetLastError = true)]
    private static extern bool WinDivertSend(
        IntPtr handle,
        byte[] pPacket,
        uint packetLen,
        out uint pSendLen,
        ref WINDIVERT_ADDRESS pAddr);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "WinDivertShutdown", SetLastError = true)]
    private static extern bool WinDivertShutdown(IntPtr handle, uint how);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "WinDivertClose", SetLastError = true)]
    private static extern bool WinDivertClose(IntPtr handle);

    [DllImport("WinDivert.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "WinDivertHelperCalcChecksums", SetLastError = true)]
    private static extern bool WinDivertHelperCalcChecksums(
        byte[] pPacket,
        uint packetLen,
        ref WINDIVERT_ADDRESS pAddr,
        ulong flags);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public void Dispose() => Stop();
}
