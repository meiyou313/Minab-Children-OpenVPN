/*
 * Minab — addition on top of ics-openvpn (GPLv2).
 * Copyright (c) 2026 Minab contributors.
 * Distributed under the GNU GPL v2, same as the base project.
 *
 * MinabWidgetSync: authoritative cross-process (:openvpn -> UI/widget)
 * state & live-speed bridge. Persists live VPN state atomically in
 * noBackupFilesDir and pushes immediate foreground explicit broadcasts to
 * MinabWidgetProvider so widgets stay accurate even when the UI process
 * is backgrounded or killed.
 */

package de.blinkt.openvpn.minab;

import android.app.ActivityManager;
import android.appwidget.AppWidgetManager;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.os.Process;
import android.os.SystemClock;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.util.List;
import java.util.Objects;
import java.util.Properties;

import de.blinkt.openvpn.core.ConnectionStatus;

public final class MinabWidgetSync {

    public static final String ACTION_WIDGET_SYNC = "de.blinkt.openvpn.minab.WIDGET_SYNC";
    public static final String EXTRA_LEVEL = "minab_sync_level";
    public static final String EXTRA_UUID = "minab_sync_uuid";
    public static final String EXTRA_PROFILE_NAME = "minab_sync_profile_name";
    public static final String EXTRA_DOWN_TEXT = "minab_sync_down";
    public static final String EXTRA_UP_TEXT = "minab_sync_up";
    public static final String EXTRA_SERVICE_PID = "minab_sync_pid";
    public static final String EXTRA_IS_SPEED_ONLY = "minab_sync_speed_only";

    public static final String DEFAULT_DOWN_SPEED = "↓ 0 B/s";
    public static final String DEFAULT_UP_SPEED = "↑ 0 B/s";

    private static final String FILE_NAME = "minab_vpn_live_state.properties";
    private static final String TEMP_FILE_NAME = "minab_vpn_live_state.properties.tmp";
    private static final String WIDGET_RECEIVER_CLASS = "de.blinkt.openvpn.minab.MinabWidgetProvider";
    private static final String LARGE_WIDGET_CLASS = "de.blinkt.openvpn.minab.MinabLargeWidgetProvider";
    private static final long SPEED_PUSH_INTERVAL_MS = 2500L;

    private static final Object STATE_LOCK = new Object();

    private static ConnectionStatus sLastLevel = ConnectionStatus.LEVEL_NOTCONNECTED;
    private static String sLastUuid = "";
    private static String sLastProfileName = "";
    private static String sLastDownText = DEFAULT_DOWN_SPEED;
    private static String sLastUpText = DEFAULT_UP_SPEED;
    private static int sLastServicePid = 0;
    private static long sLastSpeedPushElapsedMs = 0L;

    public static final class Snapshot {
        public final ConnectionStatus level;
        public final String uuid;
        public final String profileName;
        public final String downText;
        public final String upText;
        public final int servicePid;
        public final long updatedElapsedMs;
        public final boolean active;

        public Snapshot(
                ConnectionStatus level,
                String uuid,
                String profileName,
                String downText,
                String upText,
                int servicePid,
                long updatedElapsedMs,
                boolean active) {
            this.level = level;
            this.uuid = uuid;
            this.profileName = profileName;
            this.downText = downText;
            this.upText = upText;
            this.servicePid = servicePid;
            this.updatedElapsedMs = updatedElapsedMs;
            this.active = active;
        }
    }

    private MinabWidgetSync() {
    }

    public static boolean isLevelActive(ConnectionStatus level) {
        return level != null
                && level != ConnectionStatus.LEVEL_NOTCONNECTED
                && level != ConnectionStatus.LEVEL_AUTH_FAILED;
    }

    public static void onServiceStateChanged(
            Context context,
            ConnectionStatus level,
            String uuid,
            String profileName) {
        if (context == null) return;
        Context appCtx = context.getApplicationContext();
        ConnectionStatus effectiveLevel = level != null ? level : ConnectionStatus.LEVEL_NOTCONNECTED;
        String cleanUuid = uuid != null ? uuid.trim() : "";
        String cleanName = profileName != null ? profileName.trim() : "";
        int pid = isLevelActive(effectiveLevel) ? Process.myPid() : 0;

        synchronized (STATE_LOCK) {
            boolean stateSame = effectiveLevel == sLastLevel
                    && Objects.equals(cleanUuid, sLastUuid)
                    && Objects.equals(cleanName, sLastProfileName)
                    && pid == sLastServicePid;

            sLastLevel = effectiveLevel;
            sLastUuid = cleanUuid;
            sLastProfileName = cleanName;
            sLastServicePid = pid;
            if (effectiveLevel != ConnectionStatus.LEVEL_CONNECTED) {
                sLastDownText = DEFAULT_DOWN_SPEED;
                sLastUpText = DEFAULT_UP_SPEED;
                sLastSpeedPushElapsedMs = 0L;
            }

            if (stateSame) {
                return;
            }

            writeStateLocked(appCtx, effectiveLevel, cleanUuid, cleanName, sLastDownText, sLastUpText, pid);
            sendSyncBroadcast(appCtx, effectiveLevel, cleanUuid, cleanName, sLastDownText, sLastUpText, pid, false);
        }
    }

    public static void onServiceStopped(Context context) {
        if (context == null) return;
        Context appCtx = context.getApplicationContext();
        synchronized (STATE_LOCK) {
            boolean wasActiveOrKnown = sLastLevel != ConnectionStatus.LEVEL_NOTCONNECTED
                    || !sLastUuid.isEmpty()
                    || sLastServicePid != 0;
            sLastLevel = ConnectionStatus.LEVEL_NOTCONNECTED;
            sLastUuid = "";
            sLastProfileName = "";
            sLastDownText = DEFAULT_DOWN_SPEED;
            sLastUpText = DEFAULT_UP_SPEED;
            sLastServicePid = 0;
            sLastSpeedPushElapsedMs = 0L;
            writeStateLocked(
                    appCtx,
                    ConnectionStatus.LEVEL_NOTCONNECTED,
                    "",
                    "",
                    DEFAULT_DOWN_SPEED,
                    DEFAULT_UP_SPEED,
                    0);
            if (wasActiveOrKnown) {
                sendSyncBroadcast(
                        appCtx,
                        ConnectionStatus.LEVEL_NOTCONNECTED,
                        "",
                        "",
                        DEFAULT_DOWN_SPEED,
                        DEFAULT_UP_SPEED,
                        0,
                        false);
            }
        }
    }

    public static void onServiceByteCount(Context context, String downText, String upText) {
        if (context == null) return;
        Context appCtx = context.getApplicationContext();
        long now = SystemClock.elapsedRealtime();

        synchronized (STATE_LOCK) {
            if (sLastLevel != ConnectionStatus.LEVEL_CONNECTED) {
                return;
            }
            if (now - sLastSpeedPushElapsedMs < SPEED_PUSH_INTERVAL_MS) {
                return;
            }
            if (!hasLargeWidgets(appCtx)) {
                return;
            }
            sLastSpeedPushElapsedMs = now;
            sLastDownText = (downText != null && !downText.isEmpty()) ? downText : DEFAULT_DOWN_SPEED;
            sLastUpText = (upText != null && !upText.isEmpty()) ? upText : DEFAULT_UP_SPEED;
            writeStateLocked(
                    appCtx,
                    sLastLevel,
                    sLastUuid,
                    sLastProfileName,
                    sLastDownText,
                    sLastUpText,
                    sLastServicePid);
            sendSyncBroadcast(
                    appCtx,
                    sLastLevel,
                    sLastUuid,
                    sLastProfileName,
                    sLastDownText,
                    sLastUpText,
                    sLastServicePid,
                    true);
        }
    }

    /**
     * Reads the persisted authoritative VPN state from disk, returning null if no
     * state file has ever been written yet. Validates that the :openvpn service PID
     * is still alive whenever the recorded state is active.
     */
    public static Snapshot readLiveSnapshot(Context context) {
        if (context == null) return null;
        Context appCtx = context.getApplicationContext();
        File file = new File(appCtx.getNoBackupFilesDir(), FILE_NAME);
        if (!file.exists()) return null;

        Properties props = new Properties();
        synchronized (STATE_LOCK) {
            try (FileInputStream fis = new FileInputStream(file)) {
                props.load(fis);
            } catch (Exception e) {
                return null;
            }
        }

        String levelName = props.getProperty("level", ConnectionStatus.LEVEL_NOTCONNECTED.name());
        ConnectionStatus level;
        try {
            level = ConnectionStatus.valueOf(levelName);
        } catch (Exception e) {
            level = ConnectionStatus.LEVEL_NOTCONNECTED;
        }
        String uuid = props.getProperty("uuid", "");
        String profileName = props.getProperty("profileName", "");
        String downText = props.getProperty("downText", DEFAULT_DOWN_SPEED);
        String upText = props.getProperty("upText", DEFAULT_UP_SPEED);
        int pid = 0;
        long updatedMs = 0L;
        try {
            pid = Integer.parseInt(props.getProperty("servicePid", "0"));
        } catch (Exception ignored) {
        }
        try {
            updatedMs = Long.parseLong(props.getProperty("updatedElapsedMs", "0"));
        } catch (Exception ignored) {
        }

        boolean active = isLevelActive(level);
        if (active && !isServicePidAlive(appCtx, pid)) {
            level = ConnectionStatus.LEVEL_NOTCONNECTED;
            uuid = "";
            profileName = "";
            downText = DEFAULT_DOWN_SPEED;
            upText = DEFAULT_UP_SPEED;
            pid = 0;
            active = false;
        } else if (!active) {
            downText = DEFAULT_DOWN_SPEED;
            upText = DEFAULT_UP_SPEED;
        }

        return new Snapshot(level, uuid, profileName, downText, upText, pid, updatedMs, active);
    }

    private static boolean hasLargeWidgets(Context appCtx) {
        try {
            AppWidgetManager mgr = AppWidgetManager.getInstance(appCtx);
            if (mgr == null) return false;
            int[] ids = mgr.getAppWidgetIds(new ComponentName(appCtx.getPackageName(), LARGE_WIDGET_CLASS));
            return ids != null && ids.length > 0;
        } catch (Exception ignored) {
            return false;
        }
    }

    private static boolean isServicePidAlive(Context appCtx, int pid) {
        if (pid <= 0) return false;
        try {
            ActivityManager am = (ActivityManager) appCtx.getSystemService(Context.ACTIVITY_SERVICE);
            if (am != null) {
                List<ActivityManager.RunningAppProcessInfo> procs = am.getRunningAppProcesses();
                if (procs != null) {
                    for (ActivityManager.RunningAppProcessInfo info : procs) {
                        if (info.pid == pid) {
                            return true;
                        }
                    }
                    return false;
                }
            }
        } catch (Exception ignored) {
        }
        try {
            return new File("/proc/" + pid).exists();
        } catch (Exception ignored) {
            return false;
        }
    }

    private static void writeStateLocked(
            Context appCtx,
            ConnectionStatus level,
            String uuid,
            String profileName,
            String downText,
            String upText,
            int servicePid) {
        try {
            File dir = appCtx.getNoBackupFilesDir();
            if (dir != null && !dir.exists()) {
                //noinspection ResultOfMethodCallIgnored
                dir.mkdirs();
            }
            File target = new File(dir, FILE_NAME);
            File temp = new File(dir, TEMP_FILE_NAME);
            Properties props = new Properties();
            props.setProperty("level", level.name());
            props.setProperty("uuid", uuid != null ? uuid : "");
            props.setProperty("profileName", profileName != null ? profileName : "");
            props.setProperty("downText", downText != null ? downText : DEFAULT_DOWN_SPEED);
            props.setProperty("upText", upText != null ? upText : DEFAULT_UP_SPEED);
            props.setProperty("servicePid", Integer.toString(servicePid));
            props.setProperty("updatedElapsedMs", Long.toString(SystemClock.elapsedRealtime()));

            try (FileOutputStream fos = new FileOutputStream(temp)) {
                props.store(fos, null);
                fos.getFD().sync();
            }
            if (!temp.renameTo(target)) {
                //noinspection ResultOfMethodCallIgnored
                target.delete();
                //noinspection ResultOfMethodCallIgnored
                temp.renameTo(target);
            }
        } catch (Exception ignored) {
        }
    }

    private static void sendSyncBroadcast(
            Context appCtx,
            ConnectionStatus level,
            String uuid,
            String profileName,
            String downText,
            String upText,
            int servicePid,
            boolean isSpeedOnly) {
        try {
            Intent intent = new Intent(ACTION_WIDGET_SYNC);
            intent.setClassName(appCtx.getPackageName(), WIDGET_RECEIVER_CLASS);
            intent.setPackage(appCtx.getPackageName());
            intent.addFlags(Intent.FLAG_RECEIVER_FOREGROUND);
            intent.putExtra(EXTRA_LEVEL, level.name());
            intent.putExtra(EXTRA_UUID, uuid != null ? uuid : "");
            intent.putExtra(EXTRA_PROFILE_NAME, profileName != null ? profileName : "");
            intent.putExtra(EXTRA_DOWN_TEXT, downText != null ? downText : DEFAULT_DOWN_SPEED);
            intent.putExtra(EXTRA_UP_TEXT, upText != null ? upText : DEFAULT_UP_SPEED);
            intent.putExtra(EXTRA_SERVICE_PID, servicePid);
            intent.putExtra(EXTRA_IS_SPEED_ONLY, isSpeedOnly);
            appCtx.sendBroadcast(intent);
        } catch (Exception ignored) {
        }
    }
}
