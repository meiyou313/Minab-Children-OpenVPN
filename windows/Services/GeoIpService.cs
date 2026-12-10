using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public sealed class GeoIpService
{
    private readonly StorageService _storage;
    private readonly HttpClient _http;

    public GeoIpService(StorageService storage)
    {
        _storage = storage;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(5000)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"MinabOpenVPN/{AppConstants.VersionName}");
    }

    public async Task<PublicIpInfo?> CheckPublicIpAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync("https://get.geojs.io/v1/ip/geo.json", ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var ip = root.TryGetProperty("ip", out var ipEl) ? ipEl.GetString() ?? "" : "";
                var code = root.TryGetProperty("country_code", out var ccEl) ? (ccEl.GetString() ?? "").ToLowerInvariant() : "";
                var country = root.TryGetProperty("country", out var cnEl) ? cnEl.GetString() ?? "" : "";
                var org = root.TryGetProperty("organization_name", out var orgEl) ? orgEl.GetString() ?? "" : "";
                if (!string.IsNullOrEmpty(ip))
                {
                    if (string.IsNullOrEmpty(country) && !string.IsNullOrEmpty(code))
                        country = CountryCodes.NameForCode(code) ?? code.ToUpperInvariant();
                    return new PublicIpInfo
                    {
                        Ip = ip,
                        CountryCode = CountryCodes.FlagCodeForCountryCode(code),
                        CountryName = country,
                        Isp = ShortenIsp(org)
                    };
                }
            }
        }
        catch
        {
        }

        try
        {
            using var resp = await _http.GetAsync("https://ipwho.is/", ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var ip = root.TryGetProperty("ip", out var ipEl) ? ipEl.GetString() ?? "" : "";
                var code = root.TryGetProperty("country_code", out var ccEl) ? (ccEl.GetString() ?? "").ToLowerInvariant() : "";
                var country = root.TryGetProperty("country", out var cnEl) ? cnEl.GetString() ?? "" : "";
                string isp = string.Empty;
                if (root.TryGetProperty("connection", out var connEl) &&
                    connEl.TryGetProperty("isp", out var ispEl))
                {
                    isp = ShortenIsp(ispEl.GetString() ?? "");
                }
                if (!string.IsNullOrEmpty(ip))
                {
                    return new PublicIpInfo
                    {
                        Ip = ip,
                        CountryCode = CountryCodes.FlagCodeForCountryCode(code),
                        CountryName = country,
                        Isp = isp
                    };
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public async Task<string?> LookupCountryCodeForIpAsync(string ip, bool forceRefresh, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ip)) return null;
        if (!forceRefresh)
        {
            var cached = _storage.GetCachedCountryCode(ip);
            if (!string.IsNullOrEmpty(cached)) return cached;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            var code = await QueryAllProvidersOnceAsync(ip, ct);
            if (!string.IsNullOrEmpty(code))
            {
                _storage.PutCachedCountryCode(ip, code);
                return code;
            }
            if (attempt == 0)
            {
                try { await Task.Delay(250, ct); }
                catch (OperationCanceledException) { throw; }
            }
        }
        return null;
    }

    private async Task<string?> QueryAllProvidersOnceAsync(string ip, CancellationToken ct)
    {
        var esc = Uri.EscapeDataString(ip);

        // 1. geojs.io
        var code = await TryJsonCodeAsync($"https://get.geojs.io/v1/ip/geo/{esc}.json", "country_code", ct);
        if (!string.IsNullOrEmpty(code)) return code;

        // 2. ipwho.is
        code = await TryJsonCodeAsync($"https://ipwho.is/{esc}", "country_code", ct);
        if (!string.IsNullOrEmpty(code)) return code;

        // 3. ip-api.com
        code = await TryJsonCodeAsync($"http://ip-api.com/json/{esc}?fields=status,countryCode", "countryCode", ct);
        if (!string.IsNullOrEmpty(code)) return code;

        // 4. ipinfo.io plain country code
        try
        {
            using var resp = await _http.GetAsync($"https://ipinfo.io/{esc}/country", ct);
            if (resp.IsSuccessStatusCode)
            {
                var raw = (await resp.Content.ReadAsStringAsync(ct)).Trim().ToLowerInvariant();
                if (raw.Length == 2 && (CountryCodes.IsKnownCode(raw) || raw.All(char.IsLetter)))
                    return raw;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return null;
    }

    private async Task<string?> TryJsonCodeAsync(string url, string propName, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty(propName, out var ccEl))
            {
                var code = (ccEl.GetString() ?? "").Trim().ToLowerInvariant();
                if (code.Length == 2 && (CountryCodes.IsKnownCode(code) || code.All(char.IsLetter)))
                    return code;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return null;
    }

    public async Task<int> DetectCountriesForProfilesAsync(
        IReadOnlyList<VpnProfile> profiles,
        bool forceRefresh,
        Action<int, int, VpnProfile, string?>? onProgress,
        CancellationToken ct)
    {
        if (profiles.Count == 0) return 0;
        int updated = 0;
        int done = 0;
        using var sem = new SemaphoreSlim(4);
        int consecutiveNetFailures = 0;

        var tasks = profiles.Select(async p =>
        {
            await sem.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                string? ip = null;
                if (!string.IsNullOrWhiteSpace(p.PrimaryRemoteHost))
                {
                    ip = await ResolveIpAsync(p.PrimaryRemoteHost, ct);
                    if (!string.IsNullOrEmpty(ip)) p.ResolvedIp = ip;
                }

                string? code = null;
                if (!string.IsNullOrEmpty(ip) && Volatile.Read(ref consecutiveNetFailures) < 10)
                {
                    code = await LookupCountryCodeForIpAsync(ip, forceRefresh, ct);
                    if (string.IsNullOrEmpty(code))
                        Interlocked.Increment(ref consecutiveNetFailures);
                    else
                        Interlocked.Exchange(ref consecutiveNetFailures, 0);
                }

                string? countryName = null;
                if (!string.IsNullOrEmpty(code))
                {
                    p.DetectedCountryCode = code;
                    countryName = CountryCodes.NameForCode(code);
                }
                else if (!forceRefresh)
                {
                    countryName = CountryCodes.GuessOfflineCountryName(p.Name, p.PrimaryRemoteHost);
                }

                if (!string.IsNullOrEmpty(countryName))
                    Interlocked.Increment(ref updated);

                var currentDone = Interlocked.Increment(ref done);
                onProgress?.Invoke(currentDone, profiles.Count, p, countryName);
            }
            catch (OperationCanceledException)
            {
                // Propagate stop
                throw;
            }
            finally
            {
                sem.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
        return updated;
    }

    public static async Task<string?> ResolveIpAsync(string host, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        if (IPAddress.TryParse(host.Trim(), out var parsed))
            return parsed.ToString();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host.Trim(), ct);
            var v4 = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return (v4 ?? addrs.FirstOrDefault())?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string ShortenIsp(string raw)
    {
        var clean = raw.Replace(',', ' ').Trim();
        return clean.Length > 22 ? clean[..22].Trim() : clean;
    }
}
