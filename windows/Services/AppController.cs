using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using MinabOpenVPN.Core;
using MinabOpenVPN.Services;

namespace MinabOpenVPN.Services;

public sealed class AppController : IDisposable
{
    private readonly object _profilesLock = new();
    private readonly SemaphoreSlim _redetectGate = new(1, 1);
    private CancellationTokenSource? _redetectCts;
    private volatile bool _isRedetectRunning;
    private int _failoverAttempts;
    private readonly HashSet<string> _failoverTriedUuids = new(StringComparer.OrdinalIgnoreCase);
    private string _pausedOnSleepUuid = string.Empty;
    private string _lastConnectError = string.Empty;
    private long _connectedAtTickMs;
    private string _connectedPhysicalNetSig = string.Empty;
    private bool _wasConnectedForAlert;
    private string _lastConnectedNameForAlert = string.Empty;

    public StorageService Storage { get; }
    public DiagnosticsService Diag { get; }
    public OpenVpnManager Vpn { get; }
    public GeoIpService GeoIp { get; }
    public TestHistoryService History { get; }
    public RealTestService Tester { get; }
    public UpdateService Updater { get; }
    public WinDivertSplitTunnelService SplitTunnel { get; }

    public List<VpnProfile> Profiles { get; }
    public CategoryState Categories { get; }
    public HashSet<string> Favorites { get; }
    public StaleState Stale { get; }
    public AppSettings Settings { get; }

    public PublicIpInfo? CurrentIpInfo { get; private set; }
    public long? ConnectedLivePingMs { get; private set; }
    public bool IsRedetectRunning => _isRedetectRunning;
    public volatile bool IsLogStreamActive;

    public event Action? StateSnapshotChanged;
    public event Action<string, object?>? UiEvent;
    public event Action<bool, string>? ConnectionAlertRequested;

    public AppController(StorageService? customStorage = null)
    {
        Storage = customStorage ?? new StorageService();
        Diag = new DiagnosticsService(Storage);
        Vpn = new OpenVpnManager(Storage, Diag);
        GeoIp = new GeoIpService(Storage);
        History = new TestHistoryService(Storage);
        Tester = new RealTestService(Storage, Vpn, History, Diag);
        Updater = new UpdateService();
        SplitTunnel = new WinDivertSplitTunnelService(Diag);

        Profiles = Storage.LoadProfiles();
        Categories = Storage.LoadCategories();
        Favorites = Storage.LoadFavorites();
        Stale = Storage.LoadStale();
        Settings = Storage.LoadSettings();

        Vpn.StateChanged += OnVpnStateChanged;
        Vpn.TrafficUpdated += OnTrafficUpdated;
        Vpn.UnexpectedDrop += OnUnexpectedDrop;
        Diag.OpenVpnLogAppended += line =>
        {
            if (IsLogStreamActive)
                UiEvent?.Invoke("openVpnLogLine", new { line });
        };

        Tester.ProgressChanged += prog => UiEvent?.Invoke("testProgress", prog);
        Tester.TestingUuidsChanged += set => UiEvent?.Invoke("testingUuids", new { uuids = set.ToArray() });
        Tester.ProfilesUpdated += () =>
        {
            if (!Tester.IsRunning) SaveAllProfilesAndMeta();
            StateSnapshotChanged?.Invoke();
            UiEvent?.Invoke("profilesChanged", null);
        };

        try
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        }
        catch
        {
        }
    }

    public async Task InitializeAsync(bool autoRegisterOvpn = true)
    {
        Diag.Breadcrumb($"APP launched {AppConstants.VersionName}");
        if (autoRegisterOvpn)
        {
            try
            {
                if (!IsOvpnFileAssociated())
                    RegisterOvpnFileAssociation();
            }
            catch { }
        }
        await RefreshPublicIpAsync();
        if (Settings.KeepVpnConnected && !string.IsNullOrEmpty(Settings.DefaultVpnUuid) &&
            OpenVpnManager.IsAdministrator())
        {
            var def = FindProfile(Settings.DefaultVpnUuid);
            if (def != null)
                _ = Vpn.ConnectAsync(def);
        }
    }

    public VpnProfile? FindProfile(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return null;
        lock (_profilesLock)
            return Profiles.FirstOrDefault(p => p.Uuid.Equals(uuid, StringComparison.OrdinalIgnoreCase));
    }

    public List<VpnProfile> GetProfilesCopy()
    {
        lock (_profilesLock) return Profiles.ToList();
    }

    public void SaveAllProfilesAndMeta()
    {
        lock (_profilesLock)
        {
            Storage.SaveProfiles(Profiles);
            Storage.SaveCategories(Categories);
            Storage.SaveFavorites(Favorites);
            Storage.SaveStale(Stale);
            Storage.SaveSettings(Settings);
        }
    }

    private void OnVpnStateChanged()
    {
        if (Vpn.State == VpnConnectState.Connected)
        {
            _failoverAttempts = 0;
            _failoverTriedUuids.Clear();
            _lastConnectError = string.Empty;
            _connectedAtTickMs = Environment.TickCount64;
            if (!Tester.IsRunning)
            {
                if (Settings.PerAppMode is "include" or "exclude" && Settings.PerAppPaths.Count > 0)
                {
                    SplitTunnel.Start(
                        Settings.PerAppMode,
                        Settings.PerAppPaths,
                        Settings.PerAppRouteDns,
                        Vpn.AssignedTunnelIp,
                        Vpn.ActiveOpenVpnPid,
                        Vpn.ActiveRemoteHost);
                }
                else
                {
                    SplitTunnel.Stop();
                }

                _connectedPhysicalNetSig = CapturePhysicalNetworkSignature();
                var active = FindProfile(Vpn.ActiveProfileUuid);
                if (active != null)
                {
                    active.LastUsed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    SaveAllProfilesAndMeta();
                }
                _ = RefreshPublicIpAsync();
                _ = RefreshLivePingAsync();
            }
            else
            {
                SplitTunnel.Stop();
            }
        }
        else if (Vpn.State is VpnConnectState.Disconnecting or VpnConnectState.Disconnected)
        {
            SplitTunnel.Stop();
            if (Vpn.State == VpnConnectState.Disconnected)
            {
                ConnectedLivePingMs = null;
                _connectedAtTickMs = 0;
                _connectedPhysicalNetSig = string.Empty;
                if (!Tester.IsRunning)
                    _ = RefreshPublicIpAsync();
            }
        }

        StateSnapshotChanged?.Invoke();
        UiEvent?.Invoke("connectionChanged", GetConnectionDto());

        if (!Tester.IsRunning)
        {
            if (Vpn.State == VpnConnectState.Connected)
            {
                if (!_wasConnectedForAlert)
                {
                    _wasConnectedForAlert = true;
                    _lastConnectedNameForAlert = Vpn.ActiveProfileName ?? string.Empty;
                    ConnectionAlertRequested?.Invoke(true, _lastConnectedNameForAlert);
                }
                else if (!string.IsNullOrEmpty(Vpn.ActiveProfileName))
                {
                    _lastConnectedNameForAlert = Vpn.ActiveProfileName;
                }
            }
            else if (Vpn.State == VpnConnectState.Disconnected && _wasConnectedForAlert)
            {
                _wasConnectedForAlert = false;
                var prevName = _lastConnectedNameForAlert;
                _lastConnectedNameForAlert = string.Empty;
                ConnectionAlertRequested?.Invoke(false, prevName);
            }
        }
    }

    private void OnTrafficUpdated(long downBps, long upBps, long downBytes, long upBytes, long sinceMs)
    {
        StateSnapshotChanged?.Invoke();
        UiEvent?.Invoke("trafficTick", new
        {
            downBps,
            upBps,
            downBytes,
            upBytes,
            connectedSinceMs = sinceMs
        });
    }

    private async void OnUnexpectedDrop(string droppedUuid, bool hadConnected)
    {
        if (!Settings.AutoFailover || Tester.IsRunning) return;
        if (_failoverAttempts >= 3) return;
        _failoverTriedUuids.Add(droppedUuid);

        var next = ProfileLogicService.BestServers(
                GetProfilesCopy(), Stale, _failoverTriedUuids, healthyOnly: true)
            .FirstOrDefault();
        if (next == null) return;

        _failoverAttempts++;
        Diag.Breadcrumb($"AUTO-FAILOVER #{_failoverAttempts} -> {next.Name}");
        await Task.Delay(700);
        if (!Tester.IsRunning && Vpn.State == VpnConnectState.Disconnected)
            await Vpn.ConnectAsync(next);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (!Settings.ScreenOffPause) return;
        if (e.Mode == PowerModes.Suspend && Vpn.State is VpnConnectState.Connected or VpnConnectState.Connecting)
        {
            _pausedOnSleepUuid = Vpn.ActiveProfileUuid;
            _ = Vpn.DisconnectAsync(userInitiated: false);
        }
        else if (e.Mode == PowerModes.Resume && !string.IsNullOrEmpty(_pausedOnSleepUuid))
        {
            var uuid = _pausedOnSleepUuid;
            _pausedOnSleepUuid = string.Empty;
            var p = FindProfile(uuid);
            if (p != null && OpenVpnManager.IsAdministrator())
                _ = Vpn.ConnectAsync(p);
        }
    }

    private long _lastNetEventMs;
    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (!Settings.NetChangeReconnect || Vpn.State != VpnConnectState.Connected || Tester.IsRunning) return;
        var now = Environment.TickCount64;
        // Ignore Wintun/OpenVPN virtual interface churn right after tunnel comes up
        if (_connectedAtTickMs > 0 && now - _connectedAtTickMs < 15000) return;
        if (now - _lastNetEventMs < 5000) return;

        var curSig = CapturePhysicalNetworkSignature();
        if (string.IsNullOrEmpty(curSig)) return;
        if (!string.IsNullOrEmpty(_connectedPhysicalNetSig) &&
            curSig.Equals(_connectedPhysicalNetSig, StringComparison.Ordinal))
        {
            return;
        }

        _lastNetEventMs = now;
        _connectedPhysicalNetSig = curSig;
        var active = FindProfile(Vpn.ActiveProfileUuid);
        if (active != null && !Tester.IsRunning)
        {
            Diag.Breadcrumb("NET_CHANGE reconnect");
            _ = Vpn.ConnectAsync(active);
        }
    }

    public static bool IsVirtualVpnAdapter(NetworkInterfaceType type, string? name, string? description)
    {
        if (type == NetworkInterfaceType.Loopback || type == NetworkInterfaceType.Tunnel)
            return true;
        var combined = $"{name} {description}".ToLowerInvariant();
        return combined.Contains("wintun") ||
               combined.Contains("tap-windows") ||
               combined.Contains("tap0901") ||
               combined.Contains("openvpn") ||
               combined.Contains("wireguard") ||
               combined.Contains("vethernet") ||
               combined.Contains("hyper-v") ||
               combined.Contains("wsl") ||
               combined.Contains("vmware") ||
               combined.Contains("virtualbox");
    }

    public static bool IsVirtualVpnInterface(NetworkInterface nic) =>
        IsVirtualVpnAdapter(nic.NetworkInterfaceType, nic.Name, nic.Description);

    public static bool IsPhysicalNetworkUp()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return false;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (IsVirtualVpnInterface(nic)) continue;
                var props = nic.GetIPProperties();
                bool hasIp = props.UnicastAddresses.Any(u =>
                    u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                    !System.Net.IPAddress.IsLoopback(u.Address) &&
                    !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));
                if (hasIp) return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static string CapturePhysicalNetworkSignature()
    {
        try
        {
            var parts = new List<string>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (IsVirtualVpnInterface(nic)) continue;
                var props = nic.GetIPProperties();
                var ips = props.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                                !System.Net.IPAddress.IsLoopback(u.Address) &&
                                !u.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    .Select(u => u.Address.ToString())
                    .OrderBy(x => x, StringComparer.Ordinal)
                    .ToList();
                if (ips.Count == 0) continue;
                var gws = props.GatewayAddresses
                    .Where(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    .Select(g => g.Address.ToString())
                    .OrderBy(x => x, StringComparer.Ordinal);
                parts.Add($"{nic.Id}:{string.Join(",", ips)}>{string.Join(",", gws)}");
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join("|", parts);
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task RefreshPublicIpAsync()
    {
        try
        {
            var info = await GeoIp.CheckPublicIpAsync();
            if (info != null)
            {
                CurrentIpInfo = info;
                UiEvent?.Invoke("ipUpdated", info);
                StateSnapshotChanged?.Invoke();
            }
        }
        catch { }
    }

    public async Task<long?> RefreshLivePingAsync()
    {
        if (Vpn.State != VpnConnectState.Connected)
        {
            ConnectedLivePingMs = null;
            return null;
        }
        try
        {
            using var p = new Ping();
            var reply = await p.SendPingAsync("1.1.1.1", 2500);
            if (reply.Status == IPStatus.Success)
            {
                ConnectedLivePingMs = Math.Max(1, reply.RoundtripTime);
                UiEvent?.Invoke("connectionChanged", GetConnectionDto());
                return ConnectedLivePingMs;
            }
        }
        catch { }
        return ConnectedLivePingMs;
    }

    public void NotifyConnectionChanged() =>
        UiEvent?.Invoke("connectionChanged", GetConnectionDto());

    public object GetConnectionDto()
    {
        var active = FindProfile(Vpn.ActiveProfileUuid);
        return new
        {
            state = Vpn.State.ToString().ToLowerInvariant(),
            activeUuid = Vpn.ActiveProfileUuid,
            activeName = Vpn.ActiveProfileName,
            activeFlag = active != null ? CountryCodes.FlagCodeForProfile(active) : "",
            tunnelIp = Vpn.AssignedTunnelIp,
            connectedSinceMs = Vpn.ConnectedSinceMs,
            downBps = Vpn.CurrentDownBps,
            upBps = Vpn.CurrentUpBps,
            downBytes = Vpn.TotalDownBytes,
            upBytes = Vpn.TotalUpBytes,
            detail = string.IsNullOrEmpty(Vpn.StatusDetail) ? _lastConnectError : Vpn.StatusDetail,
            livePingMs = ConnectedLivePingMs,
            isAdmin = OpenVpnManager.IsAdministrator(),
            ipInfo = CurrentIpInfo,
            splitTunnel = new
            {
                active = SplitTunnel.IsActive,
                mode = SplitTunnel.ActiveMode,
                appCount = SplitTunnel.ActiveAppCount,
                tcpCount = SplitTunnel.RoutedTcpCount,
                udpCount = SplitTunnel.RoutedUdpCount,
                error = SplitTunnel.LastError
            }
        };
    }

    public void RaiseProfilesChanged()
    {
        StateSnapshotChanged?.Invoke();
        UiEvent?.Invoke("profilesChanged", null);
    }

    public object GetFullStateDto()
    {
        List<VpnProfile> list;
        HashSet<string> favs;
        CategoryState catState;
        StaleState stale;
        lock (_profilesLock)
        {
            list = Profiles.ToList();
            favs = new HashSet<string>(Favorites, StringComparer.OrdinalIgnoreCase);
            catState = Categories;
            stale = Stale;
        }

        var orderedCategories = ProfileLogicService.GetAllCategories(catState, list);
        var (emptyAuto, emptyManual) = ProfileLogicService.GetEmptyCategories(catState, list);
        var manualSet = new HashSet<string>(catState.ManualCategories, StringComparer.OrdinalIgnoreCase);
        var stats = Storage.LoadServerStats();
        var dedupCount = ProfileLogicService.PlanSmartDeduplication(list, favs, manualSet, Vpn.ActiveProfileUuid).ToRemove.Count;
        var deadCount = ProfileLogicService.FindDeadServers(list, stats, Vpn.ActiveProfileUuid, 2, 1).Count;
        var failedCount = list.Count(p => p.Uuid != Vpn.ActiveProfileUuid && ProfileLogicService.IsFailed(p));
        var untestedCount = list.Count(p => p.Uuid != Vpn.ActiveProfileUuid && !ProfileLogicService.IsTested(p));
        var smartDot = ProfileLogicService.HasSmartMaintenanceHint(list, catState, favs, stats, Vpn.ActiveProfileUuid);
        var testingSet = Tester.GetTestingUuidsSnapshot();
        var (savedUser, _) = Storage.LoadSharedCredentials();
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return new
        {
            appVersion = AppConstants.VersionName,
            isAdmin = OpenVpnManager.IsAdministrator(),
            connection = GetConnectionDto(),
            settings = Settings,
            hasSavedSharedCreds = !string.IsNullOrEmpty(savedUser),
            savedSharedUsername = savedUser,
            hasSavedCrash = Diag.HasSavedCrash,
            smartDot,
            maintenance = new
            {
                emptyAutoCount = emptyAuto.Count,
                emptyManualCount = emptyManual.Count,
                duplicateCount = dedupCount,
                deadCount,
                failedCount,
                untestedCount
            },
            testingUuids = testingSet.ToArray(),
            testRunning = Tester.IsRunning,
            redetectRunning = _isRedetectRunning,
            categories = orderedCategories.Select(c => new
            {
                name = c,
                flag = CountryCodes.FlagCodeForCategory(c),
                isManual = manualSet.Contains(c),
                isNewGroup = IsGroupNewLocked(catState, c, nowMs),
                hasNewConfigs = HasGroupNewConfigsLocked(catState, c, nowMs),
                count = list.Count(p => p.Groups.Contains(c, StringComparer.OrdinalIgnoreCase))
            }).ToList(),
            profiles = list.Select(p => new
            {
                uuid = p.Uuid,
                name = p.Name,
                host = p.PrimaryRemoteHost,
                port = p.PrimaryRemotePort,
                useUdp = p.UseUdp,
                requiresAuth = p.RequiresAuth,
                hasCredentials = p.HasCredentials,
                username = p.Username,
                groups = p.Groups,
                category = p.Category,
                flag = CountryCodes.FlagCodeForProfile(p),
                lastUsed = p.LastUsed,
                lastPingMs = p.LastPingMs,
                lastPingTime = p.LastPingTime,
                lastPingResult = p.LastPingResult,
                lastRealMs = p.LastRealMs,
                lastRealTime = p.LastRealTime,
                lastRealResult = p.LastRealResult,
                isFavorite = favs.Contains(p.Uuid),
                isStalePing = stale.PingUuids.Contains(p.Uuid),
                isStaleReal = stale.RealUuids.Contains(p.Uuid),
                isNew = IsProfileNewLocked(catState, p, nowMs),
                isHealthy = ProfileLogicService.IsHealthy(p),
                isTested = ProfileLogicService.IsTested(p),
                isFailed = ProfileLogicService.IsFailed(p)
            }).ToList()
        };
    }

    public async Task ConnectOrToggleAsync(string uuid)
    {
        if (Tester.IsRunning) return;
        if (Vpn.State != VpnConnectState.Disconnected &&
            (string.Equals(Vpn.ActiveProfileUuid, uuid, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(uuid)))
        {
            await Vpn.DisconnectAsync(userInitiated: true);
            return;
        }
        var target = FindProfile(uuid) ?? FindProfile(Settings.DefaultVpnUuid) ?? LastUsedOrFirst();
        if (target == null) return;
        if (!OpenVpnManager.IsAdministrator())
        {
            _lastConnectError = "Administrator permission required";
            UiEvent?.Invoke("adminRequired", new { action = "connect", uuid = target.Uuid });
            return;
        }
        await Vpn.ConnectAsync(target);
    }

    public async Task ConnectBestAsync(IEnumerable<string>? candidateUuids = null)
    {
        if (Tester.IsRunning) return;
        var pool = candidateUuids == null
            ? GetProfilesCopy()
            : GetProfilesCopy().Where(p => candidateUuids.Contains(p.Uuid, StringComparer.OrdinalIgnoreCase)).ToList();
        var best = ProfileLogicService.BestProfile(pool, Stale);
        if (best == null)
        {
            UiEvent?.Invoke("toastKey", new { key = "minab_best_none" });
            return;
        }
        if (!OpenVpnManager.IsAdministrator())
        {
            UiEvent?.Invoke("adminRequired", new { action = "connect", uuid = best.Uuid });
            return;
        }
        await Vpn.ConnectAsync(best);
    }

    public VpnProfile? LastUsedOrFirst()
    {
        var list = GetProfilesCopy();
        if (list.Count == 0) return null;
        return list.OrderByDescending(p => p.LastUsed).FirstOrDefault() ?? list[0];
    }

    public async Task<(int Imported, int Skipped, int Failed, List<string> ImportedUuids)> BulkImportAsync(
        IEnumerable<(string FileName, byte[] Bytes)> files,
        string? targetGroup,
        bool autoDetectCountry,
        string? username,
        string? password,
        bool skipIpDetection)
    {
        var existing = GetProfilesCopy();
        var (parsed, skipped, failed) = BackupService.ExtractImportEntries(files, existing, skipDuplicates: true);
        if (parsed.Count == 0)
            return (0, skipped, failed, new List<string>());

        bool applyCreds = !string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password);
        bool useFixedGroup = !string.IsNullOrWhiteSpace(targetGroup) &&
                             !targetGroup.Equals("__auto__", StringComparison.OrdinalIgnoreCase);

        lock (_profilesLock)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (useFixedGroup && targetGroup != null)
            {
                var g = ProfileLogicService.NormaliseCategory(targetGroup);
                bool brandNew = !Categories.Categories.Contains(g, StringComparer.OrdinalIgnoreCase) &&
                                !Profiles.Any(x => x.Groups.Contains(g, StringComparer.OrdinalIgnoreCase));
                if (!Categories.Categories.Contains(g, StringComparer.OrdinalIgnoreCase))
                    Categories.Categories.Add(g);
                if (!Categories.ManualCategories.Contains(g, StringComparer.OrdinalIgnoreCase))
                    Categories.ManualCategories.Add(g);
                if (brandNew)
                    Categories.GroupCreatedAtMs[g] = nowMs;
            }

            foreach (var p in parsed)
            {
                p.ImportedAtMs = nowMs;
                if (useFixedGroup && targetGroup != null)
                {
                    var g = ProfileLogicService.NormaliseCategory(targetGroup);
                    ProfileLogicService.SetProfileSingleGroup(p, g);
                    Categories.GroupNewConfigAtMs[g] = nowMs;
                }
                else
                {
                    var offline = CountryCodes.GuessOfflineCountryName(p.Name, p.PrimaryRemoteHost);
                    if (!string.IsNullOrEmpty(offline))
                    {
                        bool brandNew = !Categories.Categories.Contains(offline, StringComparer.OrdinalIgnoreCase) &&
                                        !Profiles.Any(x => x.Groups.Contains(offline, StringComparer.OrdinalIgnoreCase));
                        ProfileLogicService.SetProfileSingleGroup(p, offline);
                        if (!Categories.Categories.Contains(offline, StringComparer.OrdinalIgnoreCase))
                            Categories.Categories.Add(offline);
                        if (brandNew)
                            Categories.GroupCreatedAtMs[offline] = nowMs;
                        Categories.GroupNewConfigAtMs[offline] = nowMs;
                    }
                    else
                    {
                        Categories.GroupNewConfigAtMs[AppConstants.DefaultCategory] = nowMs;
                    }
                }

                if (applyCreds)
                {
                    p.Username = username ?? string.Empty;
                    p.Password = password ?? string.Empty;
                }
                Profiles.Add(p);
            }
            Settings.LastImportedUuids = parsed.Select(p => p.Uuid).ToList();
            SaveAllProfilesAndMeta();
        }
        UiEvent?.Invoke("profilesChanged", null);

        if (!useFixedGroup && autoDetectCountry && !skipIpDetection)
        {
            _ = Task.Run(() => RedetectCountriesAsync(parsed, forceRefresh: false, assignGroups: true, replaceInFlight: false));
        }

        return (parsed.Count, skipped, failed, parsed.Select(p => p.Uuid).ToList());
    }

    public async Task<int> RedetectCountriesAsync(
        IReadOnlyList<VpnProfile> targets,
        bool forceRefresh,
        bool assignGroups = true,
        bool replaceInFlight = true)
    {
        if (targets.Count == 0) return 0;
        if (replaceInFlight)
            _redetectCts?.Cancel();

        await _redetectGate.WaitAsync();
        var cts = new CancellationTokenSource();
        _redetectCts = cts;
        _isRedetectRunning = true;
        UiEvent?.Invoke("redetectProgress", new { running = true, done = 0, total = targets.Count });

        int updated = 0;
        try
        {
            updated = await GeoIp.DetectCountriesForProfilesAsync(
                targets,
                forceRefresh,
                (done, total, profile, countryName) =>
                {
                    if (assignGroups && !string.IsNullOrEmpty(countryName))
                    {
                        lock (_profilesLock)
                        {
                            var onlyDefaultOrAuto = profile.Groups.All(g =>
                                g.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase) ||
                                !Categories.ManualCategories.Contains(g, StringComparer.OrdinalIgnoreCase));
                            if (onlyDefaultOrAuto || forceRefresh)
                            {
                                var manualKept = profile.Groups
                                    .Where(g => Categories.ManualCategories.Contains(g, StringComparer.OrdinalIgnoreCase))
                                    .ToList();
                                bool brandNew = !Categories.Categories.Contains(countryName, StringComparer.OrdinalIgnoreCase) &&
                                                !Profiles.Any(x => x.Groups.Contains(countryName, StringComparer.OrdinalIgnoreCase));
                                profile.Groups = new List<string> { countryName };
                                foreach (var mg in manualKept)
                                    ProfileLogicService.AddGroupToProfile(profile, mg);
                                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                                if (brandNew)
                                    Categories.GroupCreatedAtMs[countryName] = nowMs;
                                if (profile.ImportedAtMs > 0 && nowMs - profile.ImportedAtMs <= NewBadgeWindowMs)
                                    Categories.GroupNewConfigAtMs[countryName] = nowMs;
                            }
                            if (!Categories.Categories.Contains(countryName, StringComparer.OrdinalIgnoreCase))
                                Categories.Categories.Add(countryName);
                        }
                    }
                    UiEvent?.Invoke("redetectProgress", new
                    {
                        running = true,
                        done,
                        total,
                        name = profile.Name,
                        country = countryName ?? ""
                    });
                },
                cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _isRedetectRunning = false;
            _redetectGate.Release();
            SaveAllProfilesAndMeta();
            UiEvent?.Invoke("redetectProgress", new { running = false, done = targets.Count, total = targets.Count, updated });
            UiEvent?.Invoke("profilesChanged", null);
            StateSnapshotChanged?.Invoke();
        }
        return updated;
    }

    public const long NewBadgeWindowMs = 24L * 60 * 60 * 1000L;

    public static bool IsProfileNewLocked(CategoryState cats, VpnProfile p, long nowMs) =>
        p.ImportedAtMs > 0 &&
        nowMs - p.ImportedAtMs <= NewBadgeWindowMs &&
        (!cats.ProfileSeenAtMs.TryGetValue(p.Uuid, out var seen) || seen < p.ImportedAtMs);

    public static bool IsGroupNewLocked(CategoryState cats, string group, long nowMs) =>
        cats.GroupCreatedAtMs.TryGetValue(group, out var created) &&
        created > 0 &&
        nowMs - created <= NewBadgeWindowMs &&
        (!cats.GroupSeenAtMs.TryGetValue(group, out var seen) || seen < created);

    public static bool HasGroupNewConfigsLocked(CategoryState cats, string group, long nowMs) =>
        cats.GroupNewConfigAtMs.TryGetValue(group, out var added) &&
        added > 0 &&
        nowMs - added <= NewBadgeWindowMs &&
        (!cats.GroupSeenAtMs.TryGetValue(group, out var seen) || seen < added);

    public void StampNewManualGroup(string groupName)
    {
        var g = ProfileLogicService.NormaliseCategory(groupName);
        if (string.IsNullOrEmpty(g) || g.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase))
            return;
        lock (_profilesLock)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Categories.GroupCreatedAtMs[g] = nowMs;
        }
    }

    public void MarkGroupSeen(string? groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName)) return;
        lock (_profilesLock)
        {
            Categories.GroupSeenAtMs[groupName.Trim()] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SaveAllProfilesAndMeta();
        }
    }

    public void MarkProfileSeen(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return;
        lock (_profilesLock)
        {
            Categories.ProfileSeenAtMs[uuid.Trim()] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SaveAllProfilesAndMeta();
        }
    }

    public void CancelRedetectIp()
    {
        try { _redetectCts?.Cancel(); } catch { }
    }

    public static void ApplyStartWithWindows(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue("MinabOpenVPN", $"\"{exe}\" --minimized");
            }
            else
            {
                key.DeleteValue("MinabOpenVPN", throwOnMissingValue: false);
            }
        }
        catch
        {
        }
    }

    public static bool CreateDesktopShortcut()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var lnk = Path.Combine(desktop, "Minab OpenVPN.lnk").Replace("'", "''");
            var target = exe.Replace("'", "''");
            var workDir = (Path.GetDirectoryName(exe) ?? "").Replace("'", "''");
            var script = $"$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{lnk}'); $s.TargetPath = '{target}'; $s.WorkingDirectory = '{workDir}'; $s.IconLocation = '{target},0'; $s.Description = 'Minab OpenVPN'; $s.Save()";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand {encoded}",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            return p != null && p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private const string OvpnProgId = "MinabOpenVPN.OvpnFile";

    public static bool IsOvpnFileAssociated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            using var ext = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.ovpn");
            var progId = ext?.GetValue(null) as string;
            if (!string.Equals(progId, OvpnProgId, StringComparison.OrdinalIgnoreCase))
                return false;
            using var cmd = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{OvpnProgId}\shell\open\command");
            var cmdVal = cmd?.GetValue(null) as string ?? "";
            return cmdVal.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool RegisterOvpnFileAssociation()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;

            using (var ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.ovpn"))
            {
                ext?.SetValue(null, OvpnProgId);
                ext?.SetValue("Content Type", "application/x-openvpn-profile");
                ext?.SetValue("PerceivedType", "text");
            }
            using (var prog = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{OvpnProgId}"))
            {
                prog?.SetValue(null, "OpenVPN Configuration File");
            }
            using (var icon = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{OvpnProgId}\DefaultIcon"))
            {
                icon?.SetValue(null, $"\"{exe}\",0");
            }
            using (var cmd = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{OvpnProgId}\shell\open\command"))
            {
                cmd?.SetValue(null, $"\"{exe}\" \"%1\"");
            }

            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        }
        catch { }
        SplitTunnel.Dispose();
        Vpn.Dispose();
    }
}
