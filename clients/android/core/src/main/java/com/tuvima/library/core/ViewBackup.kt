package com.tuvima.library.core

import org.json.JSONObject

data class BackupProfile(val profileId: String, val displayName: String, val requiresPin: Boolean)

data class BackupAssignment(
    val deviceId: String,
    val revision: Long,
    val profileId: String?,
    val defaultProfileId: String?,
    val confirmed: Boolean,
    val profiles: List<BackupProfile>,
) {
    // Eligibility and household size are different. Only the server can supply a default.
    fun choice() = profiles.find { it.profileId == (profileId ?: defaultProfileId) }

    fun permits(device: String, owner: String, version: Long) =
        confirmed && deviceId == device && profileId == owner && revision == version && choice() != null
}

internal fun parseBackupAssignment(json: JSONObject) = BackupAssignment(
    json.getString("device_id"),
    json.getLong("revision"),
    json.optionalString("profile_id"),
    json.optionalString("default_profile_id"),
    json.getBoolean("confirmed"),
    json.getJSONArray("profiles").objects {
        BackupProfile(it.getString("profile_id"), it.getString("display_name"), it.getBoolean("requires_pin"))
    },
)

data class TransferStatus(val id: String, val offset: Long, val itemId: String?, val sha256: String? = null) {
    fun verifyReceipt(originalHash: String) {
        if (itemId != null && sha256 != originalHash) throw MissingBackupReceipt()
    }
}

class MissingBackupReceipt : IllegalStateException("Missing Library receipt")

internal fun parseTransferStatus(json: JSONObject): TransferStatus {
    val offset = json.getLong("offset")
    val item = if (json.getBoolean("complete")) {
        json.optJSONObject("result")?.optionalString("item_id")
            ?.takeUnless { it == "00000000-0000-0000-0000-000000000000" }
            ?: throw MissingBackupReceipt()
    } else null
    return TransferStatus(json.getString("id"), offset, item, json.optionalString("sha256"))
}
