/*
 * Minab — addition on top of ics-openvpn (GPLv2).
 * Copyright (c) 2026 Minab contributors.
 * Distributed under the GNU GPL v2, same as the base project.
 *
 * MinabNewBadgeStore: tracks recently imported profiles and recently created or
 * updated groups (24 h window, cleared on user click/open) and builds shared
 * blue pulsing dot & NEW pill UI badges.
 */

package de.blinkt.openvpn.minab;

import android.content.Context;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.view.Gravity;
import android.view.View;
import android.view.animation.AlphaAnimation;
import android.view.animation.Animation;
import android.widget.LinearLayout;
import android.widget.TextView;

import de.blinkt.openvpn.VpnProfile;

public final class MinabNewBadgeStore {
    public static final long WINDOW_MS = 24L * 60 * 60 * 1000L;

    private static final String PREFS = "MinabNewBadges";
    private static final String P_PROF_IMP = "pi_";
    private static final String P_PROF_SEEN = "ps_";
    private static final String P_GRP_CREATED = "gc_";
    private static final String P_GRP_NEW_CFG = "gn_";
    private static final String P_GRP_SEEN = "gs_";

    private MinabNewBadgeStore() {
    }

    private static SharedPreferences prefs(Context context) {
        return context.getApplicationContext().getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    private static String normGroup(String group) {
        return CategoryStore.normalise(group).toLowerCase(java.util.Locale.US);
    }

    public static void markProfileImported(Context context, String uuid) {
        if (context == null || uuid == null || uuid.isEmpty()) return;
        prefs(context).edit().putLong(P_PROF_IMP + uuid, System.currentTimeMillis()).apply();
    }

    public static void markProfileSeen(Context context, String uuid) {
        if (context == null || uuid == null || uuid.isEmpty()) return;
        prefs(context).edit().putLong(P_PROF_SEEN + uuid, System.currentTimeMillis()).apply();
    }

    public static void markGroupCreated(Context context, String group) {
        if (context == null || group == null || group.trim().isEmpty()) return;
        String clean = CategoryStore.normalise(group);
        if (CategoryStore.DEFAULT_CATEGORY.equalsIgnoreCase(clean)) return;
        prefs(context).edit().putLong(P_GRP_CREATED + normGroup(clean), System.currentTimeMillis()).apply();
    }

    public static void markGroupReceivedConfig(Context context, String group) {
        if (context == null || group == null || group.trim().isEmpty()) return;
        prefs(context).edit().putLong(P_GRP_NEW_CFG + normGroup(group), System.currentTimeMillis()).apply();
    }

    public static void markGroupSeen(Context context, String group) {
        if (context == null || group == null || group.trim().isEmpty()) return;
        prefs(context).edit().putLong(P_GRP_SEEN + normGroup(group), System.currentTimeMillis()).apply();
    }

    public static boolean isProfileNew(Context context, String uuid) {
        if (context == null || uuid == null || uuid.isEmpty()) return false;
        SharedPreferences p = prefs(context);
        long imp = p.getLong(P_PROF_IMP + uuid, 0L);
        if (imp <= 0L || System.currentTimeMillis() - imp > WINDOW_MS) return false;
        long seen = p.getLong(P_PROF_SEEN + uuid, 0L);
        return seen < imp;
    }

    public static boolean isGroupNew(Context context, String group) {
        if (context == null || group == null || group.trim().isEmpty()) return false;
        if (CategoryStore.DEFAULT_CATEGORY.equalsIgnoreCase(group.trim())) return false;
        SharedPreferences p = prefs(context);
        String key = normGroup(group);
        long created = p.getLong(P_GRP_CREATED + key, 0L);
        if (created <= 0L || System.currentTimeMillis() - created > WINDOW_MS) return false;
        long seen = p.getLong(P_GRP_SEEN + key, 0L);
        return seen < created;
    }

    public static boolean hasGroupNewConfigs(Context context, String group) {
        if (context == null || group == null || group.trim().isEmpty()) return false;
        SharedPreferences p = prefs(context);
        String key = normGroup(group);
        long added = p.getLong(P_GRP_NEW_CFG + key, 0L);
        if (added <= 0L || System.currentTimeMillis() - added > WINDOW_MS) return false;
        long seen = p.getLong(P_GRP_SEEN + key, 0L);
        return seen < added;
    }

    private static int dp(Context context, float val) {
        return Math.round(val * context.getResources().getDisplayMetrics().density);
    }

    public static void applyProfileTitleBadge(Context context, TextView titleView, VpnProfile profile) {
        if (context == null || titleView == null || profile == null) return;
        if (isProfileNew(context, profile.getUUIDString())) {
            int size = dp(context, 7f);
            GradientDrawable dot = new GradientDrawable();
            dot.setShape(GradientDrawable.OVAL);
            dot.setColor(0xFF3B82F6);
            dot.setSize(size, size);
            titleView.setCompoundDrawablesRelativeWithIntrinsicBounds(dot, null, null, null);
            titleView.setCompoundDrawablePadding(dp(context, 5f));
        } else {
            titleView.setCompoundDrawablesRelativeWithIntrinsicBounds(null, null, null, null);
        }
    }

    public static View createBlueDotView(Context context) {
        int size = dp(context, 7f);
        View dot = new View(context);
        GradientDrawable bg = new GradientDrawable();
        bg.setShape(GradientDrawable.OVAL);
        bg.setColor(0xFF3B82F6);
        dot.setBackground(bg);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(size, size);
        lp.setMarginEnd(dp(context, 5f));
        dot.setLayoutParams(lp);

        AlphaAnimation pulse = new AlphaAnimation(1.0f, 0.35f);
        pulse.setDuration(900);
        pulse.setRepeatMode(Animation.REVERSE);
        pulse.setRepeatCount(Animation.INFINITE);
        dot.startAnimation(pulse);
        return dot;
    }

    public static TextView createNewGroupPill(Context context) {
        TextView pill = new TextView(context);
        pill.setText("NEW");
        pill.setTextSize(8.5f);
        pill.setTypeface(null, Typeface.BOLD);
        pill.setTextColor(Color.WHITE);
        pill.setGravity(Gravity.CENTER);
        pill.setPadding(dp(context, 5f), dp(context, 1f), dp(context, 5f), dp(context, 1f));
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius(dp(context, 99f));
        bg.setColor(0xFF2563EB);
        pill.setBackground(bg);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.setMarginStart(dp(context, 5f));
        pill.setLayoutParams(lp);
        return pill;
    }
}
