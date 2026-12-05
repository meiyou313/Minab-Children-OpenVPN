using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public static class BackupService
{
    public const string MetaEntry = "minab-backup.json";
    public const string InfoEntry = "Minab-Info.txt";
    public const string ScopeAll = "all";
    public const string ScopeGroup = "group";
    public const string ScopeSelected = "selected";

    private const int MaxFiles = 500;
    private const int MaxEntryBytes = 2 * 1024 * 1024;
    private const int MaxTotalBytes = 64 * 1024 * 1024;

    public static string FormatTimestampForFile(DateTime dt) =>
        dt.ToString("yyyy.MM.dd_HH.mm", CultureInfo.InvariantCulture);

    public static string FormatTimestampReadable(DateTime dt) =>
        dt.ToString("yyyy.MM.dd HH:mm", CultureInfo.InvariantCulture);

    public static string SanitizeScopePart(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var clean = Regex.Replace(raw.Trim(), @"\s+", "");
        clean = Regex.Replace(clean, @"[^A-Za-z0-9._-]", "");
        if (string.IsNullOrEmpty(clean)) return fallback;
        return clean.Length > 28 ? clean[..28] : clean;
    }

    public static string SanitizeBackupScopePart(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var clean = Regex.Replace(raw.Trim(), @"[\\/:*?""<>|\s]+", "");
        if (string.IsNullOrEmpty(clean)) return fallback;
        return clean.Length > 28 ? clean[..28] : clean;
    }

    public static string BuildBackupFileName(string scopeType, string? groupName, int count)
    {
        var scopePart = scopeType switch
        {
            ScopeGroup => SanitizeBackupScopePart(groupName, "Group"),
            ScopeSelected => "Selected",
            _ => "All"
        };
        return $"Minab-Backup_{scopePart}_{count}cfg_{FormatTimestampForFile(DateTime.Now)}.zip";
    }

    public static string BuildShareZipFileName(string scopeType, string? groupName, int count)
    {
        var scopePart = scopeType switch
        {
            ScopeGroup => SanitizeScopePart(groupName, "Group"),
            ScopeSelected => "Selected",
            _ => "All"
        };
        return $"Minab-Share_{scopePart}_{count}cfg_{FormatTimestampForFile(DateTime.Now)}.zip";
    }

    public static string BuildSingleOvpnFileName(VpnProfile? profile)
    {
        var baseName = SanitizeScopePart(profile?.Name, "config");
        return $"{baseName}_{FormatTimestampForFile(DateTime.Now)}.ovpn";
    }

    public static int WriteShareZip(
        Stream outStream,
        IReadOnlyList<VpnProfile> profiles,
        string scopeType,
        string? scopeLabel)
    {
        return WriteZipInternal(outStream, profiles, scopeType, scopeLabel, includeMeta: false, null, null, null);
    }

    public static int WriteFullBackupZip(
        Stream outStream,
        IReadOnlyList<VpnProfile> profiles,
        string scopeType,
        string? scopeLabel,
        CategoryState? categoryState,
        ISet<string>? favorites,
        AppSettings? settings)
    {
        return WriteZipInternal(outStream, profiles, scopeType, scopeLabel, includeMeta: true, categoryState, favorites, settings);
    }

    private static int WriteZipInternal(
        Stream outStream,
        IReadOnlyList<VpnProfile> profiles,
        string scopeType,
        string? scopeLabel,
        bool includeMeta,
        CategoryState? categoryState,
        ISet<string>? favorites,
        AppSettings? settings)
    {
        var now = DateTime.Now;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var written = new List<VpnProfile>();

        using var archive = new ZipArchive(outStream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var p in profiles)
        {
            var entryName = UniqueOvpnEntryName(p.Name, usedNames);
            var ovpnText = OvpnParser.BuildCleanExportOvpn(p);
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var es = entry.Open();
            var bytes = Encoding.UTF8.GetBytes(ovpnText);
            es.Write(bytes, 0, bytes.Length);
            written.Add(p);
        }

        var infoEntry = archive.CreateEntry(InfoEntry, CompressionLevel.Optimal);
        using (var isStream = infoEntry.Open())
        {
            var infoBytes = Encoding.UTF8.GetBytes(BuildInfoText(includeMeta, scopeType, scopeLabel, written, now));
            isStream.Write(infoBytes, 0, infoBytes.Length);
        }

        if (includeMeta)
        {
            var metaEntry = archive.CreateEntry(MetaEntry, CompressionLevel.Optimal);
            using var ms = metaEntry.Open();
            var metaJson = BuildMetadataJson(written, scopeType, scopeLabel, now, categoryState, favorites, settings);
            var metaBytes = Encoding.UTF8.GetBytes(metaJson);
            ms.Write(metaBytes, 0, metaBytes.Length);
        }

        return written.Count;
    }

    private static string UniqueOvpnEntryName(string? rawName, HashSet<string> used)
    {
        var baseName = Regex.Replace(rawName ?? "", @"[^A-Za-z0-9._-]", "_");
        baseName = Regex.Replace(baseName, @"_+", "_");
        if (string.IsNullOrEmpty(baseName) || baseName == "_") baseName = "config";
        var candidate = baseName + ".ovpn";
        int idx = 2;
        while (used.Contains(candidate))
            candidate = $"{baseName}_{idx++}.ovpn";
        used.Add(candidate);
        return candidate;
    }

    private static string BuildInfoText(
        bool isBackup,
        string scopeType,
        string? scopeLabel,
        IReadOnlyList<VpnProfile> profiles,
        DateTime now)
    {
        var resolvedScope = !string.IsNullOrWhiteSpace(scopeLabel)
            ? scopeLabel
            : (scopeType == ScopeSelected ? "Selected" : "All");
        var sb = new StringBuilder();
        sb.AppendLine(isBackup ? "Minab OpenVPN — Backup Archive" : "Minab OpenVPN — Shared Configs");
        sb.AppendLine("========================================");
        sb.AppendLine($"Date & Time : {FormatTimestampReadable(now)}");
        sb.AppendLine($"App Version : {AppConstants.VersionName}");
        sb.AppendLine($"Scope       : {resolvedScope} ({scopeType})");
        sb.AppendLine($"Configs     : {profiles.Count}");
        sb.AppendLine("Security    : Usernames and passwords are NEVER included in this file.");
        sb.AppendLine();
        sb.AppendLine("Included servers:");
        for (int i = 0; i < profiles.Count; i++)
        {
            var p = profiles[i];
            sb.AppendLine($"{i + 1}. {p.Name} [{p.GetGroupsDisplayText()}]");
        }
        return sb.ToString();
    }

    private static string BuildMetadataJson(
        IReadOnlyList<VpnProfile> profiles,
        string scopeType,
        string? scopeLabel,
        DateTime now,
        CategoryState? catState,
        ISet<string>? favorites,
        AppSettings? settings)
    {
        var resolvedScopeType = string.IsNullOrWhiteSpace(scopeType) ? ScopeAll : scopeType;
        var resolvedScopeLabel = !string.IsNullOrWhiteSpace(scopeLabel)
            ? scopeLabel
            : (resolvedScopeType == ScopeSelected ? "Selected" : "All");

        var exportedUuids = new HashSet<string>(profiles.Select(p => p.Uuid), StringComparer.OrdinalIgnoreCase);
        var manualSet = new HashSet<string>(catState?.ManualCategories ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var categories = new List<string>();
        var manualCategories = new List<string>();

        if (resolvedScopeType == ScopeAll && catState != null)
        {
            categories.AddRange(catState.Categories);
            manualCategories.AddRange(catState.ManualCategories);
        }
        else
        {
            var usedGroups = profiles.SelectMany(p => p.Groups).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var g in usedGroups)
            {
                categories.Add(g);
                if (manualSet.Contains(g)) manualCategories.Add(g);
            }
        }

        var favList = (favorites ?? Enumerable.Empty<string>())
            .Where(u => resolvedScopeType == ScopeAll || exportedUuids.Contains(u))
            .ToList();

        var meta = new Dictionary<string, object?>
        {
            ["version"] = 2,
            ["appVersion"] = AppConstants.VersionName,
            ["exportedAt"] = new DateTimeOffset(now).ToUnixTimeMilliseconds(),
            ["exportedAtFormatted"] = FormatTimestampReadable(now),
            ["scope"] = resolvedScopeType,
            ["scopeLabel"] = resolvedScopeLabel,
            ["profileCount"] = profiles.Count,
            ["categories"] = categories,
            ["manualCategories"] = manualCategories,
            ["categoryOrder"] = resolvedScopeType == ScopeAll ? (catState?.CustomOrder ?? new List<string>()) : null,
            ["favorites"] = favList,
            ["settings"] = resolvedScopeType == ScopeAll && settings != null
                ? new Dictionary<string, object?>
                {
                    ["sortMode"] = settings.SortMode,
                    ["showSpeed"] = settings.ShowSpeedNotification,
                    ["failover"] = settings.AutoFailover,
                    ["bypassRoutes"] = settings.BypassRoutes
                }
                : null,
            ["profiles"] = profiles.Select(p => new Dictionary<string, object?>
            {
                ["uuid"] = p.Uuid,
                ["name"] = p.Name,
                ["remoteHost"] = p.PrimaryRemoteHost,
                ["remotePort"] = p.PrimaryRemotePort,
                ["category"] = p.Category,
                ["groups"] = p.Groups
                // SECURITY: NEVER write Username or Password
            }).ToList()
        };
        return JsonSerializer.Serialize(meta);
    }

    public static BackupPreview InspectBackup(byte[] zipBytes)
    {
        var preview = new BackupPreview();
        try
        {
            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = archive.GetEntry(MetaEntry);
            if (entry == null || entry.Length > MaxEntryBytes) return preview;

            using var es = entry.Open();
            using var reader = new StreamReader(es, Encoding.UTF8);
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            var root = doc.RootElement;

            preview.WasBackup = true;
            preview.Version = root.TryGetProperty("version", out var v) ? v.GetInt32() : 1;
            preview.Scope = root.TryGetProperty("scope", out var sc) ? sc.GetString() ?? ScopeAll : ScopeAll;
            preview.ScopeLabel = root.TryGetProperty("scopeLabel", out var sl) ? sl.GetString() ?? "All" : "All";
            int fallbackCount = root.TryGetProperty("profiles", out var arr) && arr.ValueKind == JsonValueKind.Array ? arr.GetArrayLength() : 0;
            preview.ProfileCount = root.TryGetProperty("profileCount", out var pc) ? pc.GetInt32() : fallbackCount;
            preview.ExportedAtFormatted = root.TryGetProperty("exportedAtFormatted", out var ex) ? ex.GetString() ?? "" : "";
            preview.AppVersion = root.TryGetProperty("appVersion", out var av) ? av.GetString() ?? "" : "";
        }
        catch
        {
        }
        return preview;
    }

    public static RestoreResult RestoreBackup(
        byte[] zipBytes,
        List<VpnProfile> existingProfiles,
        CategoryState catState,
        HashSet<string> favorites,
        AppSettings settings)
    {
        var result = new RestoreResult();
        var ovpnEntries = new List<(string Name, string Content)>();
        string? metaJson = null;

        try
        {
            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            long totalBytes = 0;

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                if (entry.Length > MaxEntryBytes) { result.Failed++; continue; }
                totalBytes += entry.Length;
                if (totalBytes > MaxTotalBytes)
                {
                    result.Error = "Backup exceeds maximum safe size (64 MB)";
                    return result;
                }

                if (entry.FullName.Equals(MetaEntry, StringComparison.OrdinalIgnoreCase))
                {
                    using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
                    metaJson = sr.ReadToEnd();
                    continue;
                }

                if (ovpnEntries.Count >= MaxFiles) continue;
                var ext = Path.GetExtension(entry.Name);
                if (!ext.Equals(".ovpn", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".conf", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var osr = new StreamReader(entry.Open(), Encoding.UTF8);
                ovpnEntries.Add((entry.Name, osr.ReadToEnd()));
            }
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }

        if (metaJson == null)
        {
            result.WasBackup = false;
            return result;
        }

        result.WasBackup = true;
        var existingEndpoints = new HashSet<string>(
            existingProfiles.Select(OvpnParser.EndpointKey).Where(k => !string.IsNullOrEmpty(k)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var (name, content) in ovpnEntries)
        {
            if (!OvpnParser.IsValidOvpn(content)) { result.Failed++; continue; }
            var prof = OvpnParser.ParseOvpn(content, name);
            var ep = OvpnParser.EndpointKey(prof);
            if (!string.IsNullOrEmpty(ep) && existingEndpoints.Contains(ep))
            {
                result.SkippedDuplicates++;
                continue;
            }
            if (!string.IsNullOrEmpty(ep)) existingEndpoints.Add(ep);
            existingProfiles.Add(prof);
            result.Imported++;
        }

        try
        {
            using var doc = JsonDocument.Parse(metaJson);
            var root = doc.RootElement;
            result.Scope = root.TryGetProperty("scope", out var sc) ? sc.GetString() ?? ScopeAll : ScopeAll;
            result.ScopeLabel = root.TryGetProperty("scopeLabel", out var sl) ? sl.GetString() ?? "All" : "All";
            result.ExportedAtFormatted = root.TryGetProperty("exportedAtFormatted", out var ex) ? ex.GetString() ?? "" : "";

            bool isFullBackup = result.Scope.Equals(ScopeAll, StringComparison.OrdinalIgnoreCase);

            var backupManual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("manualCategories", out var mcArr) && mcArr.ValueKind == JsonValueKind.Array)
                foreach (var el in mcArr.EnumerateArray())
                    if (el.GetString() is string m && !string.IsNullOrWhiteSpace(m)) backupManual.Add(m);

            if (root.TryGetProperty("categories", out var catArr) && catArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in catArr.EnumerateArray())
                {
                    var c = el.GetString()?.Trim();
                    if (string.IsNullOrEmpty(c) || c.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!catState.Categories.Contains(c, StringComparer.OrdinalIgnoreCase))
                        catState.Categories.Add(c);
                    if (backupManual.Contains(c) && !catState.ManualCategories.Contains(c, StringComparer.OrdinalIgnoreCase))
                        catState.ManualCategories.Add(c);
                }
            }

            if (isFullBackup && root.TryGetProperty("categoryOrder", out var ordArr) && ordArr.ValueKind == JsonValueKind.Array)
            {
                catState.CustomOrder = ordArr.EnumerateArray()
                    .Select(e => e.GetString() ?? "")
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();
            }

            var backupFavUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("favorites", out var favArr) && favArr.ValueKind == JsonValueKind.Array)
                foreach (var el in favArr.EnumerateArray())
                    if (el.GetString() is string fu && !string.IsNullOrEmpty(fu)) backupFavUuids.Add(fu);

            if (isFullBackup)
                favorites.Clear();

            var metaByName = new Dictionary<string, (string OldUuid, List<string> Groups)>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("profiles", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pArr.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var oldUuid = item.TryGetProperty("uuid", out var uEl) ? uEl.GetString() ?? "" : "";
                    var groups = new List<string>();
                    if (item.TryGetProperty("groups", out var gArr) && gArr.ValueKind == JsonValueKind.Array)
                        foreach (var gEl in gArr.EnumerateArray())
                            if (gEl.GetString() is string gs && !string.IsNullOrWhiteSpace(gs)) groups.Add(gs.Trim());
                    if (groups.Count == 0 && item.TryGetProperty("category", out var cEl) &&
                        cEl.GetString() is string cs && !string.IsNullOrWhiteSpace(cs))
                    {
                        groups.Add(cs.Trim());
                    }
                    if (!string.IsNullOrEmpty(name))
                        metaByName[name] = (oldUuid, groups);
                }
            }

            foreach (var prof in existingProfiles)
            {
                if (!metaByName.TryGetValue(prof.Name, out var meta)) continue;
                if (meta.Groups.Count > 0)
                {
                    foreach (var g in meta.Groups)
                        ProfileLogicService.AddGroupToProfile(prof, g);
                    result.ProfilesRestored++;
                }
                if (backupFavUuids.Contains(meta.OldUuid))
                    favorites.Add(prof.Uuid);
            }

            if (isFullBackup && root.TryGetProperty("settings", out var sObj) && sObj.ValueKind == JsonValueKind.Object)
            {
                if (sObj.TryGetProperty("sortMode", out var sm)) settings.SortMode = sm.GetInt32();
                if (sObj.TryGetProperty("showSpeed", out var ss)) settings.ShowSpeedNotification = ss.GetBoolean();
                if (sObj.TryGetProperty("failover", out var fo)) settings.AutoFailover = fo.GetBoolean();
                if (sObj.TryGetProperty("bypassRoutes", out var br) && br.ValueKind == JsonValueKind.Array)
                {
                    settings.BypassRoutes = br.EnumerateArray()
                        .Select(e => e.GetString() ?? "")
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                }
            }
        }
        catch
        {
        }

        return result;
    }

    public static (List<VpnProfile> Parsed, int SkippedDuplicates, int Failed) ExtractImportEntries(
        IEnumerable<(string FileName, byte[] Bytes)> inputs,
        IEnumerable<VpnProfile> existingProfiles,
        bool skipDuplicates = true)
    {
        var existingList = existingProfiles.ToList();
        var existingEndpoints = new HashSet<string>(
            existingList.SelectMany(OvpnParser.AllEndpointKeys),
            StringComparer.OrdinalIgnoreCase);
        var existingByBaseProto = existingList
            .GroupBy(p => $"{ProfileLogicService.ExtractCopyNameInfo(p.Name).BaseLower}|{(p.UseUdp ? "u" : "t")}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => ProfileLogicService.ExtractCopyNameInfo(x.Name)).ToList(), StringComparer.OrdinalIgnoreCase);

        var parsed = new List<VpnProfile>();
        int skipped = 0;
        int failed = 0;

        void TryAddOvpn(string name, string content)
        {
            if (!OvpnParser.IsValidOvpn(content)) { failed++; return; }
            var prof = OvpnParser.ParseOvpn(content, name);
            var eps = OvpnParser.AllEndpointKeys(prof);
            var cInfo = ProfileLogicService.ExtractCopyNameInfo(prof.Name);
            var nKey = $"{cInfo.BaseLower}|{(prof.UseUdp ? "u" : "t")}";

            if (skipDuplicates)
            {
                if (eps.Any(ep => existingEndpoints.Contains(ep)))
                {
                    skipped++;
                    return;
                }
                if (!string.IsNullOrEmpty(cInfo.BaseLower) &&
                    existingByBaseProto.TryGetValue(nKey, out var siblings) &&
                    siblings.Any(ex => cInfo.HasExplicitCopySuffix || ex.HasExplicitCopySuffix || !cInfo.HasNumericTailSuffix || !ex.HasNumericTailSuffix))
                {
                    skipped++;
                    return;
                }
            }
            foreach (var ep in eps) existingEndpoints.Add(ep);
            if (!string.IsNullOrEmpty(cInfo.BaseLower))
            {
                if (!existingByBaseProto.TryGetValue(nKey, out var sib))
                {
                    sib = new List<CopyNameInfo>();
                    existingByBaseProto[nKey] = sib;
                }
                sib.Add(cInfo);
            }
            parsed.Add(prof);
        }

        foreach (var (fileName, bytes) in inputs)
        {
            var ext = Path.GetExtension(fileName);
            if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var ms = new MemoryStream(bytes);
                    using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
                    int count = 0;
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name) || count >= MaxFiles) continue;
                        var eExt = Path.GetExtension(entry.Name);
                        if (!eExt.Equals(".ovpn", StringComparison.OrdinalIgnoreCase) &&
                            !eExt.Equals(".conf", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (entry.Length > MaxEntryBytes) { failed++; continue; }
                        using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
                        TryAddOvpn(entry.Name, sr.ReadToEnd());
                        count++;
                    }
                }
                catch
                {
                    failed++;
                }
            }
            else
            {
                var content = Encoding.UTF8.GetString(bytes);
                TryAddOvpn(fileName, content);
            }
        }

        return (parsed, skipped, failed);
    }
}
