using System.IO.Compression;
using System.Text;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;
using Xunit;

namespace MinabOpenVPN.Tests;

public sealed class UnitTests
{
    private const string SampleOvpn = """
        client
        dev tun
        proto tcp
        remote 203.0.113.10 443 tcp
        management 127.0.0.1 9999
        management-hold
        management-query-passwords
        machine-readable-output
        allow-recursive-routing
        auth-user-pass /data/user/0/secret/auth.txt
        <ca>
        -----BEGIN CERTIFICATE-----
        MIIB
        -----END CERTIFICATE-----
        </ca>
        """;

    [Fact]
    public void OvpnParser_ParsesEndpoint_AndBuildsCleanZeroCredExport()
    {
        var p = OvpnParser.ParseOvpn(SampleOvpn, "us-free-01.protonvpn.tcp.ovpn");
        Assert.Equal("us-free-01.protonvpn.tcp", p.Name);
        Assert.Equal("203.0.113.10", p.PrimaryRemoteHost);
        Assert.Equal(443, p.PrimaryRemotePort);
        Assert.False(p.UseUdp);
        Assert.True(p.RequiresAuth);

        p.Username = "SUPER_SECRET_USER";
        p.Password = "SUPER_SECRET_PASS";

        var exported = OvpnParser.BuildCleanExportOvpn(p);
        Assert.DoesNotContain("management", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("machine-readable-output", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("allow-recursive-routing", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/data/user/0/secret/auth.txt", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SUPER_SECRET_USER", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("SUPER_SECRET_PASS", exported, StringComparison.Ordinal);
        Assert.Contains("auth-user-pass", exported);
        Assert.Contains("<ca>", exported);

        var runtime = OvpnParser.BuildRuntimeOvpn(p, 25341, null, new[] { "192.168.1.0/24", "10.0.0.5" });
        Assert.Contains("management 127.0.0.1 25341", runtime);
        Assert.Contains("windows-driver wintun", runtime);
        Assert.Contains("route 192.168.1.0 255.255.255.0 net_gateway", runtime);
        Assert.Contains("route 10.0.0.5 255.255.255.255 net_gateway", runtime);
    }

    [Fact]
    public void CountryCodes_ResolvesFlagsAndHostNames()
    {
        var p = new VpnProfile { Name = "us-free-58.protonvpn.tcp", PrimaryRemoteHost = "1.2.3.4", Groups = new List<string> { "Romania" } };
        Assert.Equal("us", CountryCodes.FlagCodeForProfile(p));

        p.DetectedCountryCode = "jp";
        Assert.Equal("jp", CountryCodes.FlagCodeForProfile(p));
    }

    [Fact]
    public void SmartDeduplication_MergesGroupsAndFavoritesOntoBestKeeper()
    {
        var p1 = new VpnProfile
        {
            Uuid = "u1", Name = "US-1", PrimaryRemoteHost = "198.51.100.5", PrimaryRemotePort = 443, UseUdp = false,
            Groups = new List<string> { "United States" }, LastRealMs = 3100, LastPingMs = 180
        };
        var p2 = new VpnProfile
        {
            Uuid = "u2", Name = "US-1 Copy", PrimaryRemoteHost = "198.51.100.5", PrimaryRemotePort = 443, UseUdp = false,
            Groups = new List<string> { "MyFavs" }, Username = "alice", Password = "pw"
        };

        var all = new List<VpnProfile> { p1, p2 };
        var favs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "u2" };
        var cats = new CategoryState { ManualCategories = new List<string> { "MyFavs" } };
        var stale = new StaleState();
        var stats = new Dictionary<string, ServerStat>();

        int removed = ProfileLogicService.ExecuteSmartDeduplication(all, favs, cats, stale, stats, null);
        Assert.Equal(1, removed);
        Assert.Single(all);
        var keeper = all[0];
        Assert.Contains("United States", keeper.Groups);
        Assert.Contains("MyFavs", keeper.Groups);
        Assert.Contains(keeper.Uuid, favs);
        Assert.Equal("alice", keeper.Username);
    }

    [Fact]
    public void FreshResults_RankAboveStaleRestoredBadges()
    {
        var staleSrv = new VpnProfile
        {
            Uuid = "stale", Name = "Fast Old", LastRealMs = 500, LastRealResult = "500 ms",
            LastPingMs = 40, LastPingResult = "40 ms"
        };
        var freshSrv = new VpnProfile
        {
            Uuid = "fresh", Name = "Slower Fresh", LastRealMs = 2200, LastRealResult = "2200 ms",
            LastPingMs = 150, LastPingResult = "150 ms"
        };

        var staleState = new StaleState
        {
            RealUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "stale" }
        };

        var sorted = ProfileLogicService.SortProfiles(
            new[] { staleSrv, freshSrv },
            AppConstants.SortReal,
            new HashSet<string>(),
            favoritesFirst: true,
            staleState.PingUuids,
            staleState.RealUuids);

        Assert.Equal("fresh", sorted[0].Uuid);
        Assert.Equal("stale", sorted[1].Uuid);

        var best = ProfileLogicService.BestProfile(new[] { staleSrv, freshSrv }, staleState);
        Assert.Equal("fresh", best?.Uuid);
    }

    [Fact]
    public void BackupService_CreatesZeroCredentialZip_AndRestoresCleanly()
    {
        var prof = OvpnParser.ParseOvpn(SampleOvpn, "de-01.ovpn");
        prof.Groups = new List<string> { "Germany", "VIP" };
        prof.Username = "TOP_SECRET_USER";
        prof.Password = "TOP_SECRET_PASS";

        var cats = new CategoryState
        {
            Categories = new List<string> { "Germany", "VIP" },
            ManualCategories = new List<string> { "VIP" }
        };
        var favs = new HashSet<string> { prof.Uuid };
        var settings = new AppSettings { SortMode = AppConstants.SortPing, AutoFailover = true };

        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            BackupService.WriteFullBackupZip(ms, new[] { prof }, BackupService.ScopeAll, "All", cats, favs, settings);
            zipBytes = ms.ToArray();
        }

        // Assert ZERO credentials anywhere inside archive entries
        using (var checkMs = new MemoryStream(zipBytes))
        using (var za = new ZipArchive(checkMs, ZipArchiveMode.Read))
        {
            Assert.NotNull(za.GetEntry(BackupService.InfoEntry));
            Assert.NotNull(za.GetEntry(BackupService.MetaEntry));
            foreach (var entry in za.Entries)
            {
                using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
                var text = sr.ReadToEnd();
                Assert.DoesNotContain("TOP_SECRET_USER", text);
                Assert.DoesNotContain("TOP_SECRET_PASS", text);
            }
        }

        var preview = BackupService.InspectBackup(zipBytes);
        Assert.True(preview.WasBackup);
        Assert.Equal(1, preview.ProfileCount);

        var restoredProfiles = new List<VpnProfile>();
        var restoredCats = new CategoryState();
        var restoredFavs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restoredSettings = new AppSettings();
        var rr = BackupService.RestoreBackup(zipBytes, restoredProfiles, restoredCats, restoredFavs, restoredSettings);

        Assert.True(rr.WasBackup);
        Assert.Equal(1, rr.Imported);
        Assert.Single(restoredProfiles);
        Assert.Contains("VIP", restoredProfiles[0].Groups);
        Assert.Contains(restoredProfiles[0].Uuid, restoredFavs);
    }

    [Fact]
    public void StorageService_DataUsageBuckets_MatchExpectedCounts()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "minab-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new StorageService(tmp);
            storage.RecordTrafficDelta(1024, 2048);
            var daily = storage.GetDailyUsageBuckets();
            var weekly = storage.GetWeeklyUsageBuckets();
            var monthly = storage.GetMonthlyUsageBuckets();

            Assert.Equal(50, daily.Count);
            Assert.Equal(12, weekly.Count);
            Assert.Equal(12, monthly.Count);
            Assert.True(daily.Sum(b => b.Bytes) >= 3072);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task AppController_BulkImport_HandlesLargeZip_WithoutBlocking()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "minab-import-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new StorageService(tmp);
            using var app = new AppController(storage);

            var paddedOvpn = SampleOvpn + "\n" + string.Concat(Enumerable.Repeat("# large zip padding line 0123456789abcdef\n", 3200));
            byte[] zipBytes;
            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var entry = archive.CreateEntry("de-large-01.ovpn", CompressionLevel.NoCompression);
                    using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
                    sw.Write(paddedOvpn);
                }
                zipBytes = ms.ToArray();
            }
            Assert.True(zipBytes.Length > 120_000);

            var (imported, skipped, failed, uuids) = await app.BulkImportAsync(
                new[] { ("large-bundle.zip", zipBytes) },
                targetGroup: "__auto__",
                autoDetectCountry: true,
                username: "u",
                password: "p",
                skipIpDetection: true);

            Assert.Equal(1, imported);
            Assert.Equal(0, skipped);
            Assert.Equal(0, failed);
            Assert.Single(uuids);
            Assert.Single(app.Profiles);
            Assert.Equal("u", app.Profiles[0].Username);
            Assert.Equal("p", app.Profiles[0].Password);
            Assert.Single(storage.LoadProfiles());
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}
