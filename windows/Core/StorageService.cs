using System.Globalization;
using System.Text.Json;

namespace MinabOpenVPN.Core;

public sealed class StorageService
{
    private const int KeepUsageDays = 400;
    private const long GeoCacheTtlMs = 30L * 24 * 60 * 60 * 1000;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _lock = new();
    public string DataDir { get; }

    public StorageService(string? customDataDir = null)
    {
        if (!string.IsNullOrWhiteSpace(customDataDir))
        {
            DataDir = customDataDir;
        }
        else
        {
            var baseDir = AppContext.BaseDirectory;
            var portableFlag = Path.Combine(baseDir, "portable.txt");
            DataDir = File.Exists(portableFlag)
                ? Path.Combine(baseDir, "data")
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "MinabOpenVPN");
        }
        Directory.CreateDirectory(DataDir);
    }

    private string PathFor(string file) => Path.Combine(DataDir, file);

    private T ReadJson<T>(string file, Func<T> fallbackFactory)
    {
        lock (_lock)
        {
            var path = PathFor(file);
            if (!File.Exists(path)) return fallbackFactory();
            try
            {
                var json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return fallbackFactory();
                return JsonSerializer.Deserialize<T>(json, JsonOpts) ?? fallbackFactory();
            }
            catch
            {
                return fallbackFactory();
            }
        }
    }

    private void WriteJson<T>(string file, T data)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(DataDir);
            var path = PathFor(file);
            var tmp = path + ".tmp";
            var json = JsonSerializer.Serialize(data, JsonOpts);
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
    }

    // --- Profiles ---

    public List<VpnProfile> LoadProfiles()
    {
        lock (_lock)
        {
            var list = ReadJson("profiles.json", () => new List<VpnProfile>());
            foreach (var p in list)
            {
                p.Username = DpapiCrypto.Unprotect(p.EncUsername);
                p.Password = DpapiCrypto.Unprotect(p.EncPassword);
                if (p.Groups.Count == 0)
                    p.Groups.Add(AppConstants.DefaultCategory);
            }
            return list;
        }
    }

    public void SaveProfiles(List<VpnProfile> profiles)
    {
        lock (_lock)
        {
            var encrypt = LoadSettings().EncryptProfiles;
            foreach (var p in profiles)
            {
                p.EncUsername = encrypt ? DpapiCrypto.Protect(p.Username) : p.Username;
                p.EncPassword = encrypt ? DpapiCrypto.Protect(p.Password) : p.Password;
                if (p.Groups.Count == 0)
                    p.Groups.Add(AppConstants.DefaultCategory);
            }
            WriteJson("profiles.json", profiles);
        }
    }

    // --- Categories ---

    public CategoryState LoadCategories() => ReadJson("categories.json", () => new CategoryState());
    public void SaveCategories(CategoryState state) => WriteJson("categories.json", state);

    // --- Favorites ---

    public HashSet<string> LoadFavorites()
    {
        var list = ReadJson("favorites.json", () => new List<string>());
        return new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
    }

    public void SaveFavorites(HashSet<string> favorites) =>
        WriteJson("favorites.json", favorites.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList());

    // --- Stale Ping/Real Sets ---

    public StaleState LoadStale() => ReadJson("stale.json", () => new StaleState());
    public void SaveStale(StaleState state) => WriteJson("stale.json", state);

    // --- Settings ---

    public AppSettings LoadSettings()
    {
        var s = ReadJson("settings.json", () => new AppSettings());
        s.RealTestWaitSeconds = Math.Clamp(s.RealTestWaitSeconds,
            RealTestSettingsDefaults.MinWaitSeconds, RealTestSettingsDefaults.MaxWaitSeconds);
        s.RealTestMaxServers = s.RealTestMaxServers <= RealTestSettingsDefaults.AllServers
            ? RealTestSettingsDefaults.RecommendedMaxServers
            : Math.Clamp(s.RealTestMaxServers, RealTestSettingsDefaults.MinMaxServers, RealTestSettingsDefaults.MaxMaxServers);
        if (string.IsNullOrWhiteSpace(s.RealTestUrl) ||
            (!s.RealTestUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
             !s.RealTestUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            s.RealTestUrl = RealTestSettingsDefaults.RecommendedTestUrl;
        }
        return s;
    }

    public void SaveSettings(AppSettings settings) => WriteJson("settings.json", settings);

    // --- Shared Default Credentials ---

    public (string Username, string Password) LoadSharedCredentials()
    {
        var data = ReadJson("shared_creds.json", () => new SharedCredentialsData());
        return (DpapiCrypto.Unprotect(data.EncUsername), DpapiCrypto.Unprotect(data.EncPassword));
    }

    public void SaveSharedCredentials(string username, string password)
    {
        WriteJson("shared_creds.json", new SharedCredentialsData
        {
            EncUsername = DpapiCrypto.Protect(username),
            EncPassword = DpapiCrypto.Protect(password)
        });
    }

    // --- Server Stats & Test History ---

    public Dictionary<string, ServerStat> LoadServerStats() =>
        ReadJson("server_stats.json", () => new Dictionary<string, ServerStat>(StringComparer.OrdinalIgnoreCase));

    public void SaveServerStats(Dictionary<string, ServerStat> stats) =>
        WriteJson("server_stats.json", stats);

    public List<TestRunRecord> LoadTestHistory() =>
        ReadJson("test_history.json", () => new List<TestRunRecord>());

    public void SaveTestHistory(List<TestRunRecord> runs)
    {
        if (runs.Count > 30)
            runs = runs.Take(30).ToList();
        WriteJson("test_history.json", runs);
    }

    public Dictionary<string, string> LoadNetworkLabels() =>
        ReadJson("network_labels.json", () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    public void SaveNetworkLabels(Dictionary<string, string> labels) =>
        WriteJson("network_labels.json", labels);

    // --- GeoIP Cache ---

    public string? GetCachedCountryCode(string ip)
    {
        lock (_lock)
        {
            var cache = ReadJson("geoip_cache.json", () => new Dictionary<string, GeoCacheEntry>(StringComparer.OrdinalIgnoreCase));
            if (!cache.TryGetValue(ip, out var entry)) return null;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now - entry.TimestampMs > GeoCacheTtlMs) return null;
            return string.IsNullOrWhiteSpace(entry.Code) ? null : entry.Code;
        }
    }

    public void PutCachedCountryCode(string ip, string code)
    {
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(code)) return;
        lock (_lock)
        {
            var cache = ReadJson("geoip_cache.json", () => new Dictionary<string, GeoCacheEntry>(StringComparer.OrdinalIgnoreCase));
            cache[ip] = new GeoCacheEntry
            {
                Code = code.Trim().ToLowerInvariant(),
                TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            WriteJson("geoip_cache.json", cache);
        }
    }

    // --- Data Usage Store (Daily 50 / Weekly 12 / Monthly 12 matching DataUsageStore.java) ---

    public void RecordTrafficDelta(long diffIn, long diffOut)
    {
        var total = Math.Max(0L, diffIn) + Math.Max(0L, diffOut);
        if (total <= 0) return;
        lock (_lock)
        {
            var map = ReadJson("data_usage.json", () => new Dictionary<string, long>(StringComparer.Ordinal));
            var key = "day_" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            map[key] = map.TryGetValue(key, out var cur) ? cur + total : total;
            PruneOldUsageLocked(map);
            WriteJson("data_usage.json", map);
        }
    }

    private static void PruneOldUsageLocked(Dictionary<string, long> map)
    {
        var cutoff = DateTime.Today.AddDays(-KeepUsageDays);
        var toRemove = new List<string>();
        foreach (var key in map.Keys)
        {
            if (!key.StartsWith("day_", StringComparison.Ordinal)) continue;
            if (DateTime.TryParseExact(key[4..], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dt) && dt < cutoff)
            {
                toRemove.Add(key);
            }
        }
        foreach (var k in toRemove) map.Remove(k);
    }

    private Dictionary<string, long> GetUsageDayMap()
    {
        lock (_lock)
        {
            return ReadJson("data_usage.json", () => new Dictionary<string, long>(StringComparer.Ordinal));
        }
    }

    public List<UsageBucket> GetDailyUsageBuckets()
    {
        var days = GetUsageDayMap();
        var outList = new List<UsageBucket>(50);
        var today = DateTime.Today;
        for (int i = 46; i >= -3; i--)
        {
            var d = today.AddDays(-i);
            var key = "day_" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            days.TryGetValue(key, out var val);
            outList.Add(new UsageBucket
            {
                Label = d.ToString("ddd d", CultureInfo.InvariantCulture),
                Bytes = val,
                Current = i == 0,
                Detail = d.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture)
            });
        }
        return outList;
    }

    public List<UsageBucket> GetWeeklyUsageBuckets()
    {
        var days = GetUsageDayMap();
        var outList = new List<UsageBucket>(12);
        var today = DateTime.Today;
        int diffToMonday = ((int)today.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        var thisMonday = today.AddDays(-diffToMonday);

        for (int w = 11; w >= 0; w--)
        {
            var monday = thisMonday.AddDays(-7 * w);
            var sunday = monday.AddDays(6);
            long sum = 0;
            for (int d = 0; d < 7; d++)
            {
                var cur = monday.AddDays(d);
                var key = "day_" + cur.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (days.TryGetValue(key, out var val)) sum += val;
            }
            outList.Add(new UsageBucket
            {
                Label = monday.ToString("d MMM", CultureInfo.InvariantCulture),
                Bytes = sum,
                Current = w == 0,
                Detail = monday.ToString("d MMM", CultureInfo.InvariantCulture) + " – " +
                         sunday.ToString("d MMM yyyy", CultureInfo.InvariantCulture)
            });
        }
        return outList;
    }

    public List<UsageBucket> GetMonthlyUsageBuckets()
    {
        var days = GetUsageDayMap();
        var outList = new List<UsageBucket>(12);
        var firstOfThisMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        for (int m = 11; m >= 0; m--)
        {
            var first = firstOfThisMonth.AddMonths(-m);
            int daysInMonth = DateTime.DaysInMonth(first.Year, first.Month);
            long sum = 0;
            for (int d = 1; d <= daysInMonth; d++)
            {
                var cur = new DateTime(first.Year, first.Month, d);
                var key = "day_" + cur.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (days.TryGetValue(key, out var val)) sum += val;
            }
            outList.Add(new UsageBucket
            {
                Label = first.ToString("MMM", CultureInfo.InvariantCulture),
                Bytes = sum,
                Current = m == 0,
                Detail = first.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
            });
        }
        return outList;
    }
}
