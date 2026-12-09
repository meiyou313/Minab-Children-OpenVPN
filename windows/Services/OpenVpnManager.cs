using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public sealed class OpenVpnManager : IDisposable
{
    private readonly StorageService _storage;
    private readonly DiagnosticsService _diag;
    private readonly object _stateLock = new();

    private Process? _proc;
    private TcpClient? _mgmtClient;
    private StreamWriter? _mgmtWriter;
    private CancellationTokenSource? _sessionCts;
    private string? _tempOvpnPath;
    private long _sessionSeq;
    private long _lastInBytes;
    private long _lastOutBytes;
    private long _connectedSinceMs;
    private string _assignedTunnelIp = string.Empty;
    private string _statusDetail = string.Empty;
    private volatile bool _userStopped;
    private volatile bool _isRealTestSession;

    // Speed sampling & 3-horizon ring buffers (Minute @1s, 5-Min @5s, Hour @60s)
    private readonly List<TrafficPoint> _buf1Min = new();
    private readonly List<TrafficPoint> _buf5Min = new();
    private readonly List<TrafficPoint> _bufHour = new();
    private long _acc5In, _acc5Out;
    private int _cnt5;
    private long _acc60In, _acc60Out;
    private int _cnt60;
    private long _curDownBps;
    private long _curUpBps;

    public VpnConnectState State { get; private set; } = VpnConnectState.Disconnected;
    public string ActiveProfileUuid { get; private set; } = string.Empty;
    public string ActiveProfileName { get; private set; } = string.Empty;
    public string ActiveRemoteHost { get; private set; } = string.Empty;
    public int ActiveOpenVpnPid
    {
        get { lock (_stateLock) return _proc?.Id ?? 0; }
    }
    public string AssignedTunnelIp => _assignedTunnelIp;
    public long ConnectedSinceMs => _connectedSinceMs;
    public long TotalDownBytes => _lastInBytes;
    public long TotalUpBytes => _lastOutBytes;
    public long CurrentDownBps => _curDownBps;
    public long CurrentUpBps => _curUpBps;
    public string StatusDetail => _statusDetail;

    public event Action? StateChanged;
    public event Action<long, long, long, long, long>? TrafficUpdated;
    public event Action<string, bool>? UnexpectedDrop; // uuid, wasCleanFail

    public OpenVpnManager(StorageService storage, DiagnosticsService diag)
    {
        _storage = storage;
        _diag = diag;
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(id);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RestartElevated(string? pendingArgs = null)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                Arguments = pendingArgs ?? string.Empty
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public string? FindOpenVpnExecutable()
    {
        var custom = _storage.LoadSettings().CustomOpenVpnPath?.Trim();
        if (!string.IsNullOrEmpty(custom) && File.Exists(custom))
            return custom;

        var bundled = Path.Combine(AppContext.BaseDirectory, "openvpn", "openvpn.exe");
        if (File.Exists(bundled)) return bundled;

        var devFallback = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "openvpn-bin", "openvpn.exe"));
        if (File.Exists(devFallback)) return devFallback;

        var progFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenVPN", "bin", "openvpn.exe");
        if (File.Exists(progFiles)) return progFiles;

        return null;
    }

    public string GetOpenVpnVersionLabel()
    {
        var exe = FindOpenVpnExecutable();
        if (string.IsNullOrEmpty(exe)) return "Not found";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return "OpenVPN";
            var firstLine = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(1500);
            var idx = firstLine.IndexOf(" Windows", StringComparison.OrdinalIgnoreCase);
            return idx > 0 ? firstLine[..idx].Trim() : firstLine.Trim();
        }
        catch
        {
            return "OpenVPN 2.6";
        }
    }

    public async Task<string> RunOpenSslSpeedAsync(CancellationToken ct = default)
    {
        var ovpnExe = FindOpenVpnExecutable();
        if (string.IsNullOrEmpty(ovpnExe))
            return "OpenVPN / OpenSSL binary not found.";
        var dir = Path.GetDirectoryName(ovpnExe) ?? "";
        var openssl = Path.Combine(dir, "openssl.exe");
        if (!File.Exists(openssl))
            return "openssl.exe not found next to openvpn.exe.";

        var psi = new ProcessStartInfo
        {
            FileName = openssl,
            Arguments = "speed -seconds 2 aes-128-gcm chacha20-poly1305",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc == null) return "Failed to start openssl.exe";
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
    }

    public async Task ConnectAsync(VpnProfile profile, bool isRealTestSession = false)
    {
        if (!IsAdministrator())
        {
            _statusDetail = "Administrator permission required";
            _diag.AppendOpenVpnLog("ERR: Cannot open Wintun adapter without Administrator privileges.");
            State = VpnConnectState.Disconnected;
            StateChanged?.Invoke();
            return;
        }

        var exe = FindOpenVpnExecutable();
        if (string.IsNullOrEmpty(exe))
        {
            _statusDetail = "openvpn.exe not found";
            _diag.AppendOpenVpnLog("ERR: openvpn.exe binary missing.");
            State = VpnConnectState.Disconnected;
            StateChanged?.Invoke();
            return;
        }

        await DisconnectInternalAsync(userInitiated: false, waitExit: true);

        long mySeq;
        lock (_stateLock)
        {
            _sessionSeq++;
            mySeq = _sessionSeq;
            _userStopped = false;
            _isRealTestSession = isRealTestSession;
            ActiveProfileUuid = profile.Uuid;
            ActiveProfileName = profile.Name;
            ActiveRemoteHost = profile.PrimaryRemoteHost;
            _assignedTunnelIp = string.Empty;
            _statusDetail = "Starting OpenVPN...";
            _lastInBytes = 0;
            _lastOutBytes = 0;
            _curDownBps = 0;
            _curUpBps = 0;
            _connectedSinceMs = 0;
            State = VpnConnectState.Connecting;
        }
        StateChanged?.Invoke();

        int mgmtPort = ReserveFreeLoopbackPort();
        var runtimeDir = Path.Combine(_storage.DataDir, "runtime");
        Directory.CreateDirectory(runtimeDir);
        var ovpnPath = Path.Combine(runtimeDir, $"minab_{mySeq}.ovpn");
        var settings = _storage.LoadSettings();
        bool includeOnlySplit = !isRealTestSession &&
                                string.Equals(settings.PerAppMode, "include", StringComparison.OrdinalIgnoreCase) &&
                                settings.PerAppPaths.Count > 0;
        var runtimeConfig = OvpnParser.BuildRuntimeOvpn(profile, mgmtPort, null, settings.BypassRoutes, includeOnlySplit);
        await File.WriteAllTextAsync(ovpnPath, runtimeConfig, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        CancellationTokenSource cts;
        lock (_stateLock)
        {
            if (mySeq != _sessionSeq || _userStopped)
            {
                TryDeleteFile(ovpnPath);
                return;
            }
            _tempOvpnPath = ovpnPath;
            _sessionCts = new CancellationTokenSource();
            cts = _sessionCts;
        }

        _diag.Breadcrumb($"CONNECT {profile.Name} ({profile.PrimaryRemoteHost}:{profile.PrimaryRemotePort})");
        _diag.AppendOpenVpnLog($"Starting {profile.Name} via {Path.GetFileName(exe)} (Wintun)...");

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = $"--config \"{ovpnPath}\"",
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            _diag.AppendOpenVpnLog($"ERR: Failed to launch openvpn.exe: {ex.Message}");
            try { cts.Dispose(); } catch { }
            lock (_stateLock) { if (_sessionCts == cts) _sessionCts = null; }
            try { proc.Dispose(); } catch { }
            CleanupSession(mySeq, clearUuid: true, transitionDisconnected: true);
            return;
        }

        lock (_stateLock)
        {
            if (mySeq != _sessionSeq || _userStopped)
            {
                KillProcessSafe(proc);
                if (_sessionCts == cts) _sessionCts = null;
                CleanupSession(mySeq, clearUuid: true, transitionDisconnected: true);
                try { cts.Dispose(); } catch { }
                return;
            }
            _proc = proc;
        }

        _ = Task.Run(() => PumpProcessStreamAsync(proc.StandardOutput, mySeq, "OVPN"));
        _ = Task.Run(() => PumpProcessStreamAsync(proc.StandardError, mySeq, "OVPN-ERR"));
        _ = Task.Run(() => RunManagementLoopAsync(proc, profile, mgmtPort, mySeq, cts));
    }

    public async Task DisconnectAsync(bool userInitiated = true, bool waitExit = false)
    {
        await DisconnectInternalAsync(userInitiated, waitExit: waitExit);
    }

    private async Task DisconnectInternalAsync(bool userInitiated, bool waitExit)
    {
        Process? procToStop;
        StreamWriter? writerToUse;
        CancellationTokenSource? ctsToCancel;
        long seqSnapshot;

        lock (_stateLock)
        {
            if (userInitiated)
                _userStopped = true;
            _sessionSeq++;
            seqSnapshot = _sessionSeq;
            procToStop = _proc;
            writerToUse = _mgmtWriter;
            ctsToCancel = _sessionCts;

            if (State == VpnConnectState.Disconnected && procToStop == null)
            {
                ActiveProfileUuid = string.Empty;
                ActiveProfileName = string.Empty;
                return;
            }

            State = VpnConnectState.Disconnecting;
            _statusDetail = "Disconnecting...";
        }
        StateChanged?.Invoke();
        _diag.Breadcrumb("DISCONNECT requested");

        if (writerToUse != null)
        {
            try
            {
                await writerToUse.WriteLineAsync("signal SIGTERM");
                await writerToUse.FlushAsync();
            }
            catch
            {
            }
        }

        try { ctsToCancel?.Cancel(); } catch { }

        async Task WatchdogAndCleanupAsync()
        {
            if (procToStop != null)
            {
                try
                {
                    int watchdogMs = waitExit ? 1500 : 1200;
                    using var wd = new CancellationTokenSource(watchdogMs);
                    await procToStop.WaitForExitAsync(wd.Token);
                }
                catch
                {
                    KillProcessSafe(procToStop);
                }
                finally
                {
                    try { procToStop.Dispose(); } catch { }
                }
            }

            lock (_stateLock)
            {
                if (_proc == procToStop) _proc = null;
                CloseMgmtLocked();
                TryDeleteFile(_tempOvpnPath);
                _tempOvpnPath = null;
                if (_sessionSeq == seqSnapshot || userInitiated)
                {
                    State = VpnConnectState.Disconnected;
                    ActiveProfileUuid = string.Empty;
                    ActiveProfileName = string.Empty;
                    _assignedTunnelIp = string.Empty;
                    _connectedSinceMs = 0;
                    _curDownBps = 0;
                    _curUpBps = 0;
                    _statusDetail = string.Empty;
                }
            }
            StateChanged?.Invoke();
        }

        if (waitExit)
            await WatchdogAndCleanupAsync();
        else
            _ = Task.Run(WatchdogAndCleanupAsync);
    }

    private async Task PumpProcessStreamAsync(StreamReader reader, long mySeq, string prefix)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (!IsCurrentSession(mySeq)) break;
                if (!string.IsNullOrWhiteSpace(line))
                    _diag.AppendOpenVpnLog($"{prefix}: {line}");
            }
        }
        catch
        {
        }
    }

    private async Task RunManagementLoopAsync(
        Process proc,
        VpnProfile profile,
        int mgmtPort,
        long mySeq,
        CancellationTokenSource sessionCts)
    {
        var ct = sessionCts.Token;
        TcpClient? client = null;
        bool unexpected = false;
        bool cleanConnectedOnce = false;

        try
        {
            for (int attempt = 0; attempt < 100 && !ct.IsCancellationRequested && !proc.HasExited; attempt++)
            {
                try
                {
                    var probe = new TcpClient();
                    await probe.ConnectAsync(IPAddress.Loopback, mgmtPort, ct);
                    client = probe;
                    break;
                }
                catch
                {
                    await Task.Delay(35, ct);
                }
            }

            if (client == null || ct.IsCancellationRequested || !IsCurrentSession(mySeq))
            {
                unexpected = IsCurrentSession(mySeq) && !_userStopped;
                return;
            }

            var stream = client.GetStream();
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            var reader = new StreamReader(stream, Encoding.UTF8);

            lock (_stateLock)
            {
                if (!IsCurrentSession(mySeq))
                {
                    try { client.Dispose(); } catch { }
                    return;
                }
                _mgmtClient = client;
                _mgmtWriter = writer;
            }

            _diag.AppendOpenVpnLog($"[MGMT] Connected to 127.0.0.1:{mgmtPort}");
            await writer.WriteLineAsync("state on");
            await writer.WriteLineAsync("bytecount 1");
            await writer.WriteLineAsync("hold release");

            string? line;
            while (!ct.IsCancellationRequested && (line = await reader.ReadLineAsync(ct)) != null)
            {
                if (!IsCurrentSession(mySeq) || _userStopped) break;

                if (line.StartsWith(">HOLD:", StringComparison.Ordinal))
                {
                    await writer.WriteLineAsync("hold release");
                    continue;
                }

                if (line.StartsWith(">FATAL:", StringComparison.Ordinal) ||
                    line.StartsWith(">ERROR:", StringComparison.Ordinal))
                {
                    _diag.AppendOpenVpnLog($"[MGMT] {line}");
                    continue;
                }

                if (line.StartsWith(">PASSWORD:Need 'Auth'", StringComparison.Ordinal))
                {
                    var (u, p) = ResolveCredentials(profile);
                    if (string.IsNullOrEmpty(u) && string.IsNullOrEmpty(p))
                    {
                        _diag.AppendOpenVpnLog("AUTH_FAILED: Server requires username/password (not configured).");
                        _statusDetail = "Credentials required";
                        await writer.WriteLineAsync("signal SIGTERM");
                        break;
                    }
                    await writer.WriteLineAsync($"username \"Auth\" \"{EscapeMgmt(u)}\"");
                    await writer.WriteLineAsync($"password \"Auth\" \"{EscapeMgmt(p)}\"");
                    continue;
                }

                if (line.StartsWith(">PASSWORD:Verification Failed", StringComparison.Ordinal))
                {
                    _diag.AppendOpenVpnLog("AUTH_FAILED: Username or password rejected.");
                    _statusDetail = "Authentication failed";
                    await writer.WriteLineAsync("signal SIGTERM");
                    break;
                }

                if (line.StartsWith(">STATE:", StringComparison.Ordinal))
                {
                    HandleMgmtState(line[7..], mySeq, ref cleanConnectedOnce);
                    continue;
                }

                if (line.StartsWith(">BYTECOUNT:", StringComparison.Ordinal))
                {
                    HandleMgmtByteCount(line[11..], mySeq);
                    continue;
                }

                if (line.StartsWith(">LOG:", StringComparison.Ordinal))
                {
                    var parts = line[5..].Split(',', 3);
                    _diag.AppendOpenVpnLog(parts.Length >= 3 ? parts[2] : line[5..]);
                }
            }

            if (IsCurrentSession(mySeq) && !_userStopped)
                unexpected = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentSession(mySeq) && !_userStopped)
            {
                _diag.AppendOpenVpnLog($"Management loop ended: {ex.Message}");
                unexpected = true;
            }
        }
        finally
        {
            bool wasRealTest = _isRealTestSession;
            bool userStopped = _userStopped;
            lock (_stateLock) { if (_sessionCts == sessionCts) _sessionCts = null; }
            CleanupSession(mySeq, clearUuid: true, transitionDisconnected: true);
            try { sessionCts.Dispose(); } catch { }
            if (unexpected && !userStopped && !wasRealTest)
            {
                UnexpectedDrop?.Invoke(profile.Uuid, cleanConnectedOnce);
            }
        }
    }

    private void HandleMgmtState(string payload, long mySeq, ref bool cleanConnectedOnce)
    {
        if (!IsCurrentSession(mySeq) || _userStopped) return;
        // Format: timestamp,state_name,description,local_ip,remote_ip,...
        var parts = payload.Split(',');
        var stateName = parts.Length >= 2 ? parts[1] : "";
        var localIp = parts.Length >= 4 ? parts[3] : "";

        VpnConnectState next = State;
        if (stateName.Equals("CONNECTED", StringComparison.Ordinal))
        {
            next = VpnConnectState.Connected;
            cleanConnectedOnce = true;
            if (!string.IsNullOrWhiteSpace(localIp)) _assignedTunnelIp = localIp;
            if (_connectedSinceMs == 0)
                _connectedSinceMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _statusDetail = "Connected";
        }
        else if (stateName.Equals("EXITING", StringComparison.Ordinal))
        {
            next = VpnConnectState.Disconnecting;
            _statusDetail = "Disconnecting...";
        }
        else
        {
            next = VpnConnectState.Connecting;
            _statusDetail = stateName;
        }

        bool changed = false;
        lock (_stateLock)
        {
            if (!IsCurrentSession(mySeq) || _userStopped) return;
            if (State != next)
            {
                State = next;
                changed = true;
            }
        }
        if (changed) StateChanged?.Invoke();
    }

    private void HandleMgmtByteCount(string payload, long mySeq)
    {
        if (!IsCurrentSession(mySeq) || State != VpnConnectState.Connected) return;
        var comma = payload.IndexOf(',');
        if (comma <= 0) return;
        if (!long.TryParse(payload[..comma], NumberStyles.Integer, CultureInfo.InvariantCulture, out var inTotal)) return;
        if (!long.TryParse(payload[(comma + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var outTotal)) return;

        long diffIn = Math.Max(0, inTotal - _lastInBytes);
        long diffOut = Math.Max(0, outTotal - _lastOutBytes);
        _lastInBytes = inTotal;
        _lastOutBytes = outTotal;

        long downBps = diffIn * 8L;
        long upBps = diffOut * 8L;
        _curDownBps = downBps;
        _curUpBps = upBps;

        if (diffIn > 0 || diffOut > 0)
            _storage.RecordTrafficDelta(diffIn, diffOut);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_stateLock)
        {
            _buf1Min.Add(new TrafficPoint { TimestampMs = now, DownBps = downBps, UpBps = upBps });
            if (_buf1Min.Count > 60) _buf1Min.RemoveAt(0);

            _acc5In += downBps;
            _acc5Out += upBps;
            _cnt5++;
            if (_cnt5 >= 5)
            {
                _buf5Min.Add(new TrafficPoint { TimestampMs = now, DownBps = _acc5In / 5, UpBps = _acc5Out / 5 });
                if (_buf5Min.Count > 60) _buf5Min.RemoveAt(0);
                _acc5In = 0; _acc5Out = 0; _cnt5 = 0;
            }

            _acc60In += downBps;
            _acc60Out += upBps;
            _cnt60++;
            if (_cnt60 >= 60)
            {
                _bufHour.Add(new TrafficPoint { TimestampMs = now, DownBps = _acc60In / 60, UpBps = _acc60Out / 60 });
                if (_bufHour.Count > 60) _bufHour.RemoveAt(0);
                _acc60In = 0; _acc60Out = 0; _cnt60 = 0;
            }
        }

        TrafficUpdated?.Invoke(downBps, upBps, inTotal, outTotal, _connectedSinceMs);
    }

    public (List<TrafficPoint> Min1, List<TrafficPoint> Min5, List<TrafficPoint> Hour) GetTrafficSeries()
    {
        lock (_stateLock)
        {
            return (new List<TrafficPoint>(_buf1Min), new List<TrafficPoint>(_buf5Min), new List<TrafficPoint>(_bufHour));
        }
    }

    private (string User, string Pass) ResolveCredentials(VpnProfile profile)
    {
        if (profile.HasCredentials)
            return (profile.Username, profile.Password);
        return _storage.LoadSharedCredentials();
    }

    private bool IsCurrentSession(long seq)
    {
        lock (_stateLock) return _sessionSeq == seq;
    }

    private void CleanupSession(long seq, bool clearUuid, bool transitionDisconnected)
    {
        bool invokeChanged = false;
        lock (_stateLock)
        {
            if (_sessionSeq != seq) return;
            KillProcessSafe(_proc);
            _proc = null;
            CloseMgmtLocked();
            TryDeleteFile(_tempOvpnPath);
            _tempOvpnPath = null;
            if (clearUuid)
            {
                ActiveProfileUuid = string.Empty;
                ActiveProfileName = string.Empty;
                ActiveRemoteHost = string.Empty;
                _assignedTunnelIp = string.Empty;
            }
            if (transitionDisconnected && State != VpnConnectState.Disconnected)
            {
                State = VpnConnectState.Disconnected;
                _connectedSinceMs = 0;
                _curDownBps = 0;
                _curUpBps = 0;
                _statusDetail = string.Empty;
                invokeChanged = true;
            }
        }
        if (invokeChanged) StateChanged?.Invoke();
    }

    private void CloseMgmtLocked()
    {
        try { _mgmtWriter?.Dispose(); } catch { }
        try { _mgmtClient?.Dispose(); } catch { }
        _mgmtWriter = null;
        _mgmtClient = null;
    }

    private static void KillProcessSafe(Process? p)
    {
        if (p == null) return;
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        try { p.Dispose(); } catch { }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static int ReserveFreeLoopbackPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static string EscapeMgmt(string raw) =>
        (raw ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");

    public void Dispose()
    {
        try { DisconnectInternalAsync(userInitiated: true, waitExit: true).GetAwaiter().GetResult(); } catch { }
        try { _sessionCts?.Dispose(); } catch { }
    }
}
