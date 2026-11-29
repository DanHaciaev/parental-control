package com.teo.core.util

import java.nio.ByteBuffer
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/**
 * One-time codes that open the laptop's login gate without internet — like Google Authenticator,
 * but each code also carries how many minutes it grants. The parent app and the Windows service
 * (windows-client/NestKidCommon/OfflineCode.cs, same algorithm — keep them in sync) share a
 * random secret created on the laptop at setup.
 *
 * code = HOTP-style truncation of HMAC-SHA1(secret, counter ‖ minutes), 6 digits, where counter =
 * unix seconds / [STEP_SECONDS]. The laptop accepts the last few steps, so a code read out over
 * the phone stays good for about two and a half minutes.
 */
object OfflineCode {
    const val STEP_SECONDS = 30L
    const val DIGITS = 6

    /** The only durations a code can grant — the laptop tries each when checking a code. */
    val MINUTE_OPTIONS = listOf(10, 15, 20, 30, 45, 60, 90, 120, 150, 180, 240)

    fun generate(secret: ByteArray, minutes: Int, unixSeconds: Long = System.currentTimeMillis() / 1000): String =
        codeFor(secret, unixSeconds / STEP_SECONDS, minutes)

    /** Seconds until the current code rolls over — for the countdown next to it. */
    fun secondsLeft(unixSeconds: Long = System.currentTimeMillis() / 1000): Int =
        (STEP_SECONDS - unixSeconds % STEP_SECONDS).toInt()

    private fun codeFor(secret: ByteArray, counter: Long, minutes: Int): String {
        val message = ByteBuffer.allocate(10).putLong(counter).putShort(minutes.toShort()).array()
        val mac = Mac.getInstance("HmacSHA1").apply { init(SecretKeySpec(secret, "HmacSHA1")) }
        val hash = mac.doFinal(message)
        val offset = hash.last().toInt() and 0x0F
        val binary = ((hash[offset].toInt() and 0x7F) shl 24) or
            ((hash[offset + 1].toInt() and 0xFF) shl 16) or
            ((hash[offset + 2].toInt() and 0xFF) shl 8) or
            (hash[offset + 3].toInt() and 0xFF)
        return (binary % 1_000_000).toString().padStart(DIGITS, '0')
    }
}
