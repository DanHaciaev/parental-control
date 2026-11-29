package com.teo.core.model

import com.google.firebase.firestore.DocumentId
import com.google.firebase.firestore.ServerTimestamp
import java.util.Date

/**
 * A non-phone device paired to the family — currently just the Windows laptop client. Sibling to
 * [Family.childUid], not a replacement: the phone keeps using the single-slot childUid claim, and
 * each additional device gets its own doc here, keyed by its own anonymous auth uid (same
 * doc-id-doubles-as-auth-uid convention as childUid).
 *
 * There is deliberately no "unlock"/persistent-lock-state field: LockWorkStation() only returns
 * the OS to its lock screen, it doesn't block re-login, so enforcement on the Windows side is a
 * repeating action (re-lock whenever the session comes back unlocked while still over budget),
 * not a state this doc needs to track. Raising [dailyLimitMinutes] or the date rolling over
 * (which the device itself resets [todayMinutesUsed] for) is what actually ends it.
 */
data class Device(
    @DocumentId val id: String = "",
    val type: String = "windows",
    val label: String = "",
    val dailyLimitMinutes: Int? = null,
    @ServerTimestamp val createdAt: Date? = null,
    val todayDateKey: String = "",
    val todayMinutesUsed: Int = 0,
    @ServerTimestamp val lastSeenAt: Date? = null,
    val pendingCommand: PendingCommand? = null,
    /** Login gate: every Windows sign-in stays covered by the "waiting for a parent" screen until
     *  a parent grants time ([loginGrant]) or reads out an offline code (OfflineCode). Missing in
     *  older documents — treated as on. Parent-only in the rules. */
    val loginGate: Boolean = true,
    /** Written by the laptop when the child asks to sign in; a parent answers via [loginGrant]. */
    val loginRequest: LoginRequest? = null,
    /** The latest time a parent granted. Parent-only in the rules — the laptop can ask, never grant. */
    val loginGrant: LoginGrant? = null,
    /** Which grant the laptop is currently spending and how much of it is gone (reported by the laptop). */
    val activeGrantId: String? = null,
    val activeGrantUsedMinutes: Int = 0,
    /** True while the laptop is showing the gate (reported by the laptop). */
    val gateShowing: Boolean = false
) {
    val hasPendingLoginRequest: Boolean
        get() = loginGate && loginRequest?.status == LoginRequest.STATUS_PENDING

    /** Minutes left on the grant the laptop is using; null when no grant is running. */
    val grantMinutesLeft: Int?
        get() {
            val grant = loginGrant ?: return null
            if (grant.grantId.isEmpty() || grant.grantId != activeGrantId) return null
            return (grant.minutes - activeGrantUsedMinutes).coerceAtLeast(0)
        }
}

data class LoginRequest(
    val requestId: String = "",
    val status: String = STATUS_PENDING,
    val requestedAt: Date? = null
) {
    companion object {
        const val STATUS_PENDING = "PENDING"
        const val STATUS_APPROVED = "APPROVED"
        const val STATUS_DENIED = "DENIED"
    }
}

data class LoginGrant(
    val grantId: String = "",
    val minutes: Int = 0,
    val grantedAt: Date? = null
)
