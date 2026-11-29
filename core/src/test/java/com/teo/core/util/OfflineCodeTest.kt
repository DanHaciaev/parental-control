package com.teo.core.util

import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * The laptop (windows-client/NestKidCommon/OfflineCode.cs) checks codes this app generates, so
 * both must produce identical codes. These vectors were computed by the C# implementation; if
 * this test fails, one side changed and offline codes would stop working.
 */
class OfflineCodeTest {
    private val secret = ByteArray(20) { ((it + 1) * 7).toByte() }

    @Test
    fun matchesWindowsImplementation() {
        assertEquals("707439", OfflineCode.generate(secret, 60, 56789012L * OfflineCode.STEP_SECONDS))
        assertEquals("147274", OfflineCode.generate(secret, 15, 56789013L * OfflineCode.STEP_SECONDS))
        assertEquals("642929", OfflineCode.generate(secret, 240, 1L * OfflineCode.STEP_SECONDS))
        assertEquals("441521", OfflineCode.generate(secret, 10, 99999999L * OfflineCode.STEP_SECONDS))
    }
}
