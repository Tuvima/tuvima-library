package com.tuvima.library.mobile

import android.util.Log
import com.tuvima.library.core.Chapter
import com.tuvima.library.core.OfflineStorageLogic
import com.tuvima.library.core.OfflineSubtitle
import com.tuvima.library.core.OfflineSubtitles
import com.tuvima.library.core.SubtitleTrack
import com.tuvima.library.core.DownloadRecord
import com.tuvima.library.core.DownloadState
import com.tuvima.library.core.OfflineKind
import com.tuvima.library.core.OfflineLogic
import com.tuvima.library.core.OfflineProgressEntry
import com.tuvima.library.core.OfflineBookmarkLogic
import com.tuvima.library.core.PendingBookmark
import com.tuvima.library.core.PendingReport
import com.tuvima.library.core.ReportKind
import com.tuvima.library.core.ServerProgress
import com.tuvima.library.core.TvBookmark
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.File
import java.io.IOException

private const val LOG_TAG = "OfflineStore"

/**
 * What one person's phone holds for offline use, kept in small JSON files under [root]: the downloads, the progress recorded
 * while playing them, the reports the Engine's device download list has not received yet, the bookmarks added offline that have
 * not been sent, and the bookmarks the Engine listed for each downloaded title.
 * The files live in the app's private no-backup folder. Nothing is ever written to History from here; the
 * position stays available for local resume even after the Engine acknowledges it.
 */
internal class OfflineStore(val root: File) {
    val reading = ReadingJournal(root)
    private val lock = Any()
    private val indexFile = File(root, "index.json")
    private val progressFile = File(root, "progress.json")
    private val reportsFile = File(root, "reports.json")
    private val bookmarksFile = File(root, "bookmarks.json")
    private val bookmarkCacheFile = File(root, "bookmark-cache.json")
    private val recordState = MutableStateFlow(readRecords())
    private var progressEntries: List<OfflineProgressEntry> = readProgress()
    private var reportQueue: List<PendingReport> = readReports()
    private var bookmarkQueue: List<PendingBookmark> = readPendingBookmarks()
    private var bookmarkCache: Map<String, List<TvBookmark>> = readBookmarkCache()

    /** The downloads, observable by the Downloads screen. */
    val records: StateFlow<List<DownloadRecord>> get() = recordState

    fun snapshot(): List<DownloadRecord> = recordState.value

    fun record(assetId: String): DownloadRecord? = recordState.value.firstOrNull { it.assetId == assetId }

    /** The stored variant whose bytes are still present. Only the player can establish that it decodes. */
    fun localMedia(assetId: String, nowMs: Long): DownloadRecord? {
        val held = record(assetId) ?: return null
        if (held.kind != OfflineKind.Variant || !held.isComplete || OfflineLogic.isExpired(held, nowMs)) return null
        return held.takeIf { it.totalBytes > 0 && mediaLength(it) == it.totalBytes }
    }

    private fun mediaLength(record: DownloadRecord): Long {
        val file = File(record.filePath ?: return 0L)
        if (file.parentFile != File(root, "media") || !file.isFile || !file.canRead()) return 0L
        return file.length()
    }

    /** Check once on entering Downloads, off the UI thread. Offer Retry for an incomplete copy.
     * Never change a row replaced while inspecting the file, or treat an expired copy as resumable. */
    fun checkStoredMedia(nowMs: Long) {
        for (held in snapshot()) {
            if (held.kind != OfflineKind.Variant || !held.isComplete || OfflineLogic.isExpired(held, nowMs)) continue
            val length = mediaLength(held)
            if (length > 0 && length == held.totalBytes) continue
            updateTransient(held.assetId) {
                if (it != held) it else it.copy(
                    state = DownloadState.Failed,
                    bytesDone = length.takeIf { bytes -> bytes < held.totalBytes } ?: 0L,
                    error = "The saved file is missing or incomplete.",
                )
            }
        }
    }

    /** The finished local copy of a kept photo (its View item id), or null when this phone has none to read. */
    fun localPhotoPath(itemId: String): String? = OfflineLogic.localPhotoPath(record(itemId)) { File(it).isFile }

    fun upsert(record: DownloadRecord) {
        synchronized(lock) {
            recordState.value = recordState.value.filterNot { it.assetId == record.assetId } + record
            persistRecords()
        }
    }

    /** Changes one record and saves. Returns the new record, or null when it is gone. */
    fun update(assetId: String, transform: (DownloadRecord) -> DownloadRecord): DownloadRecord? = synchronized(lock) {
        val current = recordState.value.firstOrNull { it.assetId == assetId } ?: return@synchronized null
        val next = transform(current)
        recordState.value = recordState.value.map { if (it.assetId == assetId) next else it }
        persistRecords()
        next
    }

    /** Changes one record for the screen only; used for download progress, which is rebuilt from the file on resume. */
    fun updateTransient(assetId: String, transform: (DownloadRecord) -> DownloadRecord) {
        synchronized(lock) {
            val current = recordState.value.firstOrNull { it.assetId == assetId } ?: return
            val next = transform(current)
            recordState.value = recordState.value.map { if (it.assetId == assetId) next else it }
        }
    }

    fun remove(assetId: String): DownloadRecord? = synchronized(lock) {
        val current = recordState.value.firstOrNull { it.assetId == assetId } ?: return@synchronized null
        recordState.value = recordState.value.filterNot { it.assetId == assetId }
        persistRecords()
        current
    }

    // ---- Offline progress ----

    fun progress(): List<OfflineProgressEntry> = synchronized(lock) { progressEntries }

    fun progress(assetId: String): OfflineProgressEntry? =
        synchronized(lock) { progressEntries.firstOrNull { it.assetId == assetId } }

    /** Save a player callback only against the download that supplied the file, even after a profile switch.
     * Returns whether a sync is due. A pause may follow a periodic save at exactly the same position. */
    fun recordPlayback(
        assetId: String,
        filePath: String,
        positionMs: Long,
        durationMs: Long,
        ended: Boolean,
        explicitSeek: Boolean,
        nowMs: Long,
    ): Boolean = synchronized(lock) {
        val held = record(assetId) ?: return false
        if (held.kind != OfflineKind.Variant || !held.isComplete || held.filePath != filePath ||
            OfflineLogic.isExpired(held, nowMs)) return false

        val previous = progress(assetId)
        val duration = durationMs.takeIf { it > 0 }?.let { it / 1000.0 } ?: previous?.durationSeconds
        val position = if (ended && duration != null) duration else positionMs / 1000.0
        // Ignore startup noise, but an intentional seek (even all the way back to zero) is a resume point.
        if (position < 0 || (!explicitSeek && !ended && position < 5.0)) return false
        if (!explicitSeek && previous?.positionSeconds == position) return previous.pending

        val entry = OfflineProgressEntry(
            assetId, position, duration, OfflineLogic.progressPercent(position, duration), nowMs,
            pending = true, revision = 0L,
        )
        progressEntries = OfflineLogic.recordProgress(progressEntries, entry)
        persistProgress()
        true
    }

    /** Keeps a position read from the Engine as the resume point when nothing was recorded here yet. */
    fun seedProgress(entry: OfflineProgressEntry) {
        synchronized(lock) {
            if (progressEntries.any { it.assetId == entry.assetId }) return
            progressEntries = progressEntries + entry
            persistProgress()
        }
    }

    /** A null answer means a permanent refusal. Only acknowledge the exact snapshot sent, never a
     * different seek at the same clock tick. An intervening save can inherit our own successful write's
     * revision, but taking another device's revision would bypass the Engine's later-wins check. */
    fun completeReplay(sent: OfflineProgressEntry, answer: ServerProgress?) {
        synchronized(lock) {
            val current = progress(sent.assetId) ?: return
            if (!current.pending || current.revision != sent.revision) return
            val next = when {
                answer == null -> if (current == sent) sent.copy(pending = false) else return
                OfflineLogic.isServerWon(sent, sent.revision, answer) -> {
                    if (current != sent) return
                    OfflineLogic.adoptServerState(sent, answer, System.currentTimeMillis())
                }
                current == sent -> OfflineLogic.markReplayed(sent, answer)
                answer.lastAccessedMs == sent.recordedAtMs -> current.copy(revision = answer.revision)
                else -> return
            }
            progressEntries = progressEntries.map { if (it.assetId == sent.assetId) next else it }
            persistProgress()
        }
    }

    fun removeProgress(assetId: String) {
        synchronized(lock) {
            progressEntries = progressEntries.filterNot { it.assetId == assetId }
            persistProgress()
        }
    }

    // ---- Reports for the Engine's device download list ----

    fun reports(): List<PendingReport> = synchronized(lock) { reportQueue }

    fun addReport(report: PendingReport) {
        synchronized(lock) {
            reportQueue = OfflineLogic.queueReport(reportQueue, report)
            persistReports()
        }
    }

    fun removeReport(report: PendingReport) {
        synchronized(lock) {
            reportQueue = reportQueue.filterNot { it == report }
            persistReports()
        }
    }

    // ---- Bookmarks of downloaded titles ----

    /** Bookmarks added while offline that the Engine has not received yet. */
    fun pendingBookmarks(): List<PendingBookmark> = synchronized(lock) { bookmarkQueue }

    fun addPendingBookmark(entry: PendingBookmark) {
        synchronized(lock) {
            bookmarkQueue = OfflineBookmarkLogic.queue(bookmarkQueue, entry)
            persistBookmarks()
        }
    }

    fun removePendingBookmark(localId: String) {
        synchronized(lock) {
            bookmarkQueue = bookmarkQueue.filterNot { it.localId == localId }
            persistBookmarks()
        }
    }

    /** The Engine's bookmark list for a work as it was last read (kept when its download finished or after a send), empty when never read. */
    fun cachedBookmarks(workId: String): List<TvBookmark> = synchronized(lock) { bookmarkCache[workId].orEmpty() }

    /** True once the Engine's list for this work has been read (an empty list counts), so a title is not read again and again. */
    fun hasBookmarkCache(workId: String): Boolean = synchronized(lock) { workId in bookmarkCache }

    fun cacheBookmarks(workId: String, bookmarks: List<TvBookmark>) {
        synchronized(lock) {
            bookmarkCache = bookmarkCache + (workId to bookmarks)
            persistBookmarkCache()
        }
    }

    fun forgetBookmarks(workId: String) {
        synchronized(lock) {
            if (workId !in bookmarkCache) return
            bookmarkCache = bookmarkCache - workId
            persistBookmarkCache()
        }
    }

    // ---- Files ----

    fun mediaFile(variantId: String, extension: String): File = File(File(root, "media"), "$variantId.$extension")

    // Slot names are local to this variant. Neither a language nor a delivery address becomes a file name.
    private fun subtitleFile(media: File, slot: Int) = File(media.parentFile, "${media.name}.$slot.vtt")

    /** Called inside update() just before publishing Complete. Optional captions cannot crowd out the media. */
    fun saveSubtitles(
        record: DownloadRecord,
        tracks: List<Pair<SubtitleTrack, ByteArray>>,
        capBytes: Long,
    ): List<OfflineSubtitle> {
        val media = File(record.filePath ?: return emptyList())
        if (media.parentFile != File(root, "media")) return emptyList()
        // A retry can return fewer tracks or none. Leave no unindexed slots from the previous attempt.
        if (media.extension == "mp4") deleteSubtitles(media)
        if (tracks.isEmpty()) return emptyList()
        val others = snapshot().filterNot { it.assetId == record.assetId }
        var committed = OfflineLogic.committedBytes(others) + media.length()
        val reserved = OfflineStorageLogic.stillToCome(others, record.assetId)
        return buildList {
            for ((track, data) in tracks.take(OfflineSubtitles.MAX_TRACKS)) {
                val bytes = data.size.toLong()
                if (!OfflineLogic.canQueue(committed, capBytes, bytes) ||
                    !OfflineStorageLogic.fitsFreeSpace(root.usableSpace, bytes, reserved)) continue
                val file = subtitleFile(media, size)
                try {
                    file.writeBytes(data)
                    add(OfflineSubtitle(track.language, track.displayName, track.isForced, bytes))
                    committed += bytes
                } catch (_: IOException) {
                    file.delete()
                }
            }
        }
    }

    /** Only attach intact sidecars to the file already checked by localMedia. */
    fun localSubtitles(record: DownloadRecord): List<SubtitleTrack> {
        val media = File(record.filePath ?: return emptyList())
        if (media.parentFile != File(root, "media")) return emptyList()
        return record.subtitles.mapIndexedNotNull { slot, track ->
            val file = subtitleFile(media, slot)
            if (!file.isFile || !file.canRead() || file.length() != track.bytes) return@mapIndexedNotNull null
            SubtitleTrack(slot, track.language, "webvtt", track.label, false, track.forced, file.toURI().toString())
        }
    }

    fun artworkFile(assetId: String): File = File(File(root, "art"), "$assetId.img")

    /** Where the 2048 px preview of a kept photo is stored. */
    fun photoFile(itemId: String): File = File(File(root, "photos"), "$itemId.jpg")

    private fun deleteSubtitles(media: File) {
        repeat(OfflineSubtitles.MAX_TRACKS) { slot -> subtitleFile(media, slot).delete() }
    }

    /** Remove the media and its text tracks together, also when replacing the variant. */
    fun deleteMedia(record: DownloadRecord) {
        record.filePath?.let {
            val media = File(it)
            if (media.parentFile == File(root, "media")) deleteSubtitles(media)
            media.delete()
        }
    }

    fun deleteFiles(record: DownloadRecord) {
        deleteMedia(record)
        record.artworkPath?.let { File(it).delete() }
    }

    /** Removes everything this store holds: used when the phone signs out. */
    fun clearAll() {
        synchronized(lock) {
            root.deleteRecursively()
            reading.clear()
            recordState.value = emptyList()
            progressEntries = emptyList()
            reportQueue = emptyList()
            bookmarkQueue = emptyList()
            bookmarkCache = emptyMap()
        }
    }

    // ---- Reading and writing ----

    private fun persistRecords() = writeAtomically(indexFile, JSONArray().also { array ->
        recordState.value.forEach { array.put(recordToJson(it)) }
    }.toString())

    private fun persistProgress() = writeAtomically(progressFile, JSONArray().also { array ->
        progressEntries.forEach { array.put(progressToJson(it)) }
    }.toString())

    private fun persistReports() = writeAtomically(reportsFile, JSONArray().also { array ->
        reportQueue.forEach { array.put(reportToJson(it)) }
    }.toString())

    private fun persistBookmarks() = writeAtomically(bookmarksFile, JSONArray().also { array ->
        bookmarkQueue.forEach { array.put(pendingBookmarkToJson(it)) }
    }.toString())

    private fun persistBookmarkCache() = writeAtomically(bookmarkCacheFile, JSONObject().also { cache ->
        bookmarkCache.forEach { (workId, list) ->
            cache.put(workId, JSONArray().also { array -> list.forEach { array.put(cachedBookmarkToJson(it)) } })
        }
    }.toString())

    private fun writeAtomically(target: File, text: String) {
        root.mkdirs()
        val temporary = File(root, target.name + ".tmp")
        temporary.writeText(text, Charsets.UTF_8)
        if (!temporary.renameTo(target)) {
            target.delete()
            temporary.renameTo(target)
        }
    }

    // A missing or unreadable file reads as empty: the phone then simply holds no downloads it can vouch for, and the
    // Engine's list is the record that matters; the media files stay on disk until a person deletes them.
    private fun readRecords(): List<DownloadRecord> = readArray(indexFile) { json ->
        DownloadRecord(
            assetId = json.getString("asset_id"),
            variantId = json.readString("variant_id"),
            title = json.optString("title"),
            subtitle = json.readString("subtitle"),
            artworkUrl = json.readString("artwork_url"),
            artworkPath = json.readString("artwork_path"),
            entityType = json.optString("entity_type", "work"),
            showId = json.readString("show_id"),
            profileKey = json.optString("profile_key", OfflineLogic.QUALITY_MOBILE),
            state = runCatching { DownloadState.valueOf(json.optString("state")) }.getOrDefault(DownloadState.Failed),
            bytesDone = json.optLong("bytes_done"),
            totalBytes = json.optLong("total_bytes"),
            storedAtMs = json.readLong("stored_at_ms"),
            expiresAtMs = json.readLong("expires_at_ms"),
            filePath = json.readString("file_path"),
            reportedToServer = json.optBoolean("reported"),
            variantRequested = json.optBoolean("variant_requested"),
            error = json.readString("error"),
            queuedAtMs = json.optLong("queued_at_ms"),
            kind = OfflineKind.fromWire(json.readString("kind")),
            workId = json.readString("work_id"),
            trackGainDb = json.optDouble("track_gain").takeIf { it.isFinite() },
            lyricsText = json.readString("lyrics_text"),
            deliveryFormat = json.readString("delivery_format"),
            readerDevice = json.readString("reader_device"),
            readerSha256 = json.readString("reader_sha256"),
            sourceHash = json.readString("source_hash"),
            albumGainDb = json.optDouble("album_gain").takeIf { it.isFinite() },
            chapters = json.optJSONArray("chapters")?.let { list ->
                List(list.length()) { list.optJSONObject(it) }.mapNotNull { row ->
                    val start = row?.readDouble("start") ?: return@mapNotNull null
                    Chapter(row.optInt("index"), row.optString("title"), start, row.readDouble("end"))
                }
            }.orEmpty(),
            subtitles = json.optJSONArray("subtitles")?.let { list ->
                List(minOf(list.length(), OfflineSubtitles.MAX_TRACKS)) { slot ->
                    val row = list.optJSONObject(slot) ?: JSONObject()
                    OfflineSubtitle(row.readString("language"), row.readString("label"), row.optBoolean("forced"), row.optLong("bytes"))
                }
            }.orEmpty(),
        )
    }

    private fun readProgress(): List<OfflineProgressEntry> = readArray(progressFile) { json ->
        OfflineProgressEntry(
            assetId = json.getString("asset_id"),
            positionSeconds = json.optDouble("position_seconds", 0.0),
            durationSeconds = if (json.has("duration_seconds")) json.optDouble("duration_seconds") else null,
            progressPct = json.optDouble("progress_pct", 0.0),
            recordedAtMs = json.optLong("recorded_at_ms"),
            pending = json.optBoolean("pending"),
            revision = json.optLong("revision"),
        )
    }

    private fun readReports(): List<PendingReport> = readArray(reportsFile) { json ->
        PendingReport(
            kind = runCatching { ReportKind.valueOf(json.optString("kind")) }.getOrDefault(ReportKind.Store),
            assetId = json.getString("asset_id"),
            variantId = json.getString("variant_id"),
            storedBytes = json.optLong("stored_bytes"),
            storedAtMs = json.optLong("stored_at_ms"),
            itemKind = OfflineKind.fromWire(json.readString("item_kind")),
        )
    }

    private fun readPendingBookmarks(): List<PendingBookmark> = readArray(bookmarksFile) { json ->
        PendingBookmark(
            localId = json.getString("local_id"),
            workId = json.getString("work_id"),
            assetId = json.getString("asset_id"),
            positionSeconds = json.optDouble("position_seconds", 0.0),
            durationSeconds = json.readDouble("duration_seconds"),
            recordedAtMs = json.optLong("recorded_at_ms"),
            note = json.optString("note", ""),
        )
    }

    // Like the other files: a missing or unreadable cache reads as empty, and the next sync reads the Engine's lists again.
    private fun readBookmarkCache(): Map<String, List<TvBookmark>> {
        if (!bookmarkCacheFile.isFile) return emptyMap()
        return try {
            val all = JSONObject(bookmarkCacheFile.readText(Charsets.UTF_8))
            buildMap {
                all.keys().forEach { workId ->
                    val array = all.optJSONArray(workId) ?: return@forEach
                    put(
                        workId,
                        buildList {
                            for (index in 0 until array.length()) array.optJSONObject(index)?.let { add(cachedBookmarkFromJson(it)) }
                        },
                    )
                }
            }
        } catch (unreadable: JSONException) {
            Log.w(LOG_TAG, "The saved bookmark lists could not be read; the next sync reads them from the Engine again.", unreadable)
            emptyMap()
        } catch (unreadable: IOException) {
            Log.w(LOG_TAG, "The saved bookmark lists could not be read; the next sync reads them from the Engine again.", unreadable)
            emptyMap()
        }
    }

    private fun pendingBookmarkToJson(entry: PendingBookmark): JSONObject = JSONObject()
        .put("local_id", entry.localId)
        .put("work_id", entry.workId)
        .put("asset_id", entry.assetId)
        .put("position_seconds", entry.positionSeconds)
        .putOpt("duration_seconds", entry.durationSeconds)
        .put("recorded_at_ms", entry.recordedAtMs)
        .put("note", entry.note)

    private fun cachedBookmarkToJson(bookmark: TvBookmark): JSONObject = JSONObject()
        .put("id", bookmark.id)
        .put("position_seconds", bookmark.positionSeconds)
        .put("label", bookmark.label)
        .put("note", bookmark.note)
        .put("owner_name", bookmark.ownerName)
        .put("is_yours", bookmark.isYours)
        .put("in_everyone", bookmark.inEveryone)

    // The still frame of a bookmark needs the Engine, so an offline list shows its label and time only.
    private fun cachedBookmarkFromJson(json: JSONObject): TvBookmark = TvBookmark(
        id = json.getString("id"),
        positionSeconds = json.optDouble("position_seconds", 0.0),
        label = json.optString("label"),
        note = json.optString("note"),
        frameUrl = null,
        ownerName = json.optString("owner_name"),
        isYours = json.optBoolean("is_yours"),
        inEveryone = json.optBoolean("in_everyone"),
    )

    private fun <T> readArray(file: File, mapper: (JSONObject) -> T): List<T> {
        if (!file.isFile) return emptyList()
        return runCatching {
            val array = JSONArray(file.readText(Charsets.UTF_8))
            buildList { for (index in 0 until array.length()) array.optJSONObject(index)?.let { add(mapper(it)) } }
        }.getOrDefault(emptyList())
    }

    private fun recordToJson(record: DownloadRecord): JSONObject = JSONObject()
        .put("asset_id", record.assetId)
        .putOpt("variant_id", record.variantId)
        .put("title", record.title)
        .putOpt("subtitle", record.subtitle)
        .putOpt("artwork_url", record.artworkUrl)
        .putOpt("artwork_path", record.artworkPath)
        .put("entity_type", record.entityType)
        .putOpt("show_id", record.showId)
        .put("profile_key", record.profileKey)
        .put("state", record.state.name)
        .put("bytes_done", record.bytesDone)
        .put("total_bytes", record.totalBytes)
        .putOpt("stored_at_ms", record.storedAtMs)
        .putOpt("expires_at_ms", record.expiresAtMs)
        .putOpt("file_path", record.filePath)
        .put("reported", record.reportedToServer)
        .put("variant_requested", record.variantRequested)
        .putOpt("error", record.error)
        .put("queued_at_ms", record.queuedAtMs)
        .put("kind", record.kind.wire)
        .putOpt("work_id", record.workId)
        .put("track_gain", record.trackGainDb)
        .put("album_gain", record.albumGainDb)
        .put("lyrics_text", record.lyricsText)
        .put("delivery_format", record.deliveryFormat)
        .put("reader_device", record.readerDevice)
        .put("reader_sha256", record.readerSha256)
        .put("source_hash", record.sourceHash)
        .put("chapters", JSONArray().also { array ->
            record.chapters.forEach {
                array.put(JSONObject().put("index", it.index).put("title", it.title)
                    .put("start", it.startSeconds).putOpt("end", it.endSeconds))
            }
        })
        .put("subtitles", JSONArray().also { array ->
            record.subtitles.forEach {
                array.put(JSONObject().putOpt("language", it.language).putOpt("label", it.label)
                    .put("forced", it.forced).put("bytes", it.bytes))
            }
        })

    private fun progressToJson(entry: OfflineProgressEntry): JSONObject = JSONObject()
        .put("asset_id", entry.assetId)
        .put("position_seconds", entry.positionSeconds)
        .putOpt("duration_seconds", entry.durationSeconds)
        .put("progress_pct", entry.progressPct)
        .put("recorded_at_ms", entry.recordedAtMs)
        .put("pending", entry.pending)
        .put("revision", entry.revision)

    private fun reportToJson(report: PendingReport): JSONObject = JSONObject()
        .put("kind", report.kind.name)
        .put("asset_id", report.assetId)
        .put("variant_id", report.variantId)
        .put("stored_bytes", report.storedBytes)
        .put("stored_at_ms", report.storedAtMs)
        .put("item_kind", report.itemKind.wire)
}

private fun JSONObject.readString(name: String): String? = if (has(name) && !isNull(name)) getString(name) else null

private fun JSONObject.readDouble(name: String): Double? = if (has(name) && !isNull(name)) getDouble(name) else null

private fun JSONObject.readLong(name: String): Long? = if (has(name) && !isNull(name)) getLong(name) else null
