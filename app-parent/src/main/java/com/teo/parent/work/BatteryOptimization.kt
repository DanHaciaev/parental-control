package com.teo.parent.work

import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.PowerManager
import android.provider.Settings

/**
 * Battery optimization is what silences ParentAlertService: in Doze the phone drops its network,
 * the Firestore listener stops hearing new events, and a laptop request can sit unseen for hours.
 * Exempting the app keeps the listener alive and also lets EventPollWorker restart the service.
 */
object BatteryOptimization {
    private const val PREFS = "battery_optimization"
    private const val KEY_LAST_ASKED = "last_asked_ms"
    /** Asked at most once a day if the parent said no — the dialog is a system one, not ours. */
    private const val ASK_AGAIN_AFTER_MS = 24 * 60 * 60 * 1000L

    fun isExempt(context: Context): Boolean {
        val power = context.getSystemService(Context.POWER_SERVICE) as PowerManager
        return power.isIgnoringBatteryOptimizations(context.packageName)
    }

    @SuppressLint("BatteryLife") // Instant alerts for a parent are this app's core job.
    fun requestExemptionIfNeeded(context: Context) {
        if (isExempt(context)) return
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        if (now - prefs.getLong(KEY_LAST_ASKED, 0L) < ASK_AGAIN_AFTER_MS) return
        prefs.edit().putLong(KEY_LAST_ASKED, now).apply()
        val intent = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS)
            .setData(Uri.parse("package:${context.packageName}"))
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        runCatching { context.startActivity(intent) }.onFailure {
            // Some vendors hide this dialog — fall back to the general list.
            runCatching {
                context.startActivity(
                    Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                )
            }
        }
    }
}
