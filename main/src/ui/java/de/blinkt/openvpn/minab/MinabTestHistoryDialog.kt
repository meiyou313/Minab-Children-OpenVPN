/*
 * Minab — addition on top of ics-openvpn (GPLv2).
 * Copyright (c) 2026 Minab contributors.
 * Distributed under the GNU GPL v2, same as the base project.
 *
 * MinabTestHistoryDialog: browse saved test runs by network & time, rename
 * network labels ("Home Wi-Fi", "University", etc.), inspect healthy servers,
 * connect directly, or re-apply historical test results onto the main list.
 */

package de.blinkt.openvpn.minab

import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.graphics.Typeface
import android.net.Uri
import android.view.LayoutInflater
import android.view.View
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.ImageButton
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import androidx.core.content.ContextCompat
import de.blinkt.openvpn.R
import de.blinkt.openvpn.VpnProfile
import de.blinkt.openvpn.core.ProfileManager
import java.io.File
import java.io.FileOutputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.Executors

object MinabTestHistoryDialog {

    private const val PREFS_NAME = "MinabPrefs"
    private const val KEY_HIDE_EMPTY_RUNS = "minab_history_hide_empty_v1"

    fun show(context: Context, onConnectProfile: (VpnProfile) -> Unit) {
        val root = LayoutInflater.from(context).inflate(R.layout.minab_test_history_dialog, null)
        val filterRow = root.findViewById<LinearLayout>(R.id.minab_history_filters)
        val hideEmptyCheck = root.findViewById<CheckBox>(R.id.minab_history_hide_empty)
        val listContainer = root.findViewById<LinearLayout>(R.id.minab_history_list)
        val emptyView = root.findViewById<TextView>(R.id.minab_history_empty)
        val clearAllBtn = root.findViewById<TextView>(R.id.minab_history_clear_all)
        val closeBtn = root.findViewById<ImageButton>(R.id.minab_history_close)

        val dialog = AlertDialog.Builder(context)
            .setView(root)
            .create()
        dialog.window?.setBackgroundDrawableResource(android.R.color.transparent)
        closeBtn?.setOnClickListener { dialog.dismiss() }

        val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        var hideEmpty = prefs.getBoolean(KEY_HIDE_EMPTY_RUNS, true)
        hideEmptyCheck?.isChecked = hideEmpty

        var selectedFilter: String? = null
        val timeFormat = SimpleDateFormat("MM-dd HH:mm", Locale.getDefault())

        fun render() {
            val allRuns = MinabTestHistory.getRuns(context)
            filterRow.removeAllViews()
            listContainer.removeAllViews()

            val distinctNets = allRuns.map { it.networkLabel }.distinct()
            val filterOptions = listOf<String?>(null) + distinctNets
            val dp = context.resources.displayMetrics.density
            for (opt in filterOptions) {
                val active = opt == selectedFilter
                val chip = TextView(context).apply {
                    text = opt ?: context.getString(R.string.minab_all_tab)
                    textSize = 11f
                    setBackgroundResource(
                        if (active) R.drawable.minab_chip_bg_selected else R.drawable.minab_chip_bg
                    )
                    setTextColor(
                        ContextCompat.getColor(
                            context,
                            if (active) R.color.minab_teal_dark else R.color.minab_chip_text
                        )
                    )
                    setTypeface(null, if (active) Typeface.BOLD else Typeface.NORMAL)
                    setPadding((10 * dp).toInt(), (4 * dp).toInt(), (10 * dp).toInt(), (4 * dp).toInt())
                    layoutParams = LinearLayout.LayoutParams(
                        LinearLayout.LayoutParams.WRAP_CONTENT,
                        LinearLayout.LayoutParams.WRAP_CONTENT
                    ).apply { marginEnd = (6 * dp).toInt() }
                    setOnClickListener {
                        selectedFilter = opt
                        render()
                    }
                }
                filterRow.addView(chip)
            }

            val netFiltered = if (selectedFilter == null) allRuns
            else allRuns.filter { it.networkLabel == selectedFilter }
            val shown = if (hideEmpty) netFiltered.filter { it.workingCount > 0 } else netFiltered

            if (shown.isEmpty()) {
                emptyView.visibility = View.VISIBLE
                emptyView.text = if (hideEmpty && netFiltered.isNotEmpty()) {
                    context.getString(R.string.minab_history_all_hidden, netFiltered.size)
                } else {
                    context.getString(R.string.minab_history_empty)
                }
            } else {
                emptyView.visibility = View.GONE
            }
            clearAllBtn.visibility = if (allRuns.isEmpty()) View.GONE else View.VISIBLE

            for (run in shown) {
                val card = LayoutInflater.from(context)
                    .inflate(R.layout.minab_test_history_item, listContainer, false)
                val typeView = card.findViewById<TextView>(R.id.minab_history_item_type)
                val netView = card.findViewById<TextView>(R.id.minab_history_item_network)
                val timeView = card.findViewById<TextView>(R.id.minab_history_item_time)
                val delBtn = card.findViewById<ImageButton>(R.id.minab_history_item_delete)
                val sumView = card.findViewById<TextView>(R.id.minab_history_item_summary)
                val serversView = card.findViewById<TextView>(R.id.minab_history_item_servers)
                val applyBtn = card.findViewById<Button>(R.id.minab_history_item_apply)
                val viewBtn = card.findViewById<Button>(R.id.minab_history_item_view)
                val connectBtn = card.findViewById<Button>(R.id.minab_history_item_connect)

                typeView.text = if (run.isRealTest) {
                    context.getString(R.string.minab_real_test)
                } else {
                    context.getString(R.string.minab_test_ping)
                }
                typeView.setBackgroundResource(
                    if (run.isRealTest) R.drawable.minab_ping_badge_fast
                    else R.drawable.minab_btn_primary
                )
                netView.text = "✎ " + run.networkLabel
                netView.setOnClickListener {
                    showRenameLabelDialog(context, run) { render() }
                }
                timeView.text = timeFormat.format(Date(run.timestampMs))

                val targetSuffix = if (run.isRealTest && run.targetHost.isNotEmpty()) {
                    " · ${run.targetHost}"
                } else ""
                sumView.text = context.getString(
                    R.string.minab_history_summary_fmt,
                    run.workingCount,
                    run.testedCount
                ) + targetSuffix

                val topWorking = run.results.filter { it.passed }.take(3)
                serversView.text = if (topWorking.isEmpty()) {
                    context.getString(R.string.minab_history_none_working)
                } else {
                    topWorking.joinToString("\n") { "• ${it.name} (${it.ms} ms)" }
                }

                delBtn.setOnClickListener {
                    MinabTestHistory.deleteRun(context, run.id)
                    render()
                }
                applyBtn.setOnClickListener {
                    val count = MinabTestHistory.applyRunToProfiles(context, run)
                    Toast.makeText(
                        context,
                        context.getString(R.string.minab_history_applied, count),
                        Toast.LENGTH_SHORT
                    ).show()
                    dialog.dismiss()
                }
                viewBtn.setOnClickListener {
                    showServersListDialog(context, run) { profile ->
                        dialog.dismiss()
                        onConnectProfile(profile)
                    }
                }
                val bestItem = topWorking.firstOrNull()
                connectBtn.isEnabled = bestItem != null
                connectBtn.alpha = if (bestItem != null) 1f else 0.45f
                connectBtn.setOnClickListener {
                    val targetUuid = bestItem?.uuid ?: return@setOnClickListener
                    val profile = try {
                        ProfileManager.getIfPresent(context, targetUuid)
                    } catch (_: Exception) {
                        null
                    }
                    if (profile != null) {
                        dialog.dismiss()
                        onConnectProfile(profile)
                    } else {
                        Toast.makeText(context, R.string.minab_no_profiles_yet, Toast.LENGTH_SHORT).show()
                    }
                }
                listContainer.addView(card)
            }
        }

        hideEmptyCheck?.setOnCheckedChangeListener { _, checked ->
            hideEmpty = checked
            prefs.edit().putBoolean(KEY_HIDE_EMPTY_RUNS, checked).apply()
            render()
        }

        clearAllBtn.setOnClickListener {
            MinabTestHistory.clearAll(context)
            selectedFilter = null
            render()
        }

        render()
        dialog.show()
    }

    private fun showRenameLabelDialog(
        context: Context,
        run: MinabTestHistory.TestRunRecord,
        onDone: () -> Unit
    ) {
        MinabDialogs.showTextInput(
            context = context,
            title = context.getString(R.string.minab_history_rename_network),
            initialText = run.networkLabel,
            hint = context.getString(R.string.minab_history_label_hint)
        ) { newLabel ->
            MinabTestHistory.renameNetworkLabel(context, run.id, newLabel)
            onDone()
        }
    }

    private fun resolvePassedProfiles(
        context: Context,
        passed: List<MinabTestHistory.TestItemResult>
    ): List<VpnProfile> {
        val profiles = ArrayList<VpnProfile>(passed.size)
        for (item in passed) {
            val p = try {
                ProfileManager.getIfPresent(context, item.uuid)
            } catch (_: Exception) {
                null
            }
            if (p != null) profiles.add(p)
        }
        return profiles
    }

    private fun showAddWorkingToGroupDialog(
        context: Context,
        profiles: List<VpnProfile>
    ) {
        val categories = CategoryStore.getOrderedCategories(context)
            .filter { it != CategoryStore.DEFAULT_CATEGORY }
        val items = ArrayList<MinabDialogs.ActionItem>(categories.size + 1)
        for (cat in categories) {
            items.add(
                MinabDialogs.ActionItem(
                    title = cat,
                    iconRes = R.drawable.ic_baseline_folder_24
                ) {
                    applyWorkingToGroup(context, profiles, cat)
                }
            )
        }
        items.add(
            MinabDialogs.ActionItem(
                title = context.getString(R.string.minab_new_category),
                iconRes = R.drawable.ic_baseline_add_circle_outline_24
            ) {
                MinabDialogs.showTextInput(
                    context = context,
                    title = context.getString(R.string.minab_new_category),
                    hint = context.getString(R.string.minab_category_name_hint)
                ) { name ->
                    val trimmed = name.trim()
                    if (trimmed.isNotEmpty()) {
                        applyWorkingToGroup(context, profiles, trimmed)
                    }
                }
            }
        )
        MinabDialogs.showActionList(
            context = context,
            title = context.getString(R.string.minab_add_to_group_title),
            iconRes = R.drawable.ic_baseline_folder_24,
            items = items
        )
    }

    private fun applyWorkingToGroup(
        context: Context,
        profiles: List<VpnProfile>,
        groupName: String
    ) {
        CategoryStore.addCategory(context, groupName)
        var done = 0
        for (p in profiles) {
            p.addToGroup(groupName)
            ProfileManager.saveProfile(context, p)
            done++
        }
        if (done > 0) {
            ProfileManager.getInstance(context).saveProfileList(context)
            MinabProfileBus.notifyChanged()
        }
        Toast.makeText(
            context,
            context.getString(R.string.minab_added_to_group, done, groupName),
            Toast.LENGTH_SHORT
        ).show()
    }

    private fun shareWorkingZip(
        context: Context,
        run: MinabTestHistory.TestRunRecord,
        profiles: List<VpnProfile>
    ) {
        val appCtx = context.applicationContext
        val label = run.networkLabel.ifBlank { "Working" }
        Executors.newSingleThreadExecutor().execute {
            var outFile: File? = null
            var count = 0
            try {
                val target = File(
                    appCtx.cacheDir,
                    MinabBackup.buildShareZipFileName(MinabBackup.SCOPE_SELECTED, label, profiles.size)
                )
                FileOutputStream(target).use { stream ->
                    count = MinabBackup.writeProfilesZip(appCtx, profiles, stream, MinabBackup.SCOPE_SELECTED, label)
                }
                if (count > 0) outFile = target
            } catch (_: Exception) {
                outFile = null
            }
            val finalFile = outFile
            android.os.Handler(android.os.Looper.getMainLooper()).post {
                if (finalFile == null) {
                    Toast.makeText(appCtx, R.string.minab_share_failed, Toast.LENGTH_LONG).show()
                    return@post
                }
                try {
                    val uri = Uri.parse("content://" + appCtx.packageName + ".FileProvider/" + finalFile.name)
                    val intent = Intent(Intent.ACTION_SEND).apply {
                        type = "application/zip"
                        putExtra(Intent.EXTRA_STREAM, uri)
                        putExtra(Intent.EXTRA_SUBJECT, finalFile.name)
                        addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                    }
                    val chooser = Intent.createChooser(intent, appCtx.getString(R.string.minab_share_zip))
                    chooser.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    appCtx.startActivity(chooser)
                } catch (_: Exception) {
                    Toast.makeText(appCtx, R.string.minab_share_failed, Toast.LENGTH_LONG).show()
                }
            }
        }
    }

    private fun showServersListDialog(
        context: Context,
        run: MinabTestHistory.TestRunRecord,
        onConnect: (VpnProfile) -> Unit
    ) {
        val passed = run.results.filter { it.passed }
        if (passed.isEmpty()) {
            Toast.makeText(context, R.string.minab_history_none_working, Toast.LENGTH_SHORT).show()
            return
        }
        val items = ArrayList<MinabDialogs.ActionItem>(passed.size + 4)
        val workingProfiles = resolvePassedProfiles(context, passed)
        if (workingProfiles.isNotEmpty()) {
            items.add(
                MinabDialogs.ActionItem(
                    title = context.getString(R.string.minab_history_add_group_working),
                    iconRes = R.drawable.ic_baseline_folder_24,
                    badgeText = "${workingProfiles.size}"
                ) {
                    showAddWorkingToGroupDialog(context, workingProfiles)
                }
            )
            items.add(
                MinabDialogs.ActionItem(
                    title = context.getString(R.string.minab_history_star_working),
                    iconRes = R.drawable.minab_star_on,
                    badgeText = "${workingProfiles.size}"
                ) {
                    val updatedFavs = MinabFavorites.getAll(context).toMutableSet()
                    for (p in workingProfiles) {
                        updatedFavs.add(p.getUUIDString())
                    }
                    MinabFavorites.setAll(context, updatedFavs)
                    MinabProfileBus.notifyChanged()
                    Toast.makeText(
                        context,
                        context.getString(R.string.minab_history_starred_toast, workingProfiles.size),
                        Toast.LENGTH_SHORT
                    ).show()
                }
            )
            items.add(
                MinabDialogs.ActionItem(
                    title = context.getString(R.string.minab_history_share_working),
                    iconRes = R.drawable.ic_minab_share_small,
                    badgeText = ".zip"
                ) {
                    shareWorkingZip(context, run, workingProfiles)
                }
            )
        }
        items.add(
            MinabDialogs.ActionItem(
                title = context.getString(R.string.minab_history_copy_working),
                iconRes = R.drawable.ic_minab_history,
                badgeText = "${passed.size}"
            ) {
                val summary = passed.joinToString("\n") { "${it.name} (${it.ms} ms)" }
                val cb = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
                cb?.setPrimaryClip(ClipData.newPlainText("Minab Working Servers", summary))
                Toast.makeText(context, R.string.minab_diag_copied, Toast.LENGTH_SHORT).show()
            }
        )
        for (item in passed) {
            items.add(
                MinabDialogs.ActionItem(
                    title = item.name,
                    iconRes = R.drawable.ic_minab_power,
                    badgeText = "${item.ms} ms"
                ) {
                    val p = try {
                        ProfileManager.getIfPresent(context, item.uuid)
                    } catch (_: Exception) {
                        null
                    }
                    if (p != null) {
                        onConnect(p)
                    } else {
                        Toast.makeText(context, R.string.minab_no_profiles_yet, Toast.LENGTH_SHORT).show()
                    }
                }
            )
        }
        MinabDialogs.showActionList(
            context = context,
            title = "${run.networkLabel} (${passed.size})",
            iconRes = R.drawable.ic_minab_history,
            items = items
        )
    }
}
