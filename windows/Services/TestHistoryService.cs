using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public sealed class NetworkSnapshotInfo
{
    public string Type { get; set; } = "Other";
    public string Isp { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = "Other";
    public string DisplayLabel { get; set; } = "Other";
}

public sealed class TestHistoryService
{
    private readonly StorageService _storage;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMilliseconds(2200) };

    public TestHistoryService(StorageService storage)
    {
        _storage = storage;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MinabOpenVPN");
    }

    public static string DetectNetworkType()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;
                if (ni.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
                    ni.Description.Contains("TAP-Windows", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return "Wi-Fi";
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet) return "Ethernet";
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2) return "Mobile";
            }
        }
        catch { }
        return "Other";
    }

    public async Task<NetworkSnapshotInfo> CaptureNetworkSnapshotAsync(CancellationToken ct = default)
    {
        var type = DetectNetworkType();
        var isp = await FetchIspQuietlyAsync(ct);
        var fp = string.IsNullOrEmpty(isp) ? type : $"{type}|{isp}";
        var labels = _storage.LoadNetworkLabels();
        var defaultLabel = string.IsNullOrEmpty(isp) ? type : $"{type} · {isp}";
        return new NetworkSnapshotInfo
        {
            Type = type,
            Isp = isp,
            Fingerprint = fp,
            DisplayLabel = labels.TryGetValue(fp, out var custom) && !string.IsNullOrWhiteSpace(custom)
                ? custom
                : defaultLabel
        };
    }

    private async Task<string> FetchIspQuietlyAsync(CancellationToken ct)
    {
        try
        {
            var body = await _http.GetStringAsync("https://ipwho.is/?fields=connection", ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("connection", out var conn) &&
                conn.TryGetProperty("isp", out var ispEl))
            {
                var isp = (ispEl.GetString() ?? "").Replace(',', ' ').Trim();
                if (!string.IsNullOrEmpty(isp))
                    return isp.Length > 22 ? isp[..22].Trim() : isp;
            }
        }
        catch { }
        return string.Empty;
    }

    public void RecordTestRun(
        bool isRealTest,
        string targetHost,
        NetworkSnapshotInfo? snapshot,
        IReadOnlyList<VpnProfile> testedProfiles,
        int testedCount,
        int workingCount)
    {
        var net = snapshot ?? new NetworkSnapshotInfo
        {
            Type = DetectNetworkType(),
            Fingerprint = DetectNetworkType(),
            DisplayLabel = DetectNetworkType()
        };

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var items = testedProfiles.Select(p =>
        {
            long ms = isRealTest ? p.LastRealMs : p.LastPingMs;
            return new TestRunResultItem
            {
                Uuid = p.Uuid,
                Name = p.Name,
                Category = ProfileLogicService.NormaliseCategory(p.Category),
                Ms = ms,
                Passed = ms > 0
            };
        })
        .OrderByDescending(i => i.Passed)
        .ThenBy(i => i.Ms > 0 ? i.Ms : long.MaxValue)
        .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

        var run = new TestRunRecord
        {
            Id = Guid.NewGuid().ToString(),
            TimestampMs = now,
            IsRealTest = isRealTest,
            TargetHost = targetHost,
            NetworkType = net.Type,
            NetworkFingerprint = net.Fingerprint,
            NetworkLabel = net.DisplayLabel,
            TestedCount = testedCount,
            WorkingCount = workingCount,
            Results = items
        };

        var runs = _storage.LoadTestHistory();
        runs.Insert(0, run);
        _storage.SaveTestHistory(runs);

        // Record cumulative server stats (for Never-working Dead Servers)
        var stats = _storage.LoadServerStats();
        foreach (var p in testedProfiles)
        {
            if (!stats.TryGetValue(p.Uuid, out var stat))
            {
                stat = new ServerStat { Uuid = p.Uuid };
                stats[p.Uuid] = stat;
            }
            bool passed = isRealTest ? p.LastRealMs > 0 : p.LastPingMs > 0;
            if (isRealTest)
            {
                stat.RealTests++;
                if (passed) stat.RealPasses++;
            }
            else
            {
                stat.PingTests++;
                if (passed) stat.PingPasses++;
            }
            if (passed)
            {
                stat.LastPassedMs = now;
            }
            else if (!stat.FailedNetworks.Contains(net.Fingerprint, StringComparer.OrdinalIgnoreCase))
            {
                stat.FailedNetworks.Add(net.Fingerprint);
            }
            stat.LastTestedMs = now;
        }
        _storage.SaveServerStats(stats);
    }

    public int ApplyRunToProfiles(TestRunRecord run, List<VpnProfile> profiles, StaleState stale)
    {
        var byUuid = profiles.ToDictionary(p => p.Uuid, StringComparer.OrdinalIgnoreCase);
        int applied = 0;
        foreach (var item in run.Results)
        {
            if (!byUuid.TryGetValue(item.Uuid, out var p)) continue;
            if (run.IsRealTest)
            {
                p.LastRealMs = item.Passed ? item.Ms : -1;
                p.LastRealTime = run.TimestampMs;
                p.LastRealResult = item.Passed ? $"{item.Ms} ms" : "Blocked";
                stale.RealUuids.Remove(p.Uuid);
            }
            else
            {
                p.LastPingMs = item.Passed ? item.Ms : -1;
                p.LastPingTime = run.TimestampMs;
                p.LastPingResult = item.Passed ? $"{item.Ms} ms" : "Failed";
                stale.PingUuids.Remove(p.Uuid);
            }
            applied++;
        }
        return applied;
    }
}
