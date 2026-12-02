using MinabOpenVPN.Core;

namespace MinabOpenVPN.Services;

public sealed class SmartDedupPlan
{
    public List<VpnProfile> Keepers { get; } = new();
    public List<VpnProfile> ToRemove { get; } = new();
    public Dictionary<string, List<string>> MergedGroupsByKeeper { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExtraFavoriteKeeperUuids { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class ProfileLogicService
{
    // --- Health & Best Server Ranking (matching MinabVpnControl.kt) ---

    public static bool IsHealthy(VpnProfile p)
    {
        if (p.LastRealMs > 0) return true;
        if (p.LastPingMs <= 0) return false;
        var realBlocked = p.LastRealMs == -1 && !string.IsNullOrEmpty(p.LastRealResult);
        return !realBlocked;
    }

    public static bool IsTested(VpnProfile p) =>
        p.LastRealTime > 0 || p.LastPingTime > 0 ||
        !string.IsNullOrEmpty(p.LastRealResult) || !string.IsNullOrEmpty(p.LastPingResult);

    public static bool IsFailed(VpnProfile p) => IsTested(p) && !IsHealthy(p);

    public static List<VpnProfile> BestServers(
        IEnumerable<VpnProfile> profiles,
        StaleState stale,
        ISet<string>? excludeUuids = null,
        bool healthyOnly = false)
    {
        var candidates = profiles
            .Where(p => excludeUuids == null || !excludeUuids.Contains(p.Uuid))
            .Where(p => !healthyOnly || IsHealthy(p))
            .ToList();
        return RankFreshFirst(candidates, stale.RealUuids, stale.PingUuids);
    }

    public static VpnProfile? BestProfile(IEnumerable<VpnProfile> profiles, StaleState stale)
    {
        var ranked = RankFreshFirst(profiles.ToList(), stale.RealUuids, stale.PingUuids);
        return ranked.FirstOrDefault(p => p.LastRealMs > 0 || p.LastPingMs > 0);
    }

    private static List<VpnProfile> RankFreshFirst(
        List<VpnProfile> candidates,
        ISet<string> staleReal,
        ISet<string> stalePing)
    {
        var freshReal = candidates.Where(p => p.LastRealMs > 0 && !staleReal.Contains(p.Uuid)).OrderBy(p => p.LastRealMs);
        var oldReal = candidates.Where(p => p.LastRealMs > 0 && staleReal.Contains(p.Uuid)).OrderBy(p => p.LastRealMs);
        var freshPing = candidates.Where(p => p.LastRealMs <= 0 && p.LastPingMs > 0 && !stalePing.Contains(p.Uuid)).OrderBy(p => p.LastPingMs);
        var oldPing = candidates.Where(p => p.LastRealMs <= 0 && p.LastPingMs > 0 && stalePing.Contains(p.Uuid)).OrderBy(p => p.LastPingMs);
        var rest = candidates.Where(p => p.LastRealMs <= 0 && p.LastPingMs <= 0).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
        return freshReal.Concat(oldReal).Concat(freshPing).Concat(oldPing).Concat(rest).ToList();
    }

    // --- Fresh-First List Sorting (matching MinabProfileBus.kt) ---

    public static List<VpnProfile> SortProfiles(
        IEnumerable<VpnProfile> profiles,
        int sortMode,
        ISet<string> favorites,
        bool favoritesFirst,
        ISet<string> stalePingUuids,
        ISet<string> staleRealUuids)
    {
        int RealTier(VpnProfile p)
        {
            if (p.LastRealMs > 0 && !staleRealUuids.Contains(p.Uuid)) return 0;
            if (p.LastRealMs > 0) return 1;
            if (p.LastPingMs > 0 && !stalePingUuids.Contains(p.Uuid)) return 2;
            if (p.LastPingMs > 0) return 3;
            return 4;
        }

        int PingTier(VpnProfile p)
        {
            if (p.LastPingMs > 0 && !stalePingUuids.Contains(p.Uuid)) return 0;
            if (p.LastPingMs > 0) return 1;
            return 2;
        }

        IEnumerable<VpnProfile> query = profiles;
        if (favoritesFirst)
        {
            // Keep Favorites -> primary ordering
            IOrderedEnumerable<VpnProfile> ordered = query.OrderByDescending(p => favorites.Contains(p.Uuid));
            return ApplyModeOrdering(ordered, sortMode, RealTier, PingTier).ToList();
        }
        return ApplyModeOrderingRoot(query, sortMode, RealTier, PingTier).ToList();
    }

    private static IOrderedEnumerable<VpnProfile> ApplyModeOrdering(
        IOrderedEnumerable<VpnProfile> ordered,
        int sortMode,
        Func<VpnProfile, int> realTier,
        Func<VpnProfile, int> pingTier)
    {
        return sortMode switch
        {
            AppConstants.SortPing => ordered
                .ThenBy(pingTier)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            AppConstants.SortLru => ordered
                .ThenByDescending(p => p.LastUsed)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            AppConstants.SortCountry => ordered
                .ThenBy(p => NormaliseCategory(p.Category), StringComparer.OrdinalIgnoreCase)
                .ThenBy(realTier)
                .ThenBy(p => p.LastRealMs > 0 ? p.LastRealMs : long.MaxValue)
                .ThenBy(pingTier)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            AppConstants.SortName => ordered
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => ordered // SortReal default
                .ThenBy(realTier)
                .ThenBy(p => p.LastRealMs > 0 ? p.LastRealMs : long.MaxValue)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static IEnumerable<VpnProfile> ApplyModeOrderingRoot(
        IEnumerable<VpnProfile> items,
        int sortMode,
        Func<VpnProfile, int> realTier,
        Func<VpnProfile, int> pingTier)
    {
        return sortMode switch
        {
            AppConstants.SortPing => items
                .OrderBy(pingTier)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            AppConstants.SortLru => items
                .OrderByDescending(p => p.LastUsed)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            AppConstants.SortCountry => items
                .OrderBy(p => NormaliseCategory(p.Category), StringComparer.OrdinalIgnoreCase)
                .ThenBy(realTier)
                .ThenBy(p => p.LastRealMs > 0 ? p.LastRealMs : long.MaxValue)
                .ThenBy(pingTier)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            AppConstants.SortName => items
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => items
                .OrderBy(realTier)
                .ThenBy(p => p.LastRealMs > 0 ? p.LastRealMs : long.MaxValue)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        };
    }

    // --- Categories & Multi-Group Membership ---

    public static string NormaliseCategory(string? name) =>
        string.IsNullOrWhiteSpace(name) ? AppConstants.DefaultCategory : name.Trim();

    public static void AddGroupToProfile(VpnProfile p, string group)
    {
        var g = NormaliseCategory(group);
        if (!p.Groups.Contains(g, StringComparer.OrdinalIgnoreCase))
            p.Groups.Add(g);
        if (p.Groups.Count > 1)
            p.Groups.RemoveAll(x => x.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase));
    }

    public static void SetProfileSingleGroup(VpnProfile p, string group)
    {
        p.Groups = new List<string> { NormaliseCategory(group) };
    }

    public static void RemoveGroupFromProfile(VpnProfile p, string group)
    {
        p.Groups.RemoveAll(x => x.Equals(group, StringComparison.OrdinalIgnoreCase));
        if (p.Groups.Count == 0)
            p.Groups.Add(AppConstants.DefaultCategory);
    }

    public static List<string> GetAllCategories(CategoryState state, IEnumerable<VpnProfile> profiles)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in state.Categories)
            if (!string.IsNullOrWhiteSpace(c)) set.Add(c.Trim());
        foreach (var m in state.ManualCategories)
            if (!string.IsNullOrWhiteSpace(m)) set.Add(m.Trim());
        foreach (var p in profiles)
        {
            foreach (var g in p.Groups)
                if (!string.IsNullOrWhiteSpace(g)) set.Add(g.Trim());
        }
        set.Remove(AppConstants.DefaultCategory);

        var ordered = new List<string>();
        foreach (var o in state.CustomOrder)
        {
            if (set.Remove(o)) ordered.Add(o);
        }
        ordered.AddRange(set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        if (profiles.Any(p => p.Groups.Any(g => g.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase))))
        {
            ordered.Add(AppConstants.DefaultCategory);
        }
        return ordered;
    }

    public static (List<string> EmptyAuto, List<string> EmptyManual) GetEmptyCategories(
        CategoryState state,
        IReadOnlyList<VpnProfile> profiles)
    {
        var nonEmpty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles)
            foreach (var g in p.Groups) nonEmpty.Add(g);

        var manualSet = new HashSet<string>(state.ManualCategories, StringComparer.OrdinalIgnoreCase);
        var all = GetAllCategories(state, profiles)
            .Where(c => !c.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase) && !nonEmpty.Contains(c));

        var autoEmpty = new List<string>();
        var manualEmpty = new List<string>();
        foreach (var c in all)
        {
            if (manualSet.Contains(c)) manualEmpty.Add(c);
            else autoEmpty.Add(c);
        }
        return (autoEmpty, manualEmpty);
    }

    // --- Smart Deduplication (matching MinabProfileBus.kt) ---

    public static SmartDedupPlan PlanSmartDeduplication(
        IReadOnlyList<VpnProfile> profiles,
        ISet<string> favorites,
        ISet<string> manualCategories,
        string? connectedUuid)
    {
        var plan = new SmartDedupPlan();
        var byEndpoint = new Dictionary<string, List<VpnProfile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles)
        {
            var key = OvpnParser.EndpointKey(p);
            if (string.IsNullOrEmpty(key)) continue;
            if (!byEndpoint.TryGetValue(key, out var list))
            {
                list = new List<VpnProfile>();
                byEndpoint[key] = list;
            }
            list.Add(p);
        }

        foreach (var group in byEndpoint.Values)
        {
            if (group.Count <= 1) continue;
            var sorted = group
                .OrderByDescending(p => p.Uuid == connectedUuid)
                .ThenByDescending(p => favorites.Contains(p.Uuid))
                .ThenByDescending(p => p.Groups.Any(g => manualCategories.Contains(g)))
                .ThenBy(p => p.LastRealMs > 0 ? p.LastRealMs : long.MaxValue)
                .ThenBy(p => p.LastPingMs > 0 ? p.LastPingMs : long.MaxValue)
                .ThenByDescending(p => p.LastUsed)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var keeper = sorted[0];
            plan.Keepers.Add(keeper);
            var combined = new List<string>();
            void AddUnique(IEnumerable<string> items)
            {
                foreach (var it in items)
                    if (!combined.Contains(it, StringComparer.OrdinalIgnoreCase))
                        combined.Add(it);
            }

            AddUnique(keeper.Groups);
            for (int i = 1; i < sorted.Count; i++)
            {
                var dup = sorted[i];
                plan.ToRemove.Add(dup);
                AddUnique(dup.Groups);
                if (favorites.Contains(dup.Uuid))
                    plan.ExtraFavoriteKeeperUuids.Add(keeper.Uuid);
            }
            if (combined.Count > 1)
                combined.RemoveAll(g => g.Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase));
            plan.MergedGroupsByKeeper[keeper.Uuid] = combined;
        }
        return plan;
    }

    public static int ExecuteSmartDeduplication(
        List<VpnProfile> allProfiles,
        ISet<string> favorites,
        CategoryState catState,
        StaleState stale,
        Dictionary<string, ServerStat> stats,
        string? connectedUuid)
    {
        var manualSet = new HashSet<string>(catState.ManualCategories, StringComparer.OrdinalIgnoreCase);
        var plan = PlanSmartDeduplication(allProfiles, favorites, manualSet, connectedUuid);
        if (plan.ToRemove.Count == 0) return 0;

        var byEndpoint = allProfiles
            .Where(p => !string.IsNullOrEmpty(OvpnParser.EndpointKey(p)))
            .GroupBy(OvpnParser.EndpointKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var keeper in plan.Keepers)
        {
            if (plan.MergedGroupsByKeeper.TryGetValue(keeper.Uuid, out var mergedGroups))
                keeper.Groups = mergedGroups;

            var key = OvpnParser.EndpointKey(keeper);
            if (byEndpoint.TryGetValue(key, out var family))
            {
                foreach (var dup in family)
                {
                    if (ReferenceEquals(dup, keeper)) continue;
                    if (string.IsNullOrEmpty(keeper.Username) && !string.IsNullOrEmpty(dup.Username))
                        keeper.Username = dup.Username;
                    if (string.IsNullOrEmpty(keeper.Password) && !string.IsNullOrEmpty(dup.Password))
                        keeper.Password = dup.Password;
                    if (keeper.LastRealMs <= 0 && dup.LastRealMs > 0)
                    {
                        keeper.LastRealMs = dup.LastRealMs;
                        keeper.LastRealTime = dup.LastRealTime;
                        keeper.LastRealResult = dup.LastRealResult;
                    }
                    if (keeper.LastPingMs <= 0 && dup.LastPingMs > 0)
                    {
                        keeper.LastPingMs = dup.LastPingMs;
                        keeper.LastPingTime = dup.LastPingTime;
                        keeper.LastPingResult = dup.LastPingResult;
                    }
                }
            }
        }

        foreach (var uuid in plan.ExtraFavoriteKeeperUuids)
            favorites.Add(uuid);

        var removedUuids = new HashSet<string>(plan.ToRemove.Select(r => r.Uuid), StringComparer.OrdinalIgnoreCase);
        allProfiles.RemoveAll(p => removedUuids.Contains(p.Uuid));
        foreach (var r in removedUuids)
        {
            favorites.Remove(r);
            stale.PingUuids.Remove(r);
            stale.RealUuids.Remove(r);
            stats.Remove(r);
        }
        return removedUuids.Count;
    }

    // --- Dead ("Never-Working") Servers (matching MinabServerStats.kt) ---

    public static List<(VpnProfile Profile, ServerStat Stat)> FindDeadServers(
        IReadOnlyList<VpnProfile> profiles,
        Dictionary<string, ServerStat> stats,
        string? connectedUuid,
        int minFails = 2,
        int minNetworks = 1)
    {
        var outList = new List<(VpnProfile, ServerStat)>();
        foreach (var p in profiles)
        {
            if (p.Uuid == connectedUuid) continue;
            if (IsHealthy(p)) continue;
            if (!stats.TryGetValue(p.Uuid, out var stat)) continue;
            if (stat.TotalPasses == 0 &&
                stat.TotalTests >= minFails &&
                (minNetworks <= 1 || stat.FailedNetworks.Count >= minNetworks))
            {
                outList.Add((p, stat));
            }
        }
        return outList
            .OrderByDescending(x => x.Item2.TotalTests)
            .ThenByDescending(x => x.Item2.FailedNetworks.Count)
            .ThenBy(x => x.Item1.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // --- Stale Results Snapshot & Restore (matching MinabStaleResults.kt v0.9.8.2) ---

    public static Dictionary<string, ResultSnapshot> CaptureSnapshots(IEnumerable<VpnProfile> profiles)
    {
        var map = new Dictionary<string, ResultSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles)
        {
            var pingRes = p.LastPingResult ?? string.Empty;
            var realRes = p.LastRealResult ?? string.Empty;
            bool hadPing = p.LastPingMs > 0 || (!string.IsNullOrEmpty(pingRes) && p.LastPingMs != 0);
            bool hadReal = p.LastRealMs > 0 || (!string.IsNullOrEmpty(realRes) && p.LastRealMs != 0);
            map[p.Uuid] = new ResultSnapshot
            {
                PingMs = p.LastPingMs,
                PingTime = p.LastPingTime,
                PingResult = pingRes,
                RealMs = p.LastRealMs,
                RealTime = p.LastRealTime,
                RealResult = realRes,
                HadPing = hadPing,
                HadReal = hadReal
            };
        }
        return map;
    }

    public static int RestoreUntestedPing(
        IEnumerable<VpnProfile> targetProfiles,
        ISet<string> testedUuids,
        IReadOnlyDictionary<string, ResultSnapshot> snapshots,
        StaleState stale)
    {
        int restored = 0;
        foreach (var p in targetProfiles)
        {
            if (testedUuids.Contains(p.Uuid)) continue;
            if (!snapshots.TryGetValue(p.Uuid, out var snap) || !snap.HadPing) continue;
            p.LastPingMs = snap.PingMs;
            p.LastPingTime = snap.PingTime;
            p.LastPingResult = snap.PingResult;
            stale.PingUuids.Add(p.Uuid);
            restored++;
        }
        return restored;
    }

    public static int RestoreUntestedReal(
        IEnumerable<VpnProfile> targetProfiles,
        ISet<string> testedRealUuids,
        ISet<string> testedPingUuids,
        bool clearedPingToo,
        IReadOnlyDictionary<string, ResultSnapshot> snapshots,
        StaleState stale)
    {
        int restored = 0;
        foreach (var p in targetProfiles)
        {
            if (!snapshots.TryGetValue(p.Uuid, out var snap)) continue;
            bool touched = false;
            if (!testedRealUuids.Contains(p.Uuid) && snap.HadReal)
            {
                p.LastRealMs = snap.RealMs;
                p.LastRealTime = snap.RealTime;
                p.LastRealResult = snap.RealResult;
                stale.RealUuids.Add(p.Uuid);
                touched = true;
            }
            if (clearedPingToo && !testedPingUuids.Contains(p.Uuid) && snap.HadPing)
            {
                p.LastPingMs = snap.PingMs;
                p.LastPingTime = snap.PingTime;
                p.LastPingResult = snap.PingResult;
                stale.PingUuids.Add(p.Uuid);
                touched = true;
            }
            if (touched) restored++;
        }
        return restored;
    }

    public static bool HasSmartMaintenanceHint(
        IReadOnlyList<VpnProfile> profiles,
        CategoryState catState,
        ISet<string> favorites,
        Dictionary<string, ServerStat> stats,
        string? connectedUuid)
    {
        int uncat = profiles.Count(p =>
            p.Groups.Count == 1 && p.Groups[0].Equals(AppConstants.DefaultCategory, StringComparison.OrdinalIgnoreCase));
        if (uncat >= 3) return true;
        var (emptyAuto, _) = GetEmptyCategories(catState, profiles);
        if (emptyAuto.Count > 0) return true;
        var manualSet = new HashSet<string>(catState.ManualCategories, StringComparer.OrdinalIgnoreCase);
        if (PlanSmartDeduplication(profiles, favorites, manualSet, connectedUuid).ToRemove.Count > 0) return true;
        if (FindDeadServers(profiles, stats, connectedUuid, 2, 1).Count > 0) return true;
        return false;
    }
}
