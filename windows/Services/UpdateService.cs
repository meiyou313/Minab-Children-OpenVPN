using System.Text.Json;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public sealed class UpdateService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly object _ctsLock = new();
    private CancellationTokenSource? _activeCts;
    private UpdateCheckResult? _cached;
    private long _cachedAtMs;

    public UpdateService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"MinabOpenVPN-Windows/{AppConstants.VersionName}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public void CancelActiveCheck()
    {
        lock (_ctsLock)
        {
            try { _activeCts?.Cancel(); } catch { }
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(bool force = false, CancellationToken externalCt = default)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!force && _cached != null && now - _cachedAtMs < 24 * 60 * 60 * 1000L)
            return _cached;

        CancellationTokenSource ownCts;
        lock (_ctsLock)
        {
            try { _activeCts?.Cancel(); } catch { }
            ownCts = new CancellationTokenSource();
            _activeCts = ownCts;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ownCts.Token, externalCt);

        try
        {
            var url = $"https://api.github.com/repos/{AppConstants.RepoOwner}/{AppConstants.RepoName}/releases?per_page=8";
            var json = await _http.GetStringAsync(url, linked.Token);
            var res = ParseReleaseArrayJson(json, AppConstants.VersionName);
            if (!res.Failed)
            {
                _cached = res;
                _cachedAtMs = now;
            }
            return res;
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult
            {
                Checked = true,
                Cancelled = true,
                CurrentVersion = AppConstants.VersionName,
                ReleaseUrl = AppConstants.ReleasesUrl
            };
        }
        catch
        {
            return new UpdateCheckResult
            {
                Checked = true,
                Failed = true,
                CurrentVersion = AppConstants.VersionName,
                ReleaseUrl = AppConstants.ReleasesUrl
            };
        }
        finally
        {
            lock (_ctsLock)
            {
                if (ReferenceEquals(_activeCts, ownCts))
                    _activeCts = null;
            }
            ownCts.Dispose();
        }
    }

    public static UpdateCheckResult ParseReleaseArrayJson(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            return new UpdateCheckResult { Checked = true, UpdateAvailable = false, CurrentVersion = currentVersion };

        JsonElement bestRelease = default;
        int[] bestParts = ParseVersion(currentVersion);
        bool foundBest = false;

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
            var tag = rel.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var parts = ParseVersion(tag);
            if (!foundBest || CompareVersions(parts, bestParts) > 0)
            {
                bestRelease = rel;
                bestParts = parts;
                foundBest = true;
            }
        }

        if (!foundBest)
            return new UpdateCheckResult { Checked = true, UpdateAvailable = false, CurrentVersion = currentVersion };

        var latestTag = bestRelease.TryGetProperty("tag_name", out var tg) ? tg.GetString() ?? "" : "";
        var releaseUrl = bestRelease.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? AppConstants.ReleasesUrl : AppConstants.ReleasesUrl;
        var body = bestRelease.TryGetProperty("body", out var bd) ? (bd.GetString() ?? "").Trim() : string.Empty;
        var pub = bestRelease.TryGetProperty("published_at", out var pa) ? (pa.GetString() ?? "").Trim() : string.Empty;
        var currentParts = ParseVersion(currentVersion);
        bool newer = CompareVersions(bestParts, currentParts) > 0;

        string downloadUrl = releaseUrl;
        string assetName = string.Empty;
        if (bestRelease.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                var dl = a.TryGetProperty("browser_download_url", out var adu) ? adu.GetString() ?? "" : "";
                if (name.Contains("Windows", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    downloadUrl = dl;
                    break;
                }
            }
        }

        return new UpdateCheckResult
        {
            Checked = true,
            UpdateAvailable = newer,
            LatestTag = latestTag,
            CurrentVersion = currentVersion,
            DownloadUrl = downloadUrl,
            ReleaseUrl = releaseUrl,
            AssetName = assetName,
            ReleaseNotes = body,
            PublishedAt = pub
        };
    }

    public static int[] ParseVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new[] { 0 };
        var clean = raw.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        return clean.Split('.').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
    }

    public static int CompareVersions(int[] a, int[] b)
    {
        int len = Math.Max(a.Length, b.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < a.Length ? a[i] : 0;
            int vb = i < b.Length ? b[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }
}
