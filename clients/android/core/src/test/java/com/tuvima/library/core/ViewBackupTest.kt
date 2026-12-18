package com.tuvima.library.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class ViewBackupTest {
    private val filtered = parseBackupAssignment(JSONObject("""
        {
            "device_id":"phone","revision":0,"confirmed":false,
            "profile_id":null,"default_profile_id":null,
            "profiles":[{"profile_id":"alex","display_name":"Alex","requires_pin":true,"is_active":true}]
        }
    """))

    @Test fun onlyTheHouseholdDefaultCanSkipThePickerAndNeverTheConfirmation() {
        assertNull(filtered.choice())
        val sole = filtered.copy(defaultProfileId = "alex")
        assertEquals(BackupProfile("alex", "Alex", true), sole.choice())
        assertFalse(sole.permits("phone", "alex", 0))
        assertNull(sole.copy(profiles = emptyList()).choice())
    }

    @Test fun ownerAndRevisionSurviveBrowsingButCannotMoveToAnotherDeviceOrAssignment() {
        val state = filtered.copy(profileId = "alex", revision = 1, confirmed = true)
        assertTrue(state.permits("phone", "alex", 1))
        assertFalse(state.permits("anotherPhone", "alex", 1))
        assertFalse(state.permits("phone", "sam", 1))
        assertFalse(state.permits("phone", "alex", 0))
        assertFalse(state.copy(confirmed = false).permits("phone", "alex", 1))
        assertFalse(state.copy(profiles = emptyList()).permits("phone", "alex", 1))
        assertFalse(state.copy(profileId = null).permits("phone", "alex", 1))
    }

    @Test fun aCompletedTransferRequiresAReceipt() {
        val json = JSONObject("""{"id":"a","offset":4294967300,"complete":false}""")
        assertEquals(TransferStatus("a", 4294967300L, null), parseTransferStatus(json))
        json.put("complete", true).put("result", JSONObject())
        assertThrows(IllegalStateException::class.java) { parseTransferStatus(json) }
        json.getJSONObject("result").put("item_id", "library-item")
        val digest = "a".repeat(64)
        assertThrows(MissingBackupReceipt::class.java) { parseTransferStatus(json).verifyReceipt(digest) }
        json.put("sha256", digest)
        val completed = parseTransferStatus(json)
        assertEquals("library-item", completed.itemId)
        assertThrows(MissingBackupReceipt::class.java) { completed.verifyReceipt("b".repeat(64)) }
        completed.verifyReceipt(digest)
    }

    @Test fun nativeRoutesUseV1AndEscapeSegments() {
        assertEquals("/api/v1/view/backup", ClientRoutes.VIEW_BACKUP)
        assertEquals("/api/v1/view/backup/progress", ClientRoutes.VIEW_BACKUP_PROGRESS)
        assertEquals("/api/v1/view/transfers/a%2Fb?offset=8", ClientRoutes.viewChunk("a/b", 8))
        assertEquals("/api/v1/view/transfers/a/complete", ClientRoutes.viewComplete("a"))
    }

    @Test fun phoneUploadRequiresBothOptInsAndNeverChangesTvScopes() {
        assertFalse(PhotoScopes.requested("read", true).contains("view.upload"))
        assertFalse(PhotoScopes.requestedForPhone("read", true, false).contains("view.upload"))
        assertFalse(PhotoScopes.requestedForPhone("read", false, true).contains("view.upload"))
        assertTrue(PhotoScopes.requestedForPhone("read", true, true).contains("view.upload"))
    }

    @Test fun progressOnlyIncludesAssignmentAndAggregateCounts() {
        val body = BackupReport(42, 3, 2, 1, "retry").body("alex", 7)
        assertEquals(
            setOf("profile_id", "revision", "verified", "pending", "failed", "skipped", "state"),
            body.keys().asSequence().toSet(),
        )
        assertEquals("alex", body.getString("profile_id"))
        assertEquals(7L, body.getLong("revision"))
        assertEquals(42, body.getInt("verified"))
        assertEquals(3, body.getInt("pending"))
        assertEquals(2, body.getInt("failed"))
        assertEquals(1, body.getInt("skipped"))
        assertEquals("retry", body.getString("state"))
    }

    @Test fun onlyCompanionTransfersIdentifyAPrimaryDigest() {
        val primary = "a".repeat(64)
        val secondary = "b".repeat(64)
        assertFalse(backupOriginalBody("IMG.jpg", 30, primary, "alex", 4, null).has("companion_of"))
        val body = backupOriginalBody("IMG.dng", 55, secondary, "alex", 4, primary)
        assertEquals(primary, body.getString("companion_of"))
        assertEquals(secondary, body.getString("sha256"))
        assertEquals("alex", body.getString("profile_id"))
        assertEquals(4L, body.getLong("revision"))
    }
}
