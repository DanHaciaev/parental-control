package com.teo.core.repository

import java.util.UUID
import java.util.Base64
import com.teo.core.model.LoginRequest
import com.google.firebase.firestore.FieldValue
import com.google.firebase.firestore.FirebaseFirestore
import com.teo.core.FirestorePaths
import com.teo.core.model.CommandStatus
import com.teo.core.model.CommandType
import com.teo.core.model.Device
import com.teo.core.model.PendingCommand
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.tasks.await
import javax.inject.Inject
import javax.inject.Singleton

/** Non-phone devices (currently just the Windows laptop client) — see [Device] for why this is a
 *  sibling to the phone's single-slot childUid rather than a replacement for it. */
@Singleton
class DeviceRepository @Inject constructor(
    private val firestore: FirebaseFirestore
) {
    private fun devicesRef(familyId: String) =
        firestore.collection(FirestorePaths.FAMILIES).document(familyId).collection(FirestorePaths.DEVICES)

    fun observeDevices(familyId: String): Flow<List<Device>> = callbackFlow {
        val registration = devicesRef(familyId).addSnapshotListener { snapshot, error ->
            if (error != null) {
                close(error)
                return@addSnapshotListener
            }
            trySend(snapshot?.toObjects(Device::class.java) ?: emptyList())
        }
        awaitClose { registration.remove() }
    }

    suspend fun setDeviceDailyLimit(familyId: String, deviceId: String, minutes: Int?) {
        devicesRef(familyId).document(deviceId).update("dailyLimitMinutes", minutes).await()
    }

    suspend fun setDeviceLabel(familyId: String, deviceId: String, label: String) {
        devicesRef(familyId).document(deviceId).update("label", label).await()
    }

    suspend fun removeDevice(familyId: String, deviceId: String) {
        runCatching { secretRef(familyId, deviceId).delete().await() }
        devicesRef(familyId).document(deviceId).delete().await()
    }

    private fun secretRef(familyId: String, deviceId: String) =
        devicesRef(familyId).document(deviceId)
            .collection(FirestorePaths.DEVICE_SECRETS).document(FirestorePaths.DEVICE_OFFLINE_SECRET_DOC)

    /** Lets the laptop open for [minutes] of use (counted only while it's unlocked). A fresh grant
     *  id each time, so the laptop can tell a new grant from the one it's already spending. */
    suspend fun grantLogin(familyId: String, deviceId: String, minutes: Int) {
        devicesRef(familyId).document(deviceId).update(
            mapOf(
                "loginGrant" to mapOf(
                    "grantId" to UUID.randomUUID().toString(),
                    "minutes" to minutes,
                    "grantedAt" to FieldValue.serverTimestamp()
                ),
                "loginRequest.status" to LoginRequest.STATUS_APPROVED
            )
        ).await()
    }

    suspend fun denyLogin(familyId: String, deviceId: String) {
        devicesRef(familyId).document(deviceId).update("loginRequest.status", LoginRequest.STATUS_DENIED).await()
    }

    /** Ends the running grant now — a zero-minute grant replaces it, so the gate comes straight back. */
    suspend fun endLaptopSession(familyId: String, deviceId: String) = grantLogin(familyId, deviceId, 0)

    suspend fun setLoginGate(familyId: String, deviceId: String, enabled: Boolean) {
        devicesRef(familyId).document(deviceId).update("loginGate", enabled).await()
    }

    /** The shared secret behind offline codes (OfflineCode); null if the laptop hasn't published
     *  one (set up before this feature existed — re-run setup there). */
    suspend fun getOfflineSecret(familyId: String, deviceId: String): ByteArray? {
        val encoded = secretRef(familyId, deviceId).get().await().getString("secret") ?: return null
        return runCatching { Base64.getDecoder().decode(encoded) }.getOrNull()
    }

    suspend fun sendDeviceCommand(familyId: String, deviceId: String, type: CommandType) {
        devicesRef(familyId).document(deviceId).update(
            "pendingCommand",
            PendingCommand(type = type, status = CommandStatus.PENDING)
        ).await()
    }
}
