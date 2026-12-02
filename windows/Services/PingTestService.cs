using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public enum PingStatus { Ok, Timeout, Failed }

public sealed class PingSingleResult
{
    public required VpnProfile Profile { get; init; }
    public PingStatus Status { get; init; }
    public long Ms { get; init; }
    public long TimestampMs { get; init; }
    public string? ResolvedIp { get; init; }

    public string DisplayText => Status switch
    {
        PingStatus.Ok => $"{Ms} ms",
        PingStatus.Timeout => "Timeout",
        _ => "Failed"
    };
}

public static class PingTestService
{
    public const int ParallelThreads = 8;
    public const int TimeoutMs = 3000;

    public static async Task<PingSingleResult> TestOneAsync(VpnProfile profile, CancellationToken ct = default)
    {
        var host = profile.PrimaryRemoteHost?.Trim() ?? string.Empty;
        int port = profile.PrimaryRemotePort > 0 ? profile.PrimaryRemotePort : 1194;
        if (string.IsNullOrEmpty(host))
        {
            return new PingSingleResult
            {
                Profile = profile,
                Status = PingStatus.Failed,
                Ms = -1,
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }

        IPAddress? resolved = null;
        try
        {
            if (IPAddress.TryParse(host, out var direct))
                resolved = direct;
            else
            {
                var addrs = await Dns.GetHostAddressesAsync(host, ct);
                resolved = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        string? resolvedIpStr = resolved?.ToString();

        // 1. ICMP Echo via .NET Ping (with middlebox sub-5ms spoof protection for public IPs)
        if (resolved != null)
        {
            try
            {
                using var pinger = new Ping();
                var reply = await pinger.SendPingAsync(resolved, 2000);
                if (reply.Status == IPStatus.Success)
                {
                    bool isLocal = IsLocalOrLan(resolved);
                    long rtt = Math.Max(1, reply.RoundtripTime);
                    if (isLocal || rtt >= 5)
                    {
                        return new PingSingleResult
                        {
                            Profile = profile,
                            Status = PingStatus.Ok,
                            Ms = rtt,
                            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            ResolvedIp = resolvedIpStr
                        };
                    }
                }
            }
            catch
            {
            }
        }

        // 2. TCP Connect + advisory OpenVPN P_CONTROL_HARD_RESET_CLIENT_V2 probe
        if (resolved == null)
        {
            return new PingSingleResult
            {
                Profile = profile,
                Status = PingStatus.Failed,
                Ms = -1,
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }

        bool isLocalTarget = IsLocalOrLan(resolved);
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeoutMs);

            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(resolved, port, timeoutCts.Token);
            sw.Stop();
            long connectMs = Math.Max(1, sw.ElapsedMilliseconds);

            if (!isLocalTarget && connectMs < 5)
            {
                // Middlebox answered TCP locally < 5ms — keep probing OpenVPN reset reply
                try
                {
                    var stream = tcp.GetStream();
                    stream.WriteTimeout = 1500;
                    stream.ReadTimeout = 2000;
                    var pkt = BuildHardResetPacket();
                    await stream.WriteAsync(pkt, timeoutCts.Token);
                    var buf = new byte[64];
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    probeCts.CancelAfter(2000);
                    int read = await stream.ReadAsync(buf, probeCts.Token);
                    if (read > 0)
                    {
                        return new PingSingleResult
                        {
                            Profile = profile,
                            Status = PingStatus.Ok,
                            Ms = Math.Max(connectMs, sw.ElapsedMilliseconds),
                            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            ResolvedIp = resolvedIpStr
                        };
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { }

                return new PingSingleResult
                {
                    Profile = profile,
                    Status = PingStatus.Timeout,
                    Ms = -1,
                    TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ResolvedIp = resolvedIpStr
                };
            }

            return new PingSingleResult
            {
                Profile = profile,
                Status = PingStatus.Ok,
                Ms = connectMs,
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ResolvedIp = resolvedIpStr
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new PingSingleResult
            {
                Profile = profile,
                Status = PingStatus.Timeout,
                Ms = -1,
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ResolvedIp = resolvedIpStr
            };
        }
        catch (SocketException se) when (se.SocketErrorCode == SocketError.TimedOut)
        {
            return new PingSingleResult
            {
                Profile = profile,
                Status = PingStatus.Timeout,
                Ms = -1,
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ResolvedIp = resolvedIpStr
            };
        }
        catch
        {
            return new PingSingleResult
            {
                Profile = profile,
                Status = PingStatus.Failed,
                Ms = -1,
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ResolvedIp = resolvedIpStr
            };
        }
    }

    private static byte[] BuildHardResetPacket()
    {
        var pkt = new byte[16];
        pkt[0] = 0x00;
        pkt[1] = 0x0E;
        pkt[2] = 0x38; // P_CONTROL_HARD_RESET_CLIENT_V2 << 3
        RandomNumberGenerator.Fill(pkt.AsSpan(3, 8));
        return pkt;
    }

    private static bool IsLocalOrLan(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }
}
