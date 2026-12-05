/*
 * Minab — addition on top of ics-openvpn (GPLv2).
 * Copyright (c) 2026 Minab contributors.
 * Distributed under the GNU GPL v2, same as the base project.
 *
 * MinabProfileBus: keeps Home and Configs synchronized in real time whenever
 * profiles, categories, test results, favorites, or sort modes change, and
 * provides shared sort, smart group-preserving deduplication, and failed-server helpers.
 */

package de.blinkt.openvpn.minab

import android.content.Context
import android.os.Handler
import android.os.Looper
import de.blinkt.openvpn.VpnProfile
import de.blinkt.openvpn.core.ProfileManager
import de.blinkt.openvpn.core.VpnStatus
import java.util.Locale
import java.util.concurrent.CopyOnWriteArraySet

object MinabProfileBus {
    const val SORT_NAME = 0
    const val SORT_PING = 1
    const val SORT_REAL = 2
    const val SORT_LRU = 3
    const val SORT_COUNTRY = 4

    private const val PREFS_NAME = "MinabPrefs"
    private const val KEY_SORT_MODE = "minab_sort_mode_v2"
    private const val KEY_LAST_IMPORTED = "minab_last_imported_uuids"

    fun interface Listener {
        fun onProfilesUpdated()
    }

    data class SmartDedupPlan(
        val keepers: List<VpnProfile>,
        val toRemove: List<VpnProfile>,
        val mergedGroupsByKeeperUuid: Map<String, Set<String>>,
        val extraFavoriteKeeperUuids: Set<String>,
        val mergedMembersByKeeperUuid: Map<String, List<VpnProfile>> = emptyMap()
    )

    private val mainHandler = Handler(Looper.getMainLooper())
    private val listeners = CopyOnWriteArraySet<Listener>()

    fun addListener(listener: Listener) {
        listeners.add(listener)
    }

    fun removeListener(listener: Listener) {
        listeners.remove(listener)
    }

    fun notifyChanged() {
        val dispatch = Runnable {
            for (listener in listeners) {
                try {
                    listener.onProfilesUpdated()
                } catch (_: Exception) {
                }
            }
        }
        if (Looper.myLooper() == Looper.getMainLooper()) {
            dispatch.run()
        } else {
            mainHandler.post(dispatch)
        }
    }

    /** Shared sort mode across Home and Configs; defaults to Real Test (Best / Recommended). */
    fun getSortMode(context: Context): Int {
        return try {
            context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                .getInt(KEY_SORT_MODE, SORT_REAL)
        } catch (_: Exception) {
            SORT_REAL
        }
    }

    fun setSortMode(context: Context, mode: Int) {
        try {
            context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                .edit().putInt(KEY_SORT_MODE, mode).apply()
        } catch (_: Exception) {
        }
        notifyChanged()
    }

    /** Remember UUIDs from the latest import batch so Bulk Import can scope credentials safely. */
    fun setLastImportedUuids(context: Context, uuids: Collection<String>) {
        try {
            context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                .edit().putStringSet(KEY_LAST_IMPORTED, uuids.toSet()).apply()
        } catch (_: Exception) {
        }
    }

    fun getLastImportedUuids(context: Context): Set<String> {
        return try {
            context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                .getStringSet(KEY_LAST_IMPORTED, emptySet())?.toSet() ?: emptySet()
        } catch (_: Exception) {
            emptySet()
        }
    }

    /** Natural chunk comparator so "server-2" sorts before "server-11" and "us-free-4" before "us-free-135". */
    fun naturalCompare(a: String?, b: String?): Int {
        val s1 = a ?: ""
        val s2 = b ?: ""
        var i1 = 0
        var i2 = 0
        val len1 = s1.length
        val len2 = s2.length

        while (i1 < len1 && i2 < len2) {
            val c1 = s1[i1]
            val c2 = s2[i2]
            val d1 = c1 in '0'..'9'
            val d2 = c2 in '0'..'9'
            if (d1 && d2) {
                var e1 = i1
                while (e1 < len1 && s1[e1] in '0'..'9') e1++
                var e2 = i2
                while (e2 < len2 && s2[e2] in '0'..'9') e2++

                var nz1 = i1
                while (nz1 < e1 && s1[nz1] == '0') nz1++
                var nz2 = i2
                while (nz2 < e2 && s2[nz2] == '0') nz2++

                val sigLen1 = e1 - nz1
                val sigLen2 = e2 - nz2
                if (sigLen1 != sigLen2) return sigLen1.compareTo(sigLen2)

                for (k in 0 until sigLen1) {
                    val cmp = s1[nz1 + k].compareTo(s2[nz2 + k])
                    if (cmp != 0) return cmp
                }

                // Longer zero-padded run sorts consistently after shorter run
                val rawLen1 = e1 - i1
                val rawLen2 = e2 - i2
                if (rawLen1 != rawLen2) return rawLen1.compareTo(rawLen2)

                i1 = e1
                i2 = e2
            } else {
                val u1 = c1.lowercaseChar()
                val u2 = c2.lowercaseChar()
                if (u1 != u2) return u1.compareTo(u2)
                i1++
                i2++
            }
        }
        if (i1 < len1) return 1
        if (i2 < len2) return -1
        return s1.compareTo(s2, ignoreCase = false)
    }

    /**
     * Plan smart deduplication: clusters profiles sharing ANY remote endpoint OR
     * sharing an auto-copy suffixed name (e.g. "La losangelos" + "La losangelos-1"
     * or "us-free-4.protonvpn.tcp-1"), picks the healthiest keeper, and plans merging
     * ALL non-Uncategorized groups & favorites onto the keeper so nothing is lost.
     */
    fun planSmartDeduplication(
        context: Context,
        profiles: Collection<VpnProfile>,
        favorites: Set<String>
    ): SmartDedupPlan = buildDedupPlan(context, profiles, favorites)

    private fun buildDedupPlan(
        context: Context?,
        profiles: Collection<VpnProfile>,
        favorites: Set<String>
    ): SmartDedupPlan {
        val list = profiles.toList()
        if (list.size <= 1) {
            return SmartDedupPlan(emptyList(), emptyList(), emptyMap(), emptySet(), emptyMap())
        }

        val connectedUuid = try {
            if (VpnStatus.isVPNActive()) VpnStatus.getLastConnectedVPNProfile() else null
        } catch (_: Exception) {
            null
        }

        val parent = IntArray(list.size) { it }
        fun find(x: Int): Int {
            var cur = x
            while (parent[cur] != cur) {
                parent[cur] = parent[parent[cur]]
                cur = parent[cur]
            }
            return cur
        }
        fun union(a: Int, b: Int) {
            val ra = find(a)
            val rb = find(b)
            if (ra != rb) parent[rb] = ra
        }

        val endpointFirstOwner = HashMap<String, Int>()
        val nameInfos = Array(list.size) { idx ->
            BulkImportHelper.extractCopyNameInfo(list[idx].mName)
        }
        val byBaseAndProto = HashMap<String, MutableList<Int>>()

        for (i in list.indices) {
            val p = list[i]
            for (ep in BulkImportHelper.allEndpointKeys(p)) {
                val prev = endpointFirstOwner[ep]
                if (prev == null) endpointFirstOwner[ep] = i else union(prev, i)
            }
            val info = nameInfos[i]
            if (info.baseLower.isNotEmpty()) {
                val nKey = "${info.baseLower}|${if (p.mUseUdp) "u" else "t"}"
                byBaseAndProto.getOrPut(nKey) { mutableListOf() }.add(i)
            }
        }

        for (indices in byBaseAndProto.values) {
            if (indices.size <= 1) continue
            val hasUnsuffixed = indices.any { nameInfos[it].isUnsuffixed() }
            val explicitIdx = indices.filter { nameInfos[it].hasExplicitCopySuffix }
            val baseAnchor = if (hasUnsuffixed) {
                indices.first { nameInfos[it].isUnsuffixed() }
            } else {
                explicitIdx.firstOrNull()
            }
            if (baseAnchor != null) {
                for (idx in indices) {
                    val info = nameInfos[idx]
                    if (hasUnsuffixed || info.hasExplicitCopySuffix) {
                        union(baseAnchor, idx)
                    }
                }
            }
        }

        val clusters = LinkedHashMap<Int, MutableList<Pair<Int, VpnProfile>>>()
        for (i in list.indices) {
            clusters.getOrPut(find(i)) { mutableListOf() }.add(i to list[i])
        }

        val keepers = mutableListOf<VpnProfile>()
        val toRemove = mutableListOf<VpnProfile>()
        val mergedGroups = HashMap<String, MutableSet<String>>()
        val extraFavs = HashSet<String>()
        val mergedMembers = HashMap<String, List<VpnProfile>>()

        for (cluster in clusters.values) {
            if (cluster.size <= 1) continue
            val sorted = cluster.sortedWith(
                compareByDescending<Pair<Int, VpnProfile>> { it.second.getUUIDString() == connectedUuid }
                    .thenByDescending { favorites.contains(it.second.getUUIDString()) }
                    .thenByDescending { pair ->
                        context != null && pair.second.getAllGroups().any { CategoryStore.isManualCategory(context, it) }
                    }
                    .thenBy { if (it.second.mLastRealMs > 0) it.second.mLastRealMs else Long.MAX_VALUE }
                    .thenBy { if (it.second.mLastPingMs > 0) it.second.mLastPingMs else Long.MAX_VALUE }
                    .thenByDescending { it.second.mLastUsed }
                    .thenBy { if (nameInfos[it.first].isUnsuffixed()) 0 else 1 }
                    .thenComparator { a, b -> naturalCompare(a.second.mName, b.second.mName) }
            )

            val keeper = sorted[0].second
            keepers.add(keeper)
            mergedMembers[keeper.getUUIDString()] = sorted.map { it.second }

            val combinedGroups = linkedSetOf<String>()
            combinedGroups.addAll(keeper.getAllGroups())
            for (i in 1 until sorted.size) {
                val dup = sorted[i].second
                toRemove.add(dup)
                combinedGroups.addAll(dup.getAllGroups())
                if (favorites.contains(dup.getUUIDString())) {
                    extraFavs.add(keeper.getUUIDString())
                }
            }
            if (combinedGroups.size > 1) {
                combinedGroups.remove(CategoryStore.DEFAULT_CATEGORY)
            }
            mergedGroups[keeper.getUUIDString()] = combinedGroups
        }
        return SmartDedupPlan(keepers, toRemove, mergedGroups, extraFavs, mergedMembers)
    }

    /** Find duplicate configs sharing endpoint or auto-copy name suffixes. */
    fun findDuplicates(profiles: Collection<VpnProfile>, favorites: Set<String>): List<VpnProfile> =
        buildDedupPlan(null, profiles, favorites).toRemove

    /** Execute smart deduplication: merges groups, stars, credentials & best test data onto keepers. */
    fun executeSmartDeduplication(context: Context, targets: Collection<VpnProfile>): Int {
        val favorites = MinabFavorites.getAll(context)
        val plan = planSmartDeduplication(context, targets, favorites)
        if (plan.toRemove.isEmpty()) return 0

        val pm = ProfileManager.getInstance(context)
        for (keeper in plan.keepers) {
            val merged = plan.mergedGroupsByKeeperUuid[keeper.getUUIDString()]
            if (merged != null) {
                keeper.setAllGroups(merged)
            }
            val keeperInfo = BulkImportHelper.extractCopyNameInfo(keeper.mName)
            var cleanerName: String? = null
            if (!keeperInfo.isUnsuffixed() && keeperInfo.cleanBase.isNotEmpty()) {
                cleanerName = keeperInfo.cleanBase
            }
            val family = plan.mergedMembersByKeeperUuid[keeper.getUUIDString()].orEmpty()
            for (dup in family) {
                if (dup === keeper) continue
                val dupInfo = BulkImportHelper.extractCopyNameInfo(dup.mName)
                if (!keeperInfo.isUnsuffixed() && dupInfo.isUnsuffixed() &&
                    dupInfo.baseLower == keeperInfo.baseLower && !dup.mName.isNullOrBlank()
                ) {
                    cleanerName = dup.mName
                }
                if (keeper.mUsername.isNullOrEmpty() && !dup.mUsername.isNullOrEmpty()) {
                    keeper.mUsername = dup.mUsername
                }
                if (keeper.mPassword.isNullOrEmpty() && !dup.mPassword.isNullOrEmpty()) {
                    keeper.mPassword = dup.mPassword
                }
                if (keeper.mLastRealMs <= 0 && dup.mLastRealMs > 0) {
                    keeper.mLastRealMs = dup.mLastRealMs
                    keeper.mLastRealTime = dup.mLastRealTime
                    keeper.mLastRealResult = dup.mLastRealResult
                }
                if (keeper.mLastPingMs <= 0 && dup.mLastPingMs > 0) {
                    keeper.mLastPingMs = dup.mLastPingMs
                    keeper.mLastPingTime = dup.mLastPingTime
                    keeper.mLastPingResult = dup.mLastPingResult
                }
            }
            if (!cleanerName.isNullOrBlank() && cleanerName != keeper.mName) {
                keeper.mName = cleanerName
            }
            ProfileManager.saveProfile(context, keeper)
        }

        if (plan.extraFavoriteKeeperUuids.isNotEmpty()) {
            val updatedFavs = favorites.toMutableSet()
            updatedFavs.addAll(plan.extraFavoriteKeeperUuids)
            for (r in plan.toRemove) updatedFavs.remove(r.getUUIDString())
            MinabFavorites.setAll(context, updatedFavs)
        }

        val removedUuids = mutableListOf<String>()
        for (dup in plan.toRemove) {
            removedUuids.add(dup.getUUIDString())
            pm.removeProfile(context, dup)
        }
        MinabServerStats.removeStatsForUuids(context, removedUuids)
        MinabStaleResults.removeForUuids(context, removedUuids)
        return plan.toRemove.size
    }

    /** Return ONLY servers that were genuinely tested and failed/blocked (protects untested servers). */
    fun findFailedProfiles(profiles: Collection<VpnProfile>): List<VpnProfile> {
        val connectedUuid = try {
            if (VpnStatus.isVPNActive()) VpnStatus.getLastConnectedVPNProfile() else null
        } catch (_: Exception) {
            null
        }
        return profiles.filter { p ->
            p.getUUIDString() != connectedUuid && MinabVpnControl.isFailed(p)
        }
    }

    /** Return servers that have never been tested yet. */
    fun findUntestedProfiles(profiles: Collection<VpnProfile>): List<VpnProfile> {
        val connectedUuid = try {
            if (VpnStatus.isVPNActive()) VpnStatus.getLastConnectedVPNProfile() else null
        } catch (_: Exception) {
            null
        }
        return profiles.filter { p ->
            p.getUUIDString() != connectedUuid && !MinabVpnControl.isTested(p)
        }
    }

    /** Return servers that are unhealthy/failed (excludes connected VPN). */
    fun findInactiveProfiles(profiles: Collection<VpnProfile>): List<VpnProfile> {
        return findFailedProfiles(profiles)
    }

    /** Unified comparator used on both Home and Configs (fresh results rank ahead of stale ones). */
    fun sortProfiles(
        profiles: List<VpnProfile>,
        sortMode: Int,
        favorites: Set<String>,
        favoritesFirst: Boolean
    ): List<VpnProfile> = sortProfiles(profiles, sortMode, favorites, favoritesFirst, emptySet(), emptySet())

    fun sortProfiles(
        profiles: List<VpnProfile>,
        sortMode: Int,
        favorites: Set<String>,
        favoritesFirst: Boolean,
        stalePingUuids: Set<String>,
        staleRealUuids: Set<String>
    ): List<VpnProfile> {
        fun realTier(p: VpnProfile): Int {
            val uuid = p.getUUIDString()
            return when {
                p.mLastRealMs > 0 && !staleRealUuids.contains(uuid) -> 0
                p.mLastRealMs > 0 -> 1
                p.mLastPingMs > 0 && !stalePingUuids.contains(uuid) -> 2
                p.mLastPingMs > 0 -> 3
                else -> 4
            }
        }

        fun pingTier(p: VpnProfile): Int {
            val uuid = p.getUUIDString()
            return when {
                p.mLastPingMs > 0 && !stalePingUuids.contains(uuid) -> 0
                p.mLastPingMs > 0 -> 1
                else -> 2
            }
        }

        val baseComparator: Comparator<VpnProfile> = when (sortMode) {
            SORT_PING -> compareBy<VpnProfile> { pingTier(it) }
                .thenBy { if (it.mLastPingMs > 0) it.mLastPingMs else Long.MAX_VALUE }
                .thenComparator { a, b -> naturalCompare(a.mName, b.mName) }

            SORT_LRU -> compareByDescending<VpnProfile> { it.mLastUsed }
                .thenComparator { a, b -> naturalCompare(a.mName, b.mName) }

            SORT_COUNTRY -> compareBy<VpnProfile> {
                CategoryStore.normalise(it.getCategory())
            }.thenBy { realTier(it) }
                .thenBy { if (it.mLastRealMs > 0) it.mLastRealMs else Long.MAX_VALUE }
                .thenBy { pingTier(it) }
                .thenBy { if (it.mLastPingMs > 0) it.mLastPingMs else Long.MAX_VALUE }
                .thenComparator { a, b -> naturalCompare(a.mName, b.mName) }

            SORT_NAME -> Comparator { a, b -> naturalCompare(a.mName, b.mName) }

            // SORT_REAL (Default & Recommended)
            else -> compareBy<VpnProfile> { realTier(it) }
                .thenBy { if (it.mLastRealMs > 0) it.mLastRealMs else Long.MAX_VALUE }
                .thenBy { if (it.mLastPingMs > 0) it.mLastPingMs else Long.MAX_VALUE }
                .thenComparator { a, b -> naturalCompare(a.mName, b.mName) }
        }
        return if (favoritesFirst) {
            profiles.sortedWith(
                compareByDescending<VpnProfile> { favorites.contains(it.getUUIDString()) }
                    .then(baseComparator)
            )
        } else {
            profiles.sortedWith(baseComparator)
        }
    }
}
