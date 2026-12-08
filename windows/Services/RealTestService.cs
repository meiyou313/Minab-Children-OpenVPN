using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public sealed class RealTestProgress
{
    public string Mode { get; init; } = "none"; // ping | real_ping | real | done | cancelled
    public string Stage { get; init; } = string.Empty; // "" | connecting | checking
    public int Done { get; init; }
    public int Total { get; init; }
    public int Working { get; init; }
    public int TargetWorking { get; init; }
    public int EtaSeconds { get; init; }
    public string CurrentName { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public bool Running { get; init; }
    public bool WaitingForNetwork { get; init; }
}

public sealed class RealTestService
{
    private readonly StorageService _storage;
    private readonly OpenVpnManager _vpn;
    private readonly TestHistoryService _history;
    private readonly DiagnosticsService _diag;

    private CancellationTokenSource? _activeCts;
    private volatile bool _isRunning;
    private readonly HashSet<string> _testingUuids = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public bool IsRunning => _isRunning;

    public event Action<RealTestProgress>? ProgressChanged;
    public event Action<HashSet<string>>? TestingUuidsChanged;
    public event Action? ProfilesUpdated;

    public RealTestService(
        StorageService storage,
        OpenVpnManager vpn,
        TestHistoryService history,
        DiagnosticsService diag)
    {
        _storage = storage;
        _vpn = vpn;
        _history = history;
        _diag = diag;
    }

    public HashSet<string> GetTestingUuidsSnapshot()
    {
        lock (_lock) return new HashSet<string>(_testingUuids, StringComparer.OrdinalIgnoreCase);
    }

    public void CancelActiveTest()
    {
        try { _activeCts?.Cancel(); } catch { }
    }

    public async Task RunPingTestAsync(
        List<VpnProfile> allProfiles,
        IReadOnlyList<VpnProfile> targets)
    {
        if (_isRunning || targets.Count == 0) return;
        _isRunning = true;
        using var cts = new CancellationTokenSource();
        _activeCts = cts;

        var stale = _storage.LoadStale();
        var snapshots = ProfileLogicService.CaptureSnapshots(targets);
        var testedUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var testedProfiles = new List<VpnProfile>();

        // 1. Smart Pre-Test Clear (Ping only, preserve Real)
        foreach (var p in targets)
        {
            p.LastPingMs = -1;
            p.LastPingTime = 0;
            p.LastPingResult = string.Empty;
            stale.PingUuids.Remove(p.Uuid);
        }
        _storage.SaveStale(stale);
        _storage.SaveProfiles(allProfiles);
        ProfilesUpdated?.Invoke();

        var netTask = _history.CaptureNetworkSnapshotAsync(cts.Token);

        int done = 0;
        int okCount = 0;
        int total = targets.Count;
        string latestName = "";

        ProgressChanged?.Invoke(new RealTestProgress
        {
            Mode = "ping",
            Running = true,
            Done = 0,
            Total = total,
            Working = 0,
            Detail = $"Testing {total} servers in parallel..."
        });

        try
        {
            long lastProgMs = 0;
            long lastProfMs = 0;
            using var sem = new SemaphoreSlim(PingTestService.ParallelThreads);
            var tasks = targets.Select(async p =>
            {
                await sem.WaitAsync(cts.Token);
                try
                {
                    cts.Token.ThrowIfCancellationRequested();
                    AddTestingUuid(p.Uuid);
                    var r = await PingTestService.TestOneAsync(p, cts.Token);
                    if (!cts.IsCancellationRequested)
                    {
                        p.LastPingMs = r.Status == PingStatus.Ok ? r.Ms : -1;
                        p.LastPingTime = r.TimestampMs;
                        p.LastPingResult = r.DisplayText;
                        if (!string.IsNullOrEmpty(r.ResolvedIp))
                            p.ResolvedIp = r.ResolvedIp;

                        bool emitProg = false;
                        bool emitProf = false;
                        int snapDone = 0;
                        int snapOk = 0;
                        string snapName = "";
                        lock (_lock)
                        {
                            testedUuids.Add(p.Uuid);
                            testedProfiles.Add(p);
                            stale.PingUuids.Remove(p.Uuid);
                            done++;
                            if (r.Status == PingStatus.Ok) okCount++;
                            latestName = p.Name;
                            long nowMs = Environment.TickCount64;
                            if (nowMs - lastProgMs >= 250 || done >= total)
                            {
                                lastProgMs = nowMs;
                                emitProg = true;
                            }
                            if (nowMs - lastProfMs >= 1200 || done >= total)
                            {
                                lastProfMs = nowMs;
                                emitProf = true;
                            }
                            snapDone = done;
                            snapOk = okCount;
                            snapName = latestName;
                        }

                        if (emitProg)
                        {
                            ProgressChanged?.Invoke(new RealTestProgress
                            {
                                Mode = "ping",
                                Running = true,
                                Done = snapDone,
                                Total = total,
                                Working = snapOk,
                                CurrentName = snapName
                            });
                        }
                        if (emitProf)
                            ProfilesUpdated?.Invoke();
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    RemoveTestingUuid(p.Uuid);
                    sem.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            ClearTestingUuids();
            bool cancelled = cts.IsCancellationRequested;
            if (testedProfiles.Count > 0)
            {
                NetworkSnapshotInfo? snap = null;
                try { snap = await netTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                _history.RecordTestRun(false, "ping", snap, testedProfiles, testedProfiles.Count, okCount);
            }

            // Restore untested profiles as muted small gray badges
            ProfileLogicService.RestoreUntestedPing(targets, testedUuids, snapshots, stale);
            _storage.SaveStale(stale);
            _storage.SaveProfiles(allProfiles);
            _isRunning = false;
            _activeCts = null;

            ProfilesUpdated?.Invoke();
            ProgressChanged?.Invoke(new RealTestProgress
            {
                Mode = cancelled ? "cancelled" : "done",
                Running = false,
                Done = done,
                Total = total,
                Working = okCount,
                Detail = cancelled ? "Ping test cancelled" : $"Ping done · {okCount} of {total} responded"
            });
        }
    }

    public async Task RunRealTestAsync(
        List<VpnProfile> allProfiles,
        IReadOnlyList<VpnProfile> targets)
    {
        if (_isRunning || targets.Count == 0) return;
        if (!OpenVpnManager.IsAdministrator())
        {
            ProgressChanged?.Invoke(new RealTestProgress
            {
                Mode = "cancelled",
                Running = false,
                Detail = "Administrator access required for Real Test"
            });
            return;
        }

        _isRunning = true;
        using var cts = new CancellationTokenSource();
        _activeCts = cts;

        var settings = _storage.LoadSettings();
        int waitSeconds = settings.RealTestWaitSeconds;
        int configuredMax = settings.RealTestMaxServers <= RealTestSettingsDefaults.AllServers
            ? RealTestSettingsDefaults.RecommendedMaxServers
            : Math.Clamp(settings.RealTestMaxServers, RealTestSettingsDefaults.MinMaxServers, RealTestSettingsDefaults.MaxMaxServers);
        int targetWorking = Math.Min(targets.Count, configuredMax);
        string testUrl = settings.RealTestUrl;
        bool testUnpinged = settings.RealTestUnpinged;

        var stale = _storage.LoadStale();
        var snapshots = ProfileLogicService.CaptureSnapshots(targets);
        bool runPingPhase = ShouldRunPingPhase(targets, testUnpinged);

        // 1. Smart Pre-Test Clear
        foreach (var p in targets)
        {
            p.LastRealMs = -1;
            p.LastRealTime = 0;
            p.LastRealResult = string.Empty;
            stale.RealUuids.Remove(p.Uuid);
            if (runPingPhase)
            {
                p.LastPingMs = -1;
                p.LastPingTime = 0;
                p.LastPingResult = string.Empty;
                stale.PingUuids.Remove(p.Uuid);
            }
        }
        _storage.SaveStale(stale);
        _storage.SaveProfiles(allProfiles);
        ProfilesUpdated?.Invoke();

        var testedPingUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var testedRealUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var testedRealProfiles = new List<VpnProfile>();

        var netTask = _history.CaptureNetworkSnapshotAsync(cts.Token);
        int workingCount = 0;
        int realDone = 0;
        int candidateTotal = targets.Count;

        try
        {
            if (!await WaitForPhysicalNetworkAsync(cts.Token, 0, targets.Count, 0, targetWorking))
                return;

            // Stage 1: Optional parallel Ping ranking
            if (runPingPhase)
            {
                int pDone = 0;
                int pOk = 0;
                long lastProgMs = 0;
                long lastProfMs = 0;
                ProgressChanged?.Invoke(new RealTestProgress
                {
                    Mode = "real_ping",
                    Running = true,
                    Done = 0,
                    Total = targets.Count,
                    Working = 0,
                    TargetWorking = targetWorking
                });

                using var sem = new SemaphoreSlim(PingTestService.ParallelThreads);
                var pingTasks = targets.Select(async p =>
                {
                    await sem.WaitAsync(cts.Token);
                    try
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        AddTestingUuid(p.Uuid);
                        var r = await PingTestService.TestOneAsync(p, cts.Token);
                        if (!cts.IsCancellationRequested)
                        {
                            p.LastPingMs = r.Status == PingStatus.Ok ? r.Ms : -1;
                            p.LastPingTime = r.TimestampMs;
                            p.LastPingResult = r.DisplayText;
                            bool emitProg = false;
                            bool emitProf = false;
                            int snapDone = 0;
                            int snapOk = 0;
                            lock (_lock)
                            {
                                testedPingUuids.Add(p.Uuid);
                                stale.PingUuids.Remove(p.Uuid);
                                pDone++;
                                if (r.Status == PingStatus.Ok) pOk++;
                                long nowMs = Environment.TickCount64;
                                if (nowMs - lastProgMs >= 250 || pDone >= targets.Count)
                                {
                                    lastProgMs = nowMs;
                                    emitProg = true;
                                }
                                if (nowMs - lastProfMs >= 1200 || pDone >= targets.Count)
                                {
                                    lastProfMs = nowMs;
                                    emitProf = true;
                                }
                                snapDone = pDone;
                                snapOk = pOk;
                            }
                            if (emitProg)
                            {
                                ProgressChanged?.Invoke(new RealTestProgress
                                {
                                    Mode = "real_ping",
                                    Running = true,
                                    Done = snapDone,
                                    Total = targets.Count,
                                    Working = snapOk,
                                    TargetWorking = targetWorking,
                                    CurrentName = p.Name
                                });
                            }
                            if (emitProf)
                                ProfilesUpdated?.Invoke();
                        }
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        RemoveTestingUuid(p.Uuid);
                        sem.Release();
                    }
                }).ToList();
                await Task.WhenAll(pingTasks);
            }

            if (cts.IsCancellationRequested) return;

            var candidates = targets
                .Where(p => p.LastPingMs > 0 || testUnpinged)
                .OrderBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ToList();
            candidateTotal = candidates.Count;

            for (int i = 0; i < candidates.Count && !cts.IsCancellationRequested; i++)
            {
                if (targetWorking > 0 && workingCount >= targetWorking) break;
                if (!await WaitForPhysicalNetworkAsync(cts.Token, realDone, candidateTotal, workingCount, targetWorking))
                    break;
                var p = candidates[i];
                AddTestingUuid(p.Uuid);

                var sw = Stopwatch.StartNew();
                bool ok = false;
                try
                {
                    await _vpn.ConnectAsync(p, isRealTestSession: true);

                    using var itemCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    itemCts.CancelAfter(TimeSpan.FromSeconds(waitSeconds));

                    int secLeft = waitSeconds;
                    int lastReportedSec = -1;
                    while (!itemCts.IsCancellationRequested && _vpn.State != VpnConnectState.Connected)
                    {
                        if (_vpn.State == VpnConnectState.Disconnected && sw.ElapsedMilliseconds > 600)
                            break;
                        if (secLeft != lastReportedSec)
                        {
                            lastReportedSec = secLeft;
                            ProgressChanged?.Invoke(new RealTestProgress
                            {
                                Mode = "real",
                                Running = true,
                                Done = realDone,
                                Total = candidateTotal,
                                Working = workingCount,
                                TargetWorking = targetWorking,
                                EtaSeconds = Math.Max(0, secLeft),
                                CurrentName = p.Name
                            });
                        }
                        await Task.Delay(500, itemCts.Token);
                        secLeft = Math.Max(0, waitSeconds - (int)(sw.ElapsedMilliseconds / 1000));
                    }

                    if (_vpn.State == VpnConnectState.Connected && !cts.IsCancellationRequested)
                    {
                        var shortHost = Uri.TryCreate(testUrl, UriKind.Absolute, out var tu) ? tu.Host : testUrl;
                        ProgressChanged?.Invoke(new RealTestProgress
                        {
                            Mode = "real",
                            Stage = "checking",
                            Running = true,
                            Done = realDone,
                            Total = candidateTotal,
                            Working = workingCount,
                            TargetWorking = targetWorking,
                            EtaSeconds = 0,
                            CurrentName = p.Name,
                            Detail = shortHost
                        });

                        FlushWindowsDnsCache();
                        // Give Windows TCP/IP stack time to settle Wintun routes & pushed DNS
                        await Task.Delay(800, cts.Token);

                        for (int attempt = 0; attempt < 2 && !ok && !cts.IsCancellationRequested; attempt++)
                        {
                            if (attempt > 0)
                            {
                                FlushWindowsDnsCache();
                                await Task.Delay(500, cts.Token);
                            }
                            try
                            {
                                using var handler = new SocketsHttpHandler
                                {
                                    PooledConnectionLifetime = TimeSpan.Zero,
                                    AllowAutoRedirect = true,
                                    UseProxy = settings.UseSystemProxy,
                                    ConnectTimeout = TimeSpan.FromSeconds(8),
                                    ConnectCallback = async (ctx, token) =>
                                    {
                                        var addrs = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
                                        if (addrs.Length == 0)
                                            addrs = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, token);
                                        Exception? lastEx = null;
                                        foreach (var ip in addrs)
                                        {
                                            var sock = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                                            try
                                            {
                                                await sock.ConnectAsync(ip, ctx.DnsEndPoint.Port, token);
                                                return new NetworkStream(sock, ownsSocket: true);
                                            }
                                            catch (Exception ex)
                                            {
                                                sock.Dispose();
                                                lastEx = ex;
                                            }
                                        }
                                        throw lastEx ?? new SocketException((int)SocketError.HostUnreachable);
                                    }
                                };
                                using var probeHttp = new HttpClient(handler)
                                {
                                    Timeout = TimeSpan.FromSeconds(10)
                                };
                                probeHttp.DefaultRequestHeaders.UserAgent.ParseAdd("MinabOpenVPN");
                                var fetchSw = Stopwatch.StartNew();
                                using var resp = await probeHttp.GetAsync(testUrl, cts.Token);
                                fetchSw.Stop();
                                _diag.AppendOpenVpnLog($"REAL_TEST [{p.Name}] attempt {attempt + 1}: HTTP {(int)resp.StatusCode} in {fetchSw.ElapsedMilliseconds} ms");
                                ok = (int)resp.StatusCode is >= 200 and <= 404;
                                if (ok)
                                {
                                    long ms = Math.Max(50, fetchSw.ElapsedMilliseconds);
                                    p.LastRealMs = ms;
                                    p.LastRealTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                                    p.LastRealResult = $"{ms} ms";
                                    workingCount++;
                                }
                            }
                            catch (OperationCanceledException) when (cts.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                _diag.AppendOpenVpnLog($"REAL_TEST [{p.Name}] attempt {attempt + 1} failed: {ex.GetType().Name}: {ex.Message}");
                                ok = false;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    ok = false;
                }
                finally
                {
                    await _vpn.DisconnectAsync(userInitiated: false, waitExit: true);
                    RemoveTestingUuid(p.Uuid);
                    if (!cts.IsCancellationRequested)
                    {
                        try { await Task.Delay(250, cts.Token); } catch { }
                    }
                }

                if (cts.IsCancellationRequested) break;

                if (!ok && !AppController.IsPhysicalNetworkUp())
                {
                    if (!await WaitForPhysicalNetworkAsync(cts.Token, realDone, candidateTotal, workingCount, targetWorking))
                        break;
                    i--;
                    continue;
                }

                if (!ok)
                {
                    p.LastRealMs = -1;
                    p.LastRealTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    p.LastRealResult = "Blocked";
                }

                testedRealUuids.Add(p.Uuid);
                testedRealProfiles.Add(p);
                stale.RealUuids.Remove(p.Uuid);
                realDone++;

                _storage.SaveProfiles(allProfiles);
                ProfilesUpdated?.Invoke();
                ProgressChanged?.Invoke(new RealTestProgress
                {
                    Mode = "real",
                    Running = true,
                    Done = realDone,
                    Total = candidateTotal,
                    Working = workingCount,
                    TargetWorking = targetWorking,
                    CurrentName = p.Name
                });
            }
        }
        finally
        {
            ClearTestingUuids();
            await _vpn.DisconnectAsync(userInitiated: false, waitExit: true);
            bool cancelled = cts.IsCancellationRequested;

            if (testedRealProfiles.Count > 0)
            {
                NetworkSnapshotInfo? snap = null;
                try { snap = await netTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                string host = Uri.TryCreate(testUrl, UriKind.Absolute, out var u) ? u.Host : testUrl;
                _history.RecordTestRun(true, host, snap, testedRealProfiles, testedRealProfiles.Count, workingCount);
            }

            ProfileLogicService.RestoreUntestedReal(
                targets, testedRealUuids, testedPingUuids, runPingPhase, snapshots, stale);
            _storage.SaveStale(stale);
            _storage.SaveProfiles(allProfiles);
            _isRunning = false;
            _activeCts = null;

            ProfilesUpdated?.Invoke();
            ProgressChanged?.Invoke(new RealTestProgress
            {
                Mode = cancelled ? "cancelled" : "done",
                Running = false,
                Done = realDone,
                Total = candidateTotal,
                Working = workingCount,
                TargetWorking = targetWorking,
                Detail = cancelled ? "Real test cancelled" : $"Real test done · {workingCount} of {realDone} working"
            });
        }
    }

    private async Task<bool> WaitForPhysicalNetworkAsync(
        CancellationToken ct,
        int done,
        int total,
        int working,
        int targetWorking)
    {
        if (AppController.IsPhysicalNetworkUp()) return true;
        ProgressChanged?.Invoke(new RealTestProgress
        {
            Mode = "real",
            Running = true,
            WaitingForNetwork = true,
            Done = done,
            Total = total,
            Working = working,
            TargetWorking = targetWorking,
            Detail = "Waiting for Wi-Fi / Internet…"
        });

        while (!AppController.IsPhysicalNetworkUp())
        {
            if (ct.IsCancellationRequested) return false;
            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { return false; }
        }

        try { await Task.Delay(1500, ct); }
        catch (OperationCanceledException) { return false; }

        if (ct.IsCancellationRequested) return false;
        if (!AppController.IsPhysicalNetworkUp())
            return await WaitForPhysicalNetworkAsync(ct, done, total, working, targetWorking);
        return true;
    }

    private static bool ShouldRunPingPhase(IReadOnlyList<VpnProfile> profiles, bool testUnpinged)
    {
        if (!testUnpinged) return true;
        long fiveMinAgo = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 5 * 60 * 1000L;
        return profiles.Any(p => p.LastPingMs <= 0 && p.LastPingTime < fiveMinAgo);
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCacheNative();

    private static void FlushWindowsDnsCache()
    {
        try { DnsFlushResolverCacheNative(); } catch { }
    }

    private void AddTestingUuid(string uuid)
    {
        lock (_lock) _testingUuids.Add(uuid);
        TestingUuidsChanged?.Invoke(GetTestingUuidsSnapshot());
    }

    private void RemoveTestingUuid(string uuid)
    {
        lock (_lock) _testingUuids.Remove(uuid);
        TestingUuidsChanged?.Invoke(GetTestingUuidsSnapshot());
    }

    private void ClearTestingUuids()
    {
        lock (_lock) _testingUuids.Clear();
        TestingUuidsChanged?.Invoke(new HashSet<string>());
    }
}
