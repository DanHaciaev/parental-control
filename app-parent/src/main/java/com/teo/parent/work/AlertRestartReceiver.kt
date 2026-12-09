package com.teo.parent.work

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/**
 * Brings the live event listener back after the phone restarts or the app is updated. Without it
 * ParentAlertService only started when the parent opened the app, so after a reboot every alert
 * (the laptop asking to be opened included) waited for EventPollWorker — 15 minutes at best, hours
 * once the phone dozes.
 */
class AlertRestartReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.action) {
            Intent.ACTION_BOOT_COMPLETED,
            Intent.ACTION_MY_PACKAGE_REPLACED -> {
                runCatching { ParentAlertService.start(context) }
                WorkScheduler.scheduleEventPoll(context)
            }
        }
    }
}
