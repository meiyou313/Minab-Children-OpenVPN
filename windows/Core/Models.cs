using System.Text.Json.Serialization;

namespace MinabOpenVPN.Core;

public static class AppConstants
{
    public const string AppName = "Minab OpenVPN";
    public const string VersionName = "0.9.9.0-beta";
    public const int VersionCode = 37;
    public const string DefaultCategory = "Uncategorized";
    public const string RepoOwner = "meiyou313";
    public const string RepoName = "Minab-Children-OpenVPN";
    public const string GithubUrl = "https://github.com/meiyou313/Minab-Children-OpenVPN";
    public const string ReleasesUrl = "https://github.com/meiyou313/Minab-Children-OpenVPN/releases";
    public const string IssuesUrl = "https://github.com/meiyou313/Minab-Children-OpenVPN/issues";

    public const int SortName = 0;
    public const int SortPing = 1;
    public const int SortReal = 2;
    public const int SortLru = 3;
    public const int SortCountry = 4;
}

public static class RealTestSettingsDefaults
{
    public const int RecommendedWaitSeconds = 20;
    public const int MinWaitSeconds = 5;
    public const int MaxWaitSeconds = 45;

    public const int AllServers = 0;
    public const int RecommendedMaxServers = 10;
    public const int MinMaxServers = 1;
    public const int MaxMaxServers = 100;

    public const bool RecommendedTestUnpinged = false;
    public const string RecommendedTestUrl = "https://api.telegram.org/";

    public static readonly string[] PresetUrls =
    {
        "https://api.telegram.org/",
        "https://web.telegram.org/",
        "https://www.google.com/generate_204",
        "https://www.youtube.com/generate_204",
        "https://www.instagram.com/",
        "https://x.com/",
        "https://api.github.com/",
        "https://www.cloudflare.com/cdn-cgi/trace",
        "https://cp.cloudflare.com/generate_204",
        "https://1.1.1.1/"
    };

    public static readonly string[] PresetLabels =
    {
        "api.telegram.org (Telegram API)",
        "web.telegram.org (Telegram Web)",
        "google.com (Google 204)",
        "youtube.com (YouTube)",
        "instagram.com (Instagram)",
        "x.com (X / Twitter)",
        "api.github.com (GitHub API)",
        "cloudflare.com (Trace)",
        "cp.cloudflare.com (Cloudflare 204)",
        "1.1.1.1 (Cloudflare DNS)"
    };
}

public sealed class VpnProfile
{
    public string Uuid { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "config";
    public string RawOvpn { get; set; } = string.Empty;
    public string PrimaryRemoteHost { get; set; } = string.Empty;
    public int PrimaryRemotePort { get; set; } = 1194;
    public bool UseUdp { get; set; } = true;
    public bool RequiresAuth { get; set; } = true;

    [JsonIgnore]
    public string Username { get; set; } = string.Empty;

    [JsonIgnore]
    public string Password { get; set; } = string.Empty;

    public string EncUsername { get; set; } = string.Empty;
    public string EncPassword { get; set; } = string.Empty;

    public List<string> Groups { get; set; } = new() { AppConstants.DefaultCategory };

    [JsonIgnore]
    public string Category => Groups.Count > 0 ? Groups[0] : AppConstants.DefaultCategory;

    public long LastUsed { get; set; }
    public long LastPingMs { get; set; } = -1;
    public long LastPingTime { get; set; }
    public string LastPingResult { get; set; } = string.Empty;

    public long LastRealMs { get; set; } = -1;
    public long LastRealTime { get; set; }
    public string LastRealResult { get; set; } = string.Empty;

    public string DetectedCountryCode { get; set; } = string.Empty;
    public string ResolvedIp { get; set; } = string.Empty;
    public long ImportedAtMs { get; set; }

    [JsonIgnore]
    public bool HasCredentials => !string.IsNullOrEmpty(Username) || !string.IsNullOrEmpty(Password);

    public string GetGroupsDisplayText()
    {
        if (Groups.Count == 0) return AppConstants.DefaultCategory;
        return string.Join(" · ", Groups);
    }

    public VpnProfile CloneForSnapshot() => new()
    {
        Uuid = Uuid,
        Name = Name,
        RawOvpn = RawOvpn,
        PrimaryRemoteHost = PrimaryRemoteHost,
        PrimaryRemotePort = PrimaryRemotePort,
        UseUdp = UseUdp,
        RequiresAuth = RequiresAuth,
        Username = Username,
        Password = Password,
        EncUsername = EncUsername,
        EncPassword = EncPassword,
        Groups = new List<string>(Groups),
        LastUsed = LastUsed,
        LastPingMs = LastPingMs,
        LastPingTime = LastPingTime,
        LastPingResult = LastPingResult,
        LastRealMs = LastRealMs,
        LastRealTime = LastRealTime,
        LastRealResult = LastRealResult,
        DetectedCountryCode = DetectedCountryCode,
        ResolvedIp = ResolvedIp,
        ImportedAtMs = ImportedAtMs
    };
}

public sealed class CategoryState
{
    public List<string> Categories { get; set; } = new();
    public List<string> ManualCategories { get; set; } = new();
    public List<string> CustomOrder { get; set; } = new();
    public Dictionary<string, long> GroupCreatedAtMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> GroupNewConfigAtMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> GroupSeenAtMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> ProfileSeenAtMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class StaleState
{
    public HashSet<string> PingUuids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> RealUuids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class SharedCredentialsData
{
    public string EncUsername { get; set; } = string.Empty;
    public string EncPassword { get; set; } = string.Empty;
}

public sealed class AppSettings
{
    public int ThemeMode { get; set; } // 0=system, 1=light, 2=dark
    public string Language { get; set; } = "system";
    public int SortMode { get; set; } = AppConstants.SortReal;

    public bool AutoFailover { get; set; } = true;
    public bool NetChangeReconnect { get; set; } = true;
    public bool ShowSpeedNotification { get; set; } = true;
    public bool ShowConnectionPopup { get; set; } = true;
    public bool PlayConnectionSound { get; set; } = false;
    public string DefaultVpnUuid { get; set; } = string.Empty;
    public bool KeepVpnConnected { get; set; }
    public bool EncryptProfiles { get; set; } = true;
    public bool UseSystemProxy { get; set; }
    public bool ScreenOffPause { get; set; }
    public bool ShowLogWindow { get; set; }
    public string CustomOpenVpnPath { get; set; } = string.Empty;

    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool FloatingWidgetEnabled { get; set; }
    public int FloatingWidgetX { get; set; } = -1;
    public int FloatingWidgetY { get; set; } = -1;
    public int WindowWidth { get; set; } = 480;
    public int WindowHeight { get; set; } = 830;
    public int WindowX { get; set; } = -1;
    public int WindowY { get; set; } = -1;
    public bool WrapGroupChips { get; set; } = false;

    public string PerAppMode { get; set; } = "off"; // "off", "include", "exclude"
    public List<string> PerAppPaths { get; set; } = new();
    public bool PerAppRouteDns { get; set; } = true;

    public List<string> BypassRoutes { get; set; } = new();

    public int RealTestWaitSeconds { get; set; } = RealTestSettingsDefaults.RecommendedWaitSeconds;
    public int RealTestMaxServers { get; set; } = RealTestSettingsDefaults.RecommendedMaxServers;
    public bool RealTestUnpinged { get; set; } = RealTestSettingsDefaults.RecommendedTestUnpinged;
    public string RealTestUrl { get; set; } = RealTestSettingsDefaults.RecommendedTestUrl;

    public List<string> LastImportedUuids { get; set; } = new();
}

public sealed class ServerStat
{
    public string Uuid { get; set; } = string.Empty;
    public int RealTests { get; set; }
    public int RealPasses { get; set; }
    public int PingTests { get; set; }
    public int PingPasses { get; set; }
    public List<string> FailedNetworks { get; set; } = new();
    public long LastTestedMs { get; set; }
    public long LastPassedMs { get; set; }

    [JsonIgnore]
    public int TotalTests => RealTests + PingTests;

    [JsonIgnore]
    public int TotalPasses => RealPasses + PingPasses;
}

public sealed class TestRunResultItem
{
    public string Uuid { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = AppConstants.DefaultCategory;
    public long Ms { get; set; }
    public bool Passed { get; set; }
}

public sealed class TestRunRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public long TimestampMs { get; set; }
    public bool IsRealTest { get; set; }
    public string TargetHost { get; set; } = string.Empty;
    public string NetworkType { get; set; } = "Other";
    public string NetworkFingerprint { get; set; } = "Other";
    public string NetworkLabel { get; set; } = "Other";
    public int TestedCount { get; set; }
    public int WorkingCount { get; set; }
    public List<TestRunResultItem> Results { get; set; } = new();
}

public sealed class GeoCacheEntry
{
    public string Code { get; set; } = string.Empty;
    public long TimestampMs { get; set; }
}

public sealed class BackupPreview
{
    public bool WasBackup { get; set; }
    public int Version { get; set; }
    public string Scope { get; set; } = "all";
    public string ScopeLabel { get; set; } = "All";
    public int ProfileCount { get; set; }
    public string ExportedAtFormatted { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
}

public sealed class RestoreResult
{
    public bool WasBackup { get; set; }
    public int Imported { get; set; }
    public int SkippedDuplicates { get; set; }
    public int Failed { get; set; }
    public int ProfilesRestored { get; set; }
    public string Scope { get; set; } = "all";
    public string ScopeLabel { get; set; } = "All";
    public string ExportedAtFormatted { get; set; } = string.Empty;
    public string? Error { get; set; }
}

public enum VpnConnectState
{
    Disconnected,
    Connecting,
    Connected,
    Disconnecting
}

public sealed class TrafficPoint
{
    public long TimestampMs { get; set; }
    public long DownBps { get; set; }
    public long UpBps { get; set; }
}

public sealed class UsageBucket
{
    public string Label { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public bool Current { get; set; }
    public string Detail { get; set; } = string.Empty;
}

public sealed class PublicIpInfo
{
    public string Ip { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public string CountryName { get; set; } = string.Empty;
    public string Isp { get; set; } = string.Empty;
}

public sealed class UpdateCheckResult
{
    public bool Checked { get; set; }
    public bool UpdateAvailable { get; set; }
    public bool Failed { get; set; }
    public bool Cancelled { get; set; }
    public string LatestTag { get; set; } = string.Empty;
    public string CurrentVersion { get; set; } = AppConstants.VersionName;
    public string DownloadUrl { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = AppConstants.ReleasesUrl;
    public string AssetName { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public string PublishedAt { get; set; } = string.Empty;
}

public sealed class ResultSnapshot
{
    public long PingMs { get; set; }
    public long PingTime { get; set; }
    public string PingResult { get; set; } = string.Empty;
    public long RealMs { get; set; }
    public long RealTime { get; set; }
    public string RealResult { get; set; } = string.Empty;
    public bool HadPing { get; set; }
    public bool HadReal { get; set; }
}
