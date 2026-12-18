package com.tuvima.library.mobile

import com.tuvima.library.core.BackupReport
import org.json.JSONArray

/** One logical photo can have multiple independent, byte-verified receipts. */
internal data class CameraItem(val resources: List<CameraFile>) {
    val primary get() = resources.first()
    // A standalone receipt cannot prove that a companion is attached to this revision of the primary.
    fun receiptKey(file: CameraFile) =
        if (file == primary) file.identity else file.identity + COMPANION_SEPARATOR + primary.identity

    fun outstanding(receipts: Map<String, String>) = resources.filterNot { receiptKey(it) in receipts }
    fun companionOf(file: CameraFile, receipts: Map<String, String>): String? =
        if (file == primary) null else checkNotNull(receipts[primary.identity])
}

internal const val COMPANION_SEPARATOR = '\u001f'

// Pair only unambiguous captures, never files in another folder or with a different capture time.
// If the primary changes, the old companion associations no longer apply.
internal fun cameraItems(files: List<CameraFile>): List<CameraItem> =
    files.groupBy { it.logicalItem }.values.flatMap { group ->
        val still = group.singleOrNull { !it.video && it.name.substringAfterLast('.').lowercase() in photoFormats }
        val others = group.filterNot { it == still }
        val supported = others.all {
            it.name.substringAfterLast('.').lowercase() in (if (it.video) motionFormats else rawFormats)
        }
        if (still != null && supported && others.count { it.video } <= 1 && others.count { !it.video } <= 1) {
            listOf(CameraItem(listOf(still) + others))
        } else group.map { CameraItem(listOf(it)) }
    }

private val photoFormats = setOf("jpg", "jpeg", "heic", "heif", "avif")
private val rawFormats = setOf("dng", "cr2", "cr3", "nef", "arw", "raf")
private val motionFormats = setOf("mov", "mp4")

internal data class BackupIssue(val file: CameraFile, val reason: String)

// Store only MediaStore identity + generation in the private, assignment-bound policy.
// Order survives process death, so Undo always restores the most recent visible dismissal.
internal data class BackupSkips(val order: List<String> = emptyList()) {
    val ids = order.toSet()
    fun skip(file: CameraFile) = if (file.identity in ids) this else BackupSkips(order + file.identity)
    fun restore(visible: Set<String>, all: Boolean): BackupSkips {
        val removed = if (all) visible else setOfNotNull(order.lastOrNull { it in visible })
        return BackupSkips(order.filterNot { it in removed })
    }
    fun encode(): String = JSONArray(order).toString()

    companion object {
        fun decode(value: String?): BackupSkips {
            val array = JSONArray(value ?: "[]")
            return BackupSkips(List(array.length()) { array.getString(it) })
        }
    }
}

internal data class BackupProgress(
    val message: String,
    val total: Int = 0,
    val done: Int = 0,
    val fraction: Float = 0f,
    val issues: List<BackupIssue> = emptyList(),
    val state: String = "idle",
) {
    fun report(skips: BackupSkips): BackupReport {
        val skipped = issues.count { it.file.identity in skips.ids }
        val failed = issues.size - skipped
        return BackupReport(done, total - done - issues.size, failed, skipped,
            if (state == "idle" && failed > 0) "retry" else state)
    }
}

// Only the last twelve completed checks are useful on this screen. No paths, individual
// names or error messages are persisted in history.
internal data class BackupCheck(val time: Long, val verified: Int, val failed: Int, val skipped: Int)

internal data class BackupHistory(val checks: List<BackupCheck> = emptyList()) {
    fun add(time: Long, report: BackupReport) = BackupHistory(
        listOf(BackupCheck(time, report.verified, report.failed, report.skipped)) + checks.take(11),
    )

    fun encode() = JSONArray().apply {
        for (check in checks) put(JSONArray().put(check.time).put(check.verified).put(check.failed).put(check.skipped))
    }.toString()

    companion object {
        fun decode(value: String?): BackupHistory {
            val rows = JSONArray(value ?: "[]")
            return BackupHistory(List(rows.length()) { index ->
                val row = rows.getJSONArray(index)
                BackupCheck(row.getLong(0), row.getInt(1), row.getInt(2), row.getInt(3))
            })
        }
    }
}
