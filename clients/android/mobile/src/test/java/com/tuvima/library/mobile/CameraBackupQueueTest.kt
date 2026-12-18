package com.tuvima.library.mobile

import com.tuvima.library.core.BackupReport
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test

class CameraBackupQueueTest {
    private val photo = CameraFile("a", "v1", "Camera", "IMG_021.jpg", 500, 10, false, 9)
    private val raw = photo.copy(uri = "b", name = "IMG_021.DNG", added = 17)
    private val motion = photo.copy(uri = "c", name = "IMG_021.mov", video = true)
    private val digest = "a".repeat(64)

    @Test fun retryUsesVerifiedPrimaryAndOnlySendsTheMissingCompanion() {
        val capture = cameraItems(listOf(motion, raw, photo)).single()
        assertEquals(photo, capture.primary)
        assertNull(capture.companionOf(photo, emptyMap()))
        assertThrows(IllegalStateException::class.java) { capture.companionOf(motion, emptyMap()) }
        val partial = mapOf(photo.identity to digest, capture.receiptKey(motion) to "b".repeat(64))
        assertEquals(listOf(raw), capture.outstanding(partial))
        assertEquals(digest, capture.companionOf(raw, partial))
        assertEquals(digest, capture.companionOf(motion, partial))
        val completed = partial + (capture.receiptKey(raw) to "c".repeat(64))
        assertEquals(emptyList<CameraFile>(), capture.outstanding(completed))
        val edited = raw.copy(version = "v2")
        assertEquals(listOf(edited), cameraItems(listOf(photo, edited, motion)).single().outstanding(completed))
    }

    @Test fun ambiguousPairsAndDifferentSourcesAreNeverCombined() {
        val another = photo.copy(uri = "d", name = "IMG_021.heic")
        assertEquals(3, cameraItems(listOf(photo, another, raw)).size)
        assertEquals(2, cameraItems(listOf(photo, raw.copy(captured = 11))).size)
        assertEquals(2, cameraItems(listOf(photo, raw.copy(folder = "Shared"))).size)
        assertEquals(2, cameraItems(listOf(photo, raw.copy(name = "OTHER.DNG"))).size)
    }

    @Test fun fiftyIssuesCanBeSkippedUndoneAndRestoredWithoutEverBeingCountedAsVerified() {
        val issues = List(50) { BackupIssue(photo.copy(uri = "uri/$it", name = "IMG_$it.jpg"), "Interrupted") }
        val progress = BackupProgress("Review", total = 92, done = 39, issues = issues)
        val skips = issues.fold(BackupSkips()) { skipped, issue -> skipped.skip(issue.file) }
        val resumed = BackupSkips.decode(skips.encode())
        assertEquals(skips, resumed)
        assertEquals(resumed, resumed.skip(issues[0].file))
        assertEquals(BackupReport(39, 3, 0, 50, "idle"), progress.report(resumed))
        val visible = issues.map { it.file.identity }.toSet()
        val undone = resumed.restore(visible, all = false)
        assertFalse(issues.last().file.identity in undone.ids)
        assertEquals(BackupReport(39, 3, 1, 49, "retry"), progress.report(undone))
        val restored = undone.restore(visible, all = true)
        assertEquals(BackupReport(39, 3, 50, 0, "retry"), progress.report(restored))
    }

    @Test fun undoAndRestoreRespectHiddenSourcesAndNewRevisions() {
        val hidden = photo.copy(uri = "different-volume")
        val skipped = BackupSkips().skip(raw).skip(photo).skip(hidden)
        val changed = photo.copy(version = "v2")
        assertFalse(changed.identity in skipped.ids)
        val visible = setOf(raw.identity, photo.identity)
        assertEquals(BackupSkips().skip(raw).skip(hidden), skipped.restore(visible, all = false))
        assertEquals(BackupSkips().skip(hidden), skipped.restore(visible, all = true))
    }

    @Test fun previousStandaloneReceiptsCannotMaskLateArrivingPairsOrChangedAssociations() {
        val item = cameraItems(listOf(photo, raw)).single()
        val standalone = mapOf(photo.identity to digest, raw.identity to "d".repeat(64))
        assertEquals(listOf(raw), item.outstanding(standalone))
        val changed = photo.copy(version = "v2")
        val next = cameraItems(listOf(changed, raw)).single()
        val paired = standalone + (item.receiptKey(raw) to "d".repeat(64))
        assertEquals(listOf(changed, raw), next.outstanding(paired))
    }

    @Test fun recentChecksAreBoundedAndPrivateAcrossRestart() {
        val progress = BackupProgress("check", 3, 2, issues = listOf(BackupIssue(photo, "Private details")))
        val report = progress.report(BackupSkips())
        val recent = (1L..18L).fold(BackupHistory()) { history, time -> history.add(time, report) }
        assertEquals(12, recent.checks.size)
        assertEquals(BackupCheck(18L, 2, 1, 0), recent.checks.first())
        assertEquals(7L, recent.checks.last().time)
        val payload = recent.encode()
        assertFalse(payload.contains(photo.name))
        assertFalse(payload.contains("Private details"))
        assertEquals(recent, BackupHistory.decode(payload))
    }
}
