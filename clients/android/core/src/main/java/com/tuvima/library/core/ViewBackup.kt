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

// Device summaries are deliberately closed over counters. File names, source identifiers,
// folder choices and private errors never leave the phone in a progress report.
data class BackupReport(
    val verified: Int,
    val pending: Int,
    val failed: Int,
    val skipped: Int,
    val state: String,
) {
    internal fun body(owner: String, revision: Long): JSONObject = JSONObject()
        .put("profile_id", owner).put("revision", revision)
        .put("verified", verified).put("pending", pending)
        .put("failed", failed).put("skipped", skipped).put("state", state)
}

internal fun backupOriginalBody(
    name: String,
    size: Long,
    digest: String,
    owner: String,
    revision: Long,
    companionOf: String?,
): JSONObject = JSONObject()
    .put("file_name", name).put("total_bytes", size).put("sha256", digest)
    .put("profile_id", owner).put("revision", revision)
    .apply { if (companionOf != null) put("companion_of", companionOf) }
