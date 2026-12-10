using System.IO.Compression;
using System.Net.NetworkInformation;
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

    [Fact]
    public void NaturalSort_OrdersNumericSuffixesCorrectly()
    {
        var input = new[]
        {
            "us-free-135.protonvpn.tcp",
            "us-free-4.protonvpn.tcp",
            "us-free-1.protonvpn.tcp",
            "us-free-137.protonvpn.tcp",
            "us-free-2.protonvpn.tcp",
            "us-free-51.protonvpn.tcp"
        };

        var sorted = input.OrderBy(s => s, NaturalStringComparer.Instance).ToArray();

        Assert.Equal(new[]
        {
            "us-free-1.protonvpn.tcp",
            "us-free-2.protonvpn.tcp",
            "us-free-4.protonvpn.tcp",
            "us-free-51.protonvpn.tcp",
            "us-free-135.protonvpn.tcp",
            "us-free-137.protonvpn.tcp"
        }, sorted);
    }

    [Fact]
    public void SmartDedup_MergesCopySuffixesAndMultiRemote_WithoutFalsePositives()
    {
        // 1) Plain + "-1" copy suffix merge, cleaning keeper name and keeping groups/favorites
        var pOrig = new VpnProfile
        {
            Uuid = "la1", Name = "La losangelos", PrimaryRemoteHost = "198.51.100.1", PrimaryRemotePort = 443,
            UseUdp = false, Groups = new List<string> { "United States" }, LastRealMs = 1500
        };
        var pCopy = new VpnProfile
        {
            Uuid = "la2", Name = "La losangelos-1", PrimaryRemoteHost = "198.51.100.2", PrimaryRemotePort = 443,
            UseUdp = false, Groups = new List<string> { "Favorites" }
        };

        // 2) Dot-proto numeric copy suffix (.tcp-1)
        var pProto1 = new VpnProfile
        {
            Uuid = "us4", Name = "us-free-4.protonvpn.tcp", PrimaryRemoteHost = "198.51.100.3", PrimaryRemotePort = 443,
            UseUdp = false
        };
        var pProto2 = new VpnProfile
        {
            Uuid = "us4_1", Name = "us-free-4.protonvpn.tcp-1", PrimaryRemoteHost = "198.51.100.4", PrimaryRemotePort = 443,
            UseUdp = false, LastRealMs = 900
        };

        // 3) Multi-remote overlap
        var pMultiA = new VpnProfile
        {
            Uuid = "ma", Name = "Multi-Alpha", PrimaryRemoteHost = "203.0.113.1", PrimaryRemotePort = 443,
            UseUdp = false,
            RawOvpn = "client\ndev tun\nproto tcp\nremote 203.0.113.1 443\nremote 203.0.113.2 443\n"
        };
        var pMultiB = new VpnProfile
        {
            Uuid = "mb", Name = "Multi-Beta", PrimaryRemoteHost = "203.0.113.2", PrimaryRemotePort = 443,
            UseUdp = false,
            RawOvpn = "client\ndev tun\nproto tcp\nremote 203.0.113.2 443\n"
        };

        // 4) Distinct numbered servers with different IPs and no plain "Germany" must NOT merge
        var pDe1 = new VpnProfile
        {
            Uuid = "de1", Name = "Germany-1", PrimaryRemoteHost = "198.51.100.10", PrimaryRemotePort = 443,
            UseUdp = false
        };
        var pDe2 = new VpnProfile
        {
            Uuid = "de2", Name = "Germany-2", PrimaryRemoteHost = "198.51.100.11", PrimaryRemotePort = 443,
            UseUdp = false
        };

        var all = new List<VpnProfile> { pOrig, pCopy, pProto1, pProto2, pMultiA, pMultiB, pDe1, pDe2 };
        var favs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "la2" };
        var cats = new CategoryState();
        var stale = new StaleState();
        var stats = new Dictionary<string, ServerStat>();

        int removed = ProfileLogicService.ExecuteSmartDeduplication(all, favs, cats, stale, stats, null);

        Assert.Equal(3, removed);
        Assert.Equal(5, all.Count);

        var laKeeper = Assert.Single(all.Where(p => p.Name == "La losangelos"));
        Assert.Contains("Favorites", laKeeper.Groups);
        Assert.Contains("United States", laKeeper.Groups);
        Assert.Contains(laKeeper.Uuid, favs);

        Assert.Single(all.Where(p => p.Name == "us-free-4.protonvpn.tcp"));
        Assert.Single(all.Where(p => p.Uuid is "ma" or "mb"));
        Assert.Contains(all, p => p.Uuid == "de1");
        Assert.Contains(all, p => p.Uuid == "de2");
    }

    [Fact]
    public void RealTestSettings_ClampsLegacyZeroToRecommended_AndSupportsAbove30()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "minab-settings-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new StorageService(tmp);
            storage.SaveSettings(new AppSettings { RealTestMaxServers = RealTestSettingsDefaults.AllServers });
            var loadedLegacyZero = storage.LoadSettings();
            Assert.Equal(RealTestSettingsDefaults.RecommendedMaxServers, loadedLegacyZero.RealTestMaxServers);

            storage.SaveSettings(new AppSettings { RealTestMaxServers = 50 });
            var loaded50 = storage.LoadSettings();
            Assert.Equal(50, loaded50.RealTestMaxServers);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void VirtualVpnAdapterFilter_ExcludesWintunAndOpenVpn()
    {
        Assert.True(AppController.IsVirtualVpnAdapter(NetworkInterfaceType.Unknown, "OpenVPN Wintun", "Wintun Userspace Tunnel"));
        Assert.True(AppController.IsVirtualVpnAdapter(NetworkInterfaceType.Ethernet, "Local Area Connection", "TAP-Windows Adapter V9"));
        Assert.True(AppController.IsVirtualVpnAdapter(NetworkInterfaceType.Tunnel, "Tunnel", "Tunnel"));
        Assert.True(AppController.IsVirtualVpnAdapter(NetworkInterfaceType.Loopback, "Loopback", "Loopback"));
        Assert.False(AppController.IsVirtualVpnAdapter(NetworkInterfaceType.Wireless80211, "Wi-Fi", "Intel(R) Wi-Fi 6 AX201"));
        Assert.False(AppController.IsVirtualVpnAdapter(NetworkInterfaceType.Ethernet, "Ethernet", "Realtek PCIe GbE Family Controller"));
    }

    [Fact]
    public void OvpnParser_RuntimeConfig_AddsFailoverTimeoutsAndBlockOutsideDns_WithoutDuplicatingExisting()
    {
        var multiRemoteOvpn = """
            client
            dev tun
            proto tcp
            remote 146.70.202.2 8443
            remote 146.70.202.2 443
            remote 146.70.202.2 7770
            auth-user-pass
            <ca>
            -----BEGIN CERTIFICATE-----
            MIIB
            -----END CERTIFICATE-----
            </ca>
            """;
        var multiProf = OvpnParser.ParseOvpn(multiRemoteOvpn, "us-free-58.protonvpn.tcp.ovpn");
        var multiRuntime = OvpnParser.BuildRuntimeOvpn(multiProf, 25400, null);
        Assert.Contains("connect-timeout 8", multiRuntime);
        Assert.Contains("connect-retry 2 15", multiRuntime);
        Assert.Contains("hand-window 15", multiRuntime);
        Assert.Contains("block-outside-dns", multiRuntime);

        var singleProf = OvpnParser.ParseOvpn(SampleOvpn, "single.ovpn");
        var singleRuntime = OvpnParser.BuildRuntimeOvpn(singleProf, 25401, null);
        Assert.Contains("hand-window 25", singleRuntime);
        Assert.Contains("block-outside-dns", singleRuntime);

        var customOvpn = """
            client
            dev tun
            proto tcp
            remote 203.0.113.5 443
            connect-timeout 20
            connect-retry 4 60
            hand-window 40
            route-nopull
            <ca>
            -----BEGIN CERTIFICATE-----
            MIIB
            -----END CERTIFICATE-----
            </ca>
            """;
        var customProf = OvpnParser.ParseOvpn(customOvpn, "custom.ovpn");
        var customRuntime = OvpnParser.BuildRuntimeOvpn(customProf, 25402, null);
        Assert.Contains("connect-timeout 20", customRuntime);
        Assert.Contains("connect-retry 4 60", customRuntime);
        Assert.Contains("hand-window 40", customRuntime);
        Assert.DoesNotContain("connect-timeout 8", customRuntime);
        Assert.DoesNotContain("connect-retry 2 15", customRuntime);
        Assert.DoesNotContain("hand-window 15", customRuntime);
        Assert.DoesNotContain("hand-window 25", customRuntime);
        Assert.DoesNotContain("block-outside-dns", customRuntime);
    }

    [Fact]
    public void DiagnosticsService_PersistsAndClearsOpenVpnLog()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "minab-diag-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage1 = new StorageService(tmp);
            var diag1 = new DiagnosticsService(storage1);
            diag1.AppendOpenVpnLog("Initialization Sequence Completed");
            diag1.AppendOpenVpnLog("MANAGEMENT: CMD 'password ...' hidden");

            var storage2 = new StorageService(tmp);
            var diag2 = new DiagnosticsService(storage2);
            var loaded = diag2.GetOpenVpnLogText();
            Assert.Contains("Initialization Sequence Completed", loaded);
            Assert.Contains("[redacted management auth line]", loaded);
            Assert.DoesNotContain("CMD 'password", loaded);

            diag2.ClearOpenVpnLog();
            var diag3 = new DiagnosticsService(new StorageService(tmp));
            Assert.Equal(string.Empty, diag3.GetOpenVpnLogText());
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void UpdateService_ParsesReleaseNotesPublishedAtAndDrafts()
    {
        const string json = """
            [
              {
                "tag_name": "v9.9.9",
                "draft": true,
                "body": "Draft notes should be ignored",
                "published_at": "2026-12-09T10:00:00Z",
                "html_url": "https://example.com/draft",
                "assets": []
              },
              {
                "tag_name": "v0.9.9.0-beta",
                "draft": false,
                "prerelease": true,
                "body": "- Fixed memory leak\n- Added single file EXE",
                "published_at": "2026-12-08T18:30:00Z",
                "html_url": "https://github.com/meiyou313/Minab-Children-OpenVPN/releases/tag/v0.9.9.0",
                "assets": [
                  {
                    "name": "Minab-Windows-Beta-v0.9.9.0-x64.zip",
                    "browser_download_url": "https://example.com/win.zip"
                  }
                ]
              },
              {
                "tag_name": "v0.9.8.6",
                "draft": false,
                "body": "",
                "published_at": "2026-12-07T00:00:00Z"
              }
            ]
            """;

        var res = UpdateService.ParseReleaseArrayJson(json, "0.9.8.7-beta");
        Assert.True(res.Checked);
        Assert.False(res.Failed);
        Assert.True(res.UpdateAvailable);
        Assert.Equal("v0.9.9.0-beta", res.LatestTag);
        Assert.Equal("- Fixed memory leak\n- Added single file EXE", res.ReleaseNotes);
        Assert.Equal("2026-12-08T18:30:00Z", res.PublishedAt);
        Assert.Equal("https://example.com/win.zip", res.DownloadUrl);
        Assert.Equal("Minab-Windows-Beta-v0.9.9.0-x64.zip", res.AssetName);

        const string emptyBodyJson = """
            [
              {
                "tag_name": "v0.9.8.7",
                "draft": false,
                "body": "",
                "published_at": ""
              }
            ]
            """;
        var same = UpdateService.ParseReleaseArrayJson(emptyBodyJson, "0.9.8.7-beta");
        Assert.False(same.UpdateAvailable);
        Assert.Equal("v0.9.8.7", same.LatestTag);
        Assert.Equal(string.Empty, same.ReleaseNotes);
        Assert.Equal(string.Empty, same.PublishedAt);
    }

    [Fact]
    public void OvpnParser_IncludeOnlySplitTunnel_AddsPullFilterMetricRouteAndSkipsBlockOutsideDns()
    {
        var p = OvpnParser.ParseOvpn(SampleOvpn, "split-test.ovpn");
        var normalRuntime = OvpnParser.BuildRuntimeOvpn(p, 25341, null, null, includeOnlySplitTunnel: false);
        Assert.Contains("block-outside-dns", normalRuntime);
        Assert.DoesNotContain("pull-filter ignore \"redirect-gateway\"", normalRuntime);

        var includeRuntime = OvpnParser.BuildRuntimeOvpn(p, 25341, null, null, includeOnlySplitTunnel: true);
        Assert.Contains("pull-filter ignore \"redirect-gateway\"", includeRuntime);
        Assert.Contains("pull-filter ignore \"route \"", includeRuntime);
        Assert.Contains("pull-filter ignore \"ifconfig-ipv6\"", includeRuntime);
        Assert.Contains("pull-filter ignore \"route-ipv6\"", includeRuntime);
        Assert.Contains("route 0.0.0.0 0.0.0.0 vpn_gateway 9999", includeRuntime);
        Assert.DoesNotContain("block-outside-dns", includeRuntime);
    }

    [Fact]
    public void SplitTunnel_Helpers_MatchExePathsFilterPrivateIpsAndBuildValidUdpPacket()
    {
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            WinDivertSplitTunnelService.NormalizeExePath(@"  ""C:\Program Files\Telegram Desktop\Telegram.exe""  "),
            WinDivertSplitTunnelService.NormalizeExePath("chrome.exe")
        };

        Assert.True(WinDivertSplitTunnelService.MatchesSelectedApp(@"c:\program files\telegram desktop\telegram.exe", selected));
        Assert.True(WinDivertSplitTunnelService.MatchesSelectedApp(@"C:\Program Files\Google\Chrome\Application\chrome.exe", selected));
        Assert.False(WinDivertSplitTunnelService.MatchesSelectedApp(@"D:\Portable\Telegram.exe", selected));
        Assert.False(WinDivertSplitTunnelService.MatchesSelectedApp(@"C:\Program Files\Mozilla Firefox\firefox.exe", selected));
        Assert.False(WinDivertSplitTunnelService.MatchesSelectedApp(null, selected));

        Assert.True(WinDivertSplitTunnelService.IsPrivateOrSpecialIpv4(0x0A000001));   // 10.0.0.1
        Assert.True(WinDivertSplitTunnelService.IsPrivateOrSpecialIpv4(0xC0A80101));   // 192.168.1.1
        Assert.True(WinDivertSplitTunnelService.IsPrivateOrSpecialIpv4(0xAC100001));   // 172.16.0.1
        Assert.True(WinDivertSplitTunnelService.IsPrivateOrSpecialIpv4(0x7F000001));   // 127.0.0.1
        Assert.False(WinDivertSplitTunnelService.IsPrivateOrSpecialIpv4(0x01010101));  // 1.1.1.1

        uint srcIpNet = BitConverter.ToUInt32(new byte[] { 10, 8, 0, 2 });
        uint dstIpNet = BitConverter.ToUInt32(new byte[] { 1, 1, 1, 1 });
        byte[] payload = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
        var pkt = WinDivertSplitTunnelService.BuildIpv4UdpPacket(srcIpNet, 54321, dstIpNet, 53, payload);
        Assert.Equal(32, pkt.Length);
        Assert.Equal(0x45, pkt[0]);
        Assert.Equal(17, pkt[9]); // UDP
        Assert.Equal((54321 >> 8) & 0xFF, pkt[20]);
        Assert.Equal(54321 & 0xFF, pkt[21]);
        Assert.Equal(0, pkt[22]);
        Assert.Equal(53, pkt[23]);
        Assert.Equal(payload, pkt[28..]);

        Assert.Equal(System.Net.IPAddress.HostToNetworkOrder(7), WinDivertSplitTunnelService.EncodeUnicastIfIndex(7));
    }

    [Fact]
    public void AppSettings_DefaultsWrapGroupChipsFalse_AndPersistsPerAppSettings()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.WrapGroupChips);
        Assert.Equal("off", defaults.PerAppMode);
        Assert.Empty(defaults.PerAppPaths);
        Assert.True(defaults.PerAppRouteDns);

        var tempDir = Path.Combine(Path.GetTempPath(), "minab_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StorageService(tempDir);
            var saved = new AppSettings
            {
                WrapGroupChips = false,
                PerAppMode = "include",
                PerAppPaths = new List<string> { @"C:\Apps\Telegram.exe" },
                PerAppRouteDns = false
            };
            store.SaveSettings(saved);
            var reloaded = store.LoadSettings();
            Assert.False(reloaded.WrapGroupChips);
            Assert.Equal("include", reloaded.PerAppMode);
            Assert.Single(reloaded.PerAppPaths);
            Assert.Equal(@"C:\Apps\Telegram.exe", reloaded.PerAppPaths[0]);
            Assert.False(reloaded.PerAppRouteDns);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void NewBadgeTracking_MarksImportedConfigsAndNewGroupsAndClearsWhenSeen()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cats = new CategoryState();
        var prof = new VpnProfile { Uuid = "u-new-1", Name = "de-01", ImportedAtMs = now };

        cats.GroupCreatedAtMs["Germany"] = now;
        cats.GroupNewConfigAtMs["Germany"] = now;

        Assert.True(AppController.IsProfileNewLocked(cats, prof, now + 1000));
        Assert.True(AppController.IsGroupNewLocked(cats, "Germany", now + 1000));
        Assert.True(AppController.HasGroupNewConfigsLocked(cats, "Germany", now + 1000));

        // Expired after 24h + 1s
        Assert.False(AppController.IsProfileNewLocked(cats, prof, now + AppController.NewBadgeWindowMs + 1000));
        Assert.False(AppController.IsGroupNewLocked(cats, "Germany", now + AppController.NewBadgeWindowMs + 1000));

        // Cleared once seen
        cats.ProfileSeenAtMs[prof.Uuid] = now + 500;
        cats.GroupSeenAtMs["Germany"] = now + 500;
        Assert.False(AppController.IsProfileNewLocked(cats, prof, now + 1000));
        Assert.False(AppController.IsGroupNewLocked(cats, "Germany", now + 1000));
        Assert.False(AppController.HasGroupNewConfigsLocked(cats, "Germany", now + 1000));
    }

    [Fact]
    public async Task UpdateService_CancelActiveCheck_CancelsInFlightRequestCleanly()
    {
        var svc = new UpdateService();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var res = await svc.CheckForUpdatesAsync(force: true, cts.Token);
        Assert.True(res.Checked);
        Assert.True(res.Cancelled);
        Assert.False(res.Failed);
    }

    [Fact]
    public void AppSettings_ConnectionAlertDefaults_PopupOnSoundOff()
    {
        var s = new AppSettings();
        Assert.True(s.ShowConnectionPopup);
        Assert.False(s.PlayConnectionSound);
    }

    [Fact]
    public void ConnectionSoundPlayer_BuildsValidDistinctPcmWavChimes()
    {
        var connectWav = ConnectionSoundPlayer.BuildChimeWav(true);
        var disconnectWav = ConnectionSoundPlayer.BuildChimeWav(false);

        Assert.True(connectWav.Length > 44 + 10000);
        Assert.True(disconnectWav.Length > 44 + 10000);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(connectWav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(connectWav, 8, 4));
        Assert.Equal("RIFF", Encoding.ASCII.GetString(disconnectWav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(disconnectWav, 8, 4));
        Assert.False(connectWav.SequenceEqual(disconnectWav));
    }
}
