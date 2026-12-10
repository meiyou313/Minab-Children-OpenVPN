/*
 * Minab — addition on top of ics-openvpn (GPLv2).
 * Copyright (c) 2026 Minab contributors.
 * Distributed under the GNU GPL v2, same as the base project.
 *
 * MinabConnectionAlert: optional Android heads-up pop-up alert and
 * synthesized soft chime on VPN connect / disconnect transitions.
 * Both toggles default to OFF on Android.
 */

package de.blinkt.openvpn.minab

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioTrack
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import de.blinkt.openvpn.R
import de.blinkt.openvpn.activities.MainActivity
import de.blinkt.openvpn.core.ConnectionStatus
import de.blinkt.openvpn.core.Preferences
import java.util.concurrent.Executors
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.roundToInt
import kotlin.math.sin

object MinabConnectionAlert {

    const val PREF_CONN_POPUP = "minab_conn_popup"
    const val PREF_CONN_SOUND = "minab_conn_sound"

    private const val CHANNEL_ID = "minab_conn_alert_v1"
    private const val NOTIFICATION_ID = 9842
    private const val STATE_PREFS = "MinabConnAlertState"
    private const val KEY_WAS_CONNECTED = "was_connected"
    private const val KEY_LAST_NAME = "last_name"

    private val lock = Any()
    private val audioExecutor = Executors.newSingleThreadExecutor()

    @Volatile
    private var cachedConnectPcm: ShortArray? = null

    @Volatile
    private var cachedDisconnectPcm: ShortArray? = null

    fun isPopupEnabled(context: Context): Boolean = try {
        Preferences.getDefaultSharedPreferences(context.applicationContext)
            .getBoolean(PREF_CONN_POPUP, false)
    } catch (_: Exception) {
        false
    }

    fun isSoundEnabled(context: Context): Boolean = try {
        Preferences.getDefaultSharedPreferences(context.applicationContext)
            .getBoolean(PREF_CONN_SOUND, false)
    } catch (_: Exception) {
        false
    }

    fun onServiceStateTransition(
        context: Context,
        level: ConnectionStatus?,
        profileName: String?
    ) {
        val appCtx = context.applicationContext
        val testing = try {
            RealTester.isRunning()
        } catch (_: Exception) {
            false
        }
        if (testing || level == null) return

        val cleanName = profileName?.trim().orEmpty()
        var fireConnected: Boolean? = null
        var displayName = cleanName

        synchronized(lock) {
            val sp = appCtx.getSharedPreferences(STATE_PREFS, Context.MODE_PRIVATE)
            val wasConnected = sp.getBoolean(KEY_WAS_CONNECTED, false)
            val prevName = sp.getString(KEY_LAST_NAME, "") ?: ""

            if (level == ConnectionStatus.LEVEL_CONNECTED) {
                if (!wasConnected) {
                    sp.edit()
                        .putBoolean(KEY_WAS_CONNECTED, true)
                        .putString(KEY_LAST_NAME, cleanName)
                        .apply()
                    fireConnected = true
                } else if (cleanName.isNotEmpty() && cleanName != prevName) {
                    sp.edit().putString(KEY_LAST_NAME, cleanName).apply()
                }
            } else if (level == ConnectionStatus.LEVEL_NOTCONNECTED ||
                level == ConnectionStatus.LEVEL_AUTH_FAILED
            ) {
                if (wasConnected) {
                    displayName = if (cleanName.isNotEmpty()) cleanName else prevName
                    sp.edit()
                        .putBoolean(KEY_WAS_CONNECTED, false)
                        .putString(KEY_LAST_NAME, "")
                        .apply()
                    fireConnected = false
                }
            }
        }

        val connected = fireConnected ?: return
        if (isPopupEnabled(appCtx)) {
            showPopupNotification(appCtx, connected, displayName)
        }
        if (isSoundEnabled(appCtx)) {
            playChimeAsync(appCtx, connected)
        }
    }

    fun playPreview(context: Context) {
        playChimeAsync(context.applicationContext, connected = true)
    }

    private fun showPopupNotification(context: Context, connected: Boolean, serverName: String) {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                val granted = ContextCompat.checkSelfPermission(
                    context,
                    Manifest.permission.POST_NOTIFICATIONS
                ) == PackageManager.PERMISSION_GRANTED
                if (!granted) return
            }

            val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
                ?: return

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                val channel = NotificationChannel(
                    CHANNEL_ID,
                    context.getString(R.string.minab_conn_alert_channel_name),
                    NotificationManager.IMPORTANCE_HIGH
                ).apply {
                    setSound(null, null)
                    enableVibration(false)
                    enableLights(false)
                    setShowBadge(false)
                }
                manager.createNotificationChannel(channel)
            }

            val openIntent = Intent(context, MainActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
            }
            val pi = PendingIntent.getActivity(
                context,
                NOTIFICATION_ID,
                openIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )

            val title = context.getString(
                if (connected) R.string.minab_conn_alert_connected
                else R.string.minab_conn_alert_disconnected
            )
            val body = if (serverName.isNotBlank()) serverName else context.getString(R.string.app)

            val builder = NotificationCompat.Builder(context, CHANNEL_ID)
                .setSmallIcon(
                    if (connected) R.drawable.ic_stat_minab else R.drawable.ic_stat_minab_offline
                )
                .setContentTitle(title)
                .setContentText(body)
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .setCategory(NotificationCompat.CATEGORY_STATUS)
                .setDefaults(0)
                .setSound(null)

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                builder.setTimeoutAfter(4000L)
            }

            manager.notify(NOTIFICATION_ID, builder.build())
        } catch (_: Exception) {
        }
    }

    private fun playChimeAsync(context: Context, connected: Boolean) {
        try {
            audioExecutor.execute {
                playChimeSync(context, connected)
            }
        } catch (_: Exception) {
        }
    }

    private fun playChimeSync(context: Context, connected: Boolean) {
        var track: AudioTrack? = null
        try {
            val am = context.getSystemService(Context.AUDIO_SERVICE) as? AudioManager
            if (am != null && am.ringerMode != AudioManager.RINGER_MODE_NORMAL) {
                return
            }

            val samples = getOrBuildPcm(connected)
            val byteCount = samples.size * 2
            val attrs = AudioAttributes.Builder()
                .setUsage(AudioAttributes.USAGE_NOTIFICATION_EVENT)
                .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                .build()
            val format = AudioFormat.Builder()
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                .setSampleRate(44100)
                .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                .build()

            track = AudioTrack(
                attrs,
                format,
                byteCount,
                AudioTrack.MODE_STATIC,
                AudioManager.AUDIO_SESSION_ID_GENERATE
            )
            if (track.state != AudioTrack.STATE_INITIALIZED) {
                return
            }
            track.write(samples, 0, samples.size)
            track.play()
            val durationMs = (samples.size * 1000L) / 44100L + 40L
            Thread.sleep(durationMs)
        } catch (_: Exception) {
        } finally {
            try {
                track?.stop()
            } catch (_: Exception) {
            }
            try {
                track?.release()
            } catch (_: Exception) {
            }
        }
    }

    private fun getOrBuildPcm(connected: Boolean): ShortArray {
        if (connected) {
            cachedConnectPcm?.let { return it }
            val built = synthesizeTwoToneChime(
                freq1 = 523.25, dur1Sec = 0.105,
                freq2 = 783.99, offset2Sec = 0.090, dur2Sec = 0.155,
                gain = 0.24
            )
            cachedConnectPcm = built
            return built
        } else {
            cachedDisconnectPcm?.let { return it }
            val built = synthesizeTwoToneChime(
                freq1 = 659.25, dur1Sec = 0.100,
                freq2 = 493.88, offset2Sec = 0.085, dur2Sec = 0.145,
                gain = 0.22
            )
            cachedDisconnectPcm = built
            return built
        }
    }

    private fun synthesizeTwoToneChime(
        freq1: Double,
        dur1Sec: Double,
        freq2: Double,
        offset2Sec: Double,
        dur2Sec: Double,
        gain: Double
    ): ShortArray {
        val sampleRate = 44100
        val totalSec = offset2Sec + dur2Sec
        val totalSamples = (sampleRate * totalSec).roundToInt()
        val out = ShortArray(totalSamples)

        for (i in 0 until totalSamples) {
            val t = i.toDouble() / sampleRate
            var sample = 0.0

            if (t < dur1Sec) {
                sample += toneSample(t, dur1Sec, freq1)
            }
            if (t >= offset2Sec && t < offset2Sec + dur2Sec) {
                sample += toneSample(t - offset2Sec, dur2Sec, freq2)
            }

            val scaled = (sample * gain).coerceIn(-0.98, 0.98)
            out[i] = (scaled * Short.MAX_VALUE).roundToInt().toShort()
        }
        return out
    }

    private fun toneSample(t: Double, dur: Double, freq: Double): Double {
        val attackSec = 0.012
        val attack = if (t < attackSec) 0.5 * (1.0 - cos(PI * t / attackSec)) else 1.0
        val decay = exp(-5.2 * (t / dur))
        val tail = if (t > dur - 0.015) ((dur - t) / 0.015).coerceIn(0.0, 1.0) else 1.0
        val fundamental = sin(2.0 * PI * freq * t)
        val overtone = 0.18 * sin(2.0 * PI * (freq * 2.0) * t)
        return (fundamental + overtone) * attack * decay * tail
    }
}
