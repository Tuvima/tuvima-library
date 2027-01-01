package com.tuvima.library.mobile

import com.tuvima.library.core.OfflineReading
import com.tuvima.library.core.ReadingPoint
import com.tuvima.library.core.ReadingResume
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.util.UUID

/** One profile's no-backup directory. A note never shares its acknowledgement with progress. */
internal data class ReadingKey(val device: String, val asset: String, val hash: String, val sha256: String)
internal data class LocalNote(val id: String, val point: ReadingPoint, val text: String, val pending: Boolean)
internal data class ReadingState(
    val key: ReadingKey,
    val revision: Long,
    val locator: ReadingPoint?,
    val pending: JSONObject? = null,
    val review: Boolean = false,
    val notes: List<LocalNote> = emptyList(),
)

internal class ReadingJournal(root: File) {
    private val file = File(root, "reading.json")

    // Read under the same lock as updates so a failed write cannot advance the in-memory queue.
    @Synchronized
    fun all(): List<ReadingState> {
        if (!file.exists()) return emptyList()
        val rows = JSONArray(file.readText())
        return List(rows.length()) { index ->
            val row = rows.getJSONObject(index)
            val notes = row.getJSONArray("notes")
            ReadingState(
                ReadingKey(row.getString("device"), row.getString("asset"), row.getString("hash"), row.optString("sha256", "")),
                row.getLong("revision"), OfflineReading.position(row), row.optJSONObject("pending"),
                row.optBoolean("review"), List(notes.length()) { n ->
                    val note = notes.getJSONObject(n)
                    LocalNote(note.getString("id"), checkNotNull(OfflineReading.position(note)),
                        note.getString("text"), note.getBoolean("pending"))
                },
            )
        }
    }

    fun get(key: ReadingKey): ReadingState? = all().firstOrNull { it.key == key }

    @Synchronized
    fun clear() { file.delete() }

    @Synchronized
    fun update(key: ReadingKey, change: (ReadingState?) -> ReadingState?): ReadingState? {
        val rows = all()
        val next = change(rows.firstOrNull { it.key == key })
        val result = JSONArray()
        for (row in rows.filterNot { it.key == key } + listOfNotNull(next)) {
            val notes = JSONArray()
            for (note in row.notes) {
                notes.put(note.point.fields().put("id", note.id).put("text", note.text).put("pending", note.pending))
            }
            result.put((row.locator?.fields() ?: JSONObject())
                .put("device", row.key.device).put("asset", row.key.asset).put("hash", row.key.hash).put("sha256", row.key.sha256)
                .put("revision", row.revision).put("pending", row.pending).put("review", row.review).put("notes", notes))
        }
        file.parentFile?.mkdirs()
        val temp = File(file.parentFile, "reading.tmp")
        temp.writeText(result.toString())
        Files.move(temp.toPath(), file.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
        return next
    }

    // A sync may finish while a page is open. Do not silently advance
    // the revision that the next local page turn will be based on.
    private val sessions = mutableMapOf<String, ReadingKey>()

    @Synchronized fun opened(session: String, key: ReadingKey) { sessions[session] = key }
    @Synchronized fun closed(session: String) { sessions.remove(session) }

    @Synchronized
    fun refresh(key: ReadingKey, expected: Long, resume: ReadingResume) {
        if (sessions.containsValue(key)) return
        val row = get(key) ?: return
        if (row.pending != null || row.revision != expected || resume.revision < expected) return
        if (resume.conflict) {
            if (!row.review) update(key) { row.copy(review = true) }
            return
        }
        if (resume.revision == expected || resume.locator == null) return
        update(key) { row.copy(revision = resume.revision, locator = resume.locator, review = false) }
    }

    fun seed(key: ReadingKey, resume: ReadingResume) = update(key) { old ->
        if (old?.pending != null || (old?.review == true && resume.revision <= old.revision)) old
        else ReadingState(key, resume.revision, resume.locator, review = resume.conflict, notes = old?.notes.orEmpty())
    }

    fun move(key: ReadingKey, point: ReadingPoint, percent: Double, now: Long, session: String) = update(key) { row ->
        row?.copy(locator = point, pending = OfflineReading.replay(key.hash, point, row.revision, percent, now, session))
    }

    fun save(key: ReadingKey, point: ReadingPoint, text: String) = update(key) { row ->
        require(text.isNotBlank() && text.length <= 4000)
        row?.copy(notes = row.notes + LocalNote(UUID.randomUUID().toString(), point, text, true))
    }

    fun acknowledgeNote(key: ReadingKey, id: String) = update(key) { row ->
        row?.copy(notes = row.notes.map { if (it.id == id) it.copy(pending = false) else it })
    }

    fun acknowledgePosition(key: ReadingKey, sent: JSONObject, answer: ReadingResume) = update(key) { row ->
        if (row == null || row.pending == null) row
        else {
            val unchanged = row.pending.toString() == sent.toString()
            // A delayed retry returns the current server state, even when another device has since moved.
            // Acknowledge the receipt, but never rebase a local move onto that other position.
            val point = OfflineReading.position(sent.getJSONObject("extended_properties"))
            val confirmed = !answer.conflict && sent.getString("expected_content_hash") == key.hash &&
                sent.getLong("expected_revision") == row.revision && answer.revision >= row.revision &&
                point != null && answer.locator == point && answer.completed == (sent.getDouble("progress_pct") == 100.0)
            val revision = if (confirmed) answer.revision else row.revision
            row.copy(revision = revision, review = !confirmed,
                pending = if (unchanged) null else if (!confirmed) row.pending
                    else row.pending.put("expected_revision", revision))
        }
    }
}
