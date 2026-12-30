package com.tuvima.library.mobile

import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.workDataOf
import com.tuvima.library.core.BatchPlan
import com.tuvima.library.core.BatchStop
import com.tuvima.library.core.DetailChild
import com.tuvima.library.core.DownloadKind
import com.tuvima.library.core.DownloadNetwork
import com.tuvima.library.core.DownloadRecord
import com.tuvima.library.core.DownloadState
import com.tuvima.library.core.LocalBookFiles
import com.tuvima.library.core.OfflineBatchLogic
import com.tuvima.library.core.OfflineBookmarkLogic
import com.tuvima.library.core.OfflineKind
import com.tuvima.library.core.OfflineReading
import com.tuvima.library.core.OfflineLogic
import com.tuvima.library.core.OfflineStorageLogic
import com.tuvima.library.core.PendingBookmark
import com.tuvima.library.core.PendingReport
import com.tuvima.library.core.PhotoCandidate
import com.tuvima.library.core.PhotoKeepPlan
import com.tuvima.library.core.PhotoKeepStop
import com.tuvima.library.core.ReportKind
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TvBookmark
import com.tuvima.library.core.ViewItem
import kotlinx.coroutines.flow.MutableStateFlow
import java.io.File
import java.util.UUID
import java.util.concurrent.TimeUnit

/** What a person asked to download. The title and artwork are kept so the Downloads list reads without the Engine. */
internal data class DownloadRequest(
    val assetId: String,
    val title: String,
    val subtitle: String?,
    val artworkUrl: String?,
    val entityType: String,
    val showId: String?,
    val profileKey: String,
    /** The Engine's work id (the Details page id), so bookmarks of the downloaded title can be read and saved offline. */
    val workId: String? = null,
)

/** What came of asking for a whole season, album or audiobook: what was planned, and whether the phone is paired at all. */
internal data class BatchOutcome(val plan: BatchPlan, val notPaired: Boolean = false)

internal sealed interface EnqueueResult {
    data object Queued : EnqueueResult
    data class AlreadyHeld(val state: DownloadState) : EnqueueResult
    data class OverCap(val committedBytes: Long, val capBytes: Long) : EnqueueResult
    data object NotOffered : EnqueueResult
    data object NotPaired : EnqueueResult

    /** The Engine lists at most 500 entries per device, of any kind. */
    data object ListFull : EnqueueResult
}

/** What came of keeping a whole gallery on the phone. */
internal data class KeepGalleryResult(
    val found: Int,
    val queued: Int,
    val alreadyKept: Int,
    val skippedVideos: Int,
    val stop: PhotoKeepStop,
)

internal data class NextEpisodesResult(
    val found: Int,
    val queued: Int,
    val alreadyHeld: Int,
    val overCap: Boolean,
)

/**
 * The offline downloads of the person using this phone. It owns the queue (WorkManager does the transfers, so they
 * pause, resume with HTTP ranges and survive the app closing), the storage cap, and the reports back to the Engine's
 * device download list. Each person has their own folder, so switching profile never shows or plays another
 * person's downloads. Photos kept on the phone share the same queue list, storage cap and reports (see [keepPhoto] and
 * [keepGallery]). Books use the same queue and cap, with access checked through the reading manifest.
 */
internal class OfflineDownloads(private val app: TuvimaMobileApplication) {
    private val stores = mutableMapOf<String, OfflineStore>()
    private val spaceLock = Any()
    private val workManager: WorkManager get() = WorkManager.getInstance(app)

    /** How many entries the Engine's list showed on the last read, used to plan against the device's limit. Null until read. */
    @Volatile
    internal var knownEngineListCount: Int? = null

    /** Set when the Engine refused to list a kept photo because the device is full; the Downloads screen shows it. */
    internal val limitNotice = MutableStateFlow<String?>(null)

    private fun activeProfileId(): String? = app.client?.currentProfileId()

    /** The store of the person using the phone now. Before pairing it is an empty store of its own. */
    fun store(): OfflineStore = storeFor(activeProfileId() ?: UNPAIRED)

    fun storeFor(profileId: String): OfflineStore = synchronized(stores) {
        stores.getOrPut(profileId) {
            OfflineStore(File(File(app.noBackupFilesDir, "offline"), safeName(profileId)))
        }
    }

    /** Queues a download unless it is already held or the storage cap is reached. */
    fun enqueue(request: DownloadRequest, expectedProfileId: String? = null): EnqueueResult {
        val selectedProfile = if (request.profileKey == OfflineLogic.QUALITY_AUDIO) app.audioDownloadProfile else request.profileKey
        val profileId = activeProfileId() ?: return EnqueueResult.NotPaired
        if (expectedProfileId != null && expectedProfileId != profileId) return EnqueueResult.NotPaired
        val book = selectedProfile == OfflineReading.PROFILE && OfflineReading.supported(request.entityType)
        if (!book && (OfflineLogic.downloadKindFor(request.entityType) == DownloadKind.Excluded ||
                OfflineReading.supported(request.entityType))) return EnqueueResult.NotOffered
        val device = if (book) app.client?.currentDeviceId() ?: return EnqueueResult.NotPaired else null
        val store = storeFor(profileId)
        val now = System.currentTimeMillis()
        synchronized(this) {
            val existing = store.record(request.assetId)
            if (existing != null) {
                if (existing.state != DownloadState.Failed && !OfflineLogic.isExpired(existing, now)) {
                    return EnqueueResult.AlreadyHeld(existing.state)
                }
                // A failed or expired download starts fresh.
                workManager.cancelUniqueWork(workName(profileId, existing.assetId))
                store.remove(existing.assetId)
                store.deleteFiles(existing)
            }
            val committed = OfflineLogic.committedBytes(store.snapshot())
            val cap = app.storageCapBytes()
            if (!OfflineLogic.canQueue(committed, cap)) return EnqueueResult.OverCap(committed, cap)
            store.upsert(
                DownloadRecord(
                    assetId = request.assetId,
                    variantId = null,
                    title = request.title,
                    subtitle = request.subtitle,
                    artworkUrl = request.artworkUrl,
                    artworkPath = null,
                    entityType = request.entityType,
                    showId = request.showId,
                    profileKey = selectedProfile,
                    state = DownloadState.Queued,
                    bytesDone = 0L,
                    totalBytes = 0L,
                    storedAtMs = null,
                    expiresAtMs = null,
                    filePath = null,
                    reportedToServer = false,
                    variantRequested = false,
                    error = null,
                    queuedAtMs = now,
                    workId = request.workId,
                    kind = if (book) OfflineKind.Book else OfflineKind.Variant,
                    readerDevice = device,
                ),
            )
        }
        scheduleDownload(profileId, request.assetId, selectedProfile, ExistingWorkPolicy.REPLACE)
        return EnqueueResult.Queued
    }

    /**
     * Queues the listed files of a Details page (a season or whole show, an album or playlist, every part of an audiobook). Files
     * already held are skipped, and it stops at the storage limit or the Engine's list limit; the files queued one by one go through
     * [enqueue], so each keeps the same rules and its own resumable work. A video asks for the one mobile size, audio for the audio copy.
     */
    fun enqueueBatch(parentTitle: String?, showId: String?, children: List<DetailChild>, expectedProfileId: String? = null): BatchOutcome {
        val profileId = activeProfileId()
        if (profileId == null || (expectedProfileId != null && profileId != expectedProfileId)) {
            return BatchOutcome(BatchPlan(emptyList(), 0, children.size, BatchStop.None), notPaired = true)
        }
        val store = storeFor(profileId)
        val all = children.distinctBy { it.assetId }
        val audiobookParts = all.filter { it.entityType == "audiobook" }
        val plan = synchronized(this) {
            val snapshot = store.snapshot()
            val now = System.currentTimeMillis()
            OfflineBatchLogic.plan(
                children = all,
                held = snapshot.filter { it.state != DownloadState.Failed && !OfflineLogic.isExpired(it, now) }
                    .map { it.assetId }.toSet(),
                committedBytes = OfflineLogic.committedBytes(snapshot),
                capBytes = app.storageCapBytes(),
                listedCount = OfflineLogic.effectiveListedCount(snapshot.size, knownEngineListCount),
                estimateFor = { OfflineStorageLogic.estimateBytes(it.entityType, app.audioDownloadProfile) },
            )
        }
        val started = mutableListOf<DetailChild>()
        var stop = plan.stop
        var held = plan.alreadyHeld
        for (child in plan.toQueue) {
            val name = OfflineBatchLogic.nameFor(parentTitle, child, audiobookParts.indexOf(child).coerceAtLeast(0), audiobookParts.size)
            val result = enqueue(
                DownloadRequest(
                    assetId = child.assetId,
                    title = name.title,
                    subtitle = name.subtitle,
                    artworkUrl = child.artworkUrl,
                    entityType = child.entityType,
                    showId = if (child.entityType == "tvEpisode") child.showId ?: showId else null,
                    profileKey = OfflineLogic.profileKeyFor(OfflineLogic.downloadKindFor(child.entityType)),
                    workId = child.workId,
                ),
                expectedProfileId = profileId,
            )
            when (result) {
                is EnqueueResult.Queued -> started.add(child)
                is EnqueueResult.AlreadyHeld -> held += 1
                is EnqueueResult.OverCap -> {
                    stop = BatchStop.StorageCap
                    break
                }
                is EnqueueResult.ListFull -> {
                    stop = BatchStop.ListFull
                    break
                }
                is EnqueueResult.NotOffered, is EnqueueResult.NotPaired -> Unit
            }
        }
        return BatchOutcome(BatchPlan(started, held, plan.total, stop))
    }

    /**
     * Keeps one photo on the phone (its 2048 px preview, not the original, to save space) unless it is already held or
     * the storage cap or the Engine's list limit is reached. Videos are not kept.
     */
    fun keepPhoto(item: ViewItem): EnqueueResult {
        val profileId = activeProfileId() ?: return EnqueueResult.NotPaired
        if (item.isVideo) return EnqueueResult.NotOffered
        val store = storeFor(profileId)
        val plan = queuePhotos(profileId, listOf(item))
        return when {
            plan.toKeep.isNotEmpty() -> EnqueueResult.Queued
            plan.stop == PhotoKeepStop.ListFull -> EnqueueResult.ListFull
            plan.stop == PhotoKeepStop.StorageCap ->
                EnqueueResult.OverCap(OfflineLogic.committedBytes(store.snapshot()), app.storageCapBytes())
            else -> EnqueueResult.AlreadyHeld(store.record(item.id)?.state ?: DownloadState.Queued)
        }
    }

    /**
     * Keeps every photo of a gallery (newest first, previews only) until the storage cap or the Engine's list limit is
     * reached. The gallery is read a page at a time, so a large gallery is queued as it is read.
     */
    suspend fun keepGallery(client: TuvimaClient, galleryId: String): KeepGalleryResult {
        val profileId = activeProfileId() ?: return KeepGalleryResult(0, 0, 0, 0, PhotoKeepStop.None)
        var found = 0
        var queued = 0
        var alreadyKept = 0
        var skippedVideos = 0
        var stop = PhotoKeepStop.None
        var cursor: String? = null
        var pages = 0
        // Plan against what the Engine lists now, when it can be asked; the phone's own records may be fewer.
        tryOrNull { client.deviceDownloads().size }?.let { knownEngineListCount = it }
        do {
            val page = client.viewGalleryItems(galleryId, cursor, PAGE_SIZE)
            val plan = queuePhotos(profileId, page.items)
            found += page.items.size
            queued += plan.toKeep.size
            alreadyKept += plan.alreadyKept
            skippedVideos += plan.skippedVideos
            stop = plan.stop
            cursor = page.nextCursor
            pages += 1
        } while (stop == PhotoKeepStop.None && page.hasMore && cursor != null && pages < MAX_GALLERY_PAGES)
        return KeepGalleryResult(found, queued, alreadyKept, skippedVideos, stop)
    }

    /**
     * Records the photos the plan chooses as queued (reserving the size one preview is expected to take) and starts the
     * photo worker. A photo whose earlier attempt failed is tried again.
     */
    private fun queuePhotos(profileId: String, items: List<ViewItem>): PhotoKeepPlan {
        val store = storeFor(profileId)
        val now = System.currentTimeMillis()
        return synchronized(this) {
            val snapshot = store.snapshot()
            val held = snapshot.filterNot { it.isPhoto && it.state == DownloadState.Failed }.map { it.assetId }.toSet()
            val plan = OfflineLogic.planPhotoKeep(
                candidates = items.map { PhotoCandidate(it.id, it.isVideo) },
                heldIds = held,
                committedBytes = OfflineLogic.committedBytes(snapshot),
                capBytes = app.storageCapBytes(),
                listedCount = OfflineLogic.effectiveListedCount(snapshot.size, knownEngineListCount),
            )
            plan.toKeep.forEachIndexed { index, itemId ->
                val item = items.first { it.id == itemId }
                store.record(itemId)?.let { store.deleteFiles(it) }
                store.upsert(
                    DownloadRecord(
                        assetId = itemId,
                        variantId = null,
                        title = item.displayTitle(),
                        subtitle = item.capturedAt?.take(DATE_LENGTH),
                        artworkUrl = null,
                        artworkPath = null,
                        entityType = OfflineLogic.PHOTO_ENTITY_TYPE,
                        showId = null,
                        profileKey = OfflineLogic.PHOTO_PROFILE_KEY,
                        state = DownloadState.Queued,
                        bytesDone = 0L,
                        totalBytes = OfflineLogic.PHOTO_ESTIMATE_BYTES,
                        storedAtMs = null,
                        expiresAtMs = null,
                        filePath = null,
                        reportedToServer = false,
                        variantRequested = false,
                        error = null,
                        queuedAtMs = now + index,
                        kind = OfflineKind.Photo,
                    ),
                )
            }
            plan
        }.also { plan ->
            if (plan.toKeep.isNotEmpty()) schedulePhotos(profileId, ExistingWorkPolicy.APPEND_OR_REPLACE)
        }
    }

    /** The active profile's downloaded publications. */
    fun bookFiles(): LocalBookFiles = OfflineBookFiles(store())

    /** Queues the next owned episodes after [afterAssetId] (the Engine decides which, up to three). */
    suspend fun downloadNextEpisodes(
        client: TuvimaClient,
        showId: String,
        afterAssetId: String,
        profileKey: String,
    ): NextEpisodesResult {
        val next = client.nextEpisodes(showId, afterAssetId, 3)
        var queued = 0
        var held = 0
        var overCap = false
        loop@ for (episode in next.episodes) {
            val result = enqueue(
                DownloadRequest(
                    assetId = episode.assetId,
                    title = episode.title.ifBlank { "Episode" },
                    subtitle = OfflineLogic.episodeLabel(episode.seasonNumber, episode.episodeNumber),
                    artworkUrl = episode.stillUrl,
                    entityType = "tvEpisode",
                    showId = showId,
                    profileKey = profileKey,
                    workId = episode.workId,
                ),
            )
            when (result) {
                is EnqueueResult.Queued -> queued += 1
                is EnqueueResult.AlreadyHeld -> held += 1
                is EnqueueResult.OverCap, is EnqueueResult.ListFull -> {
                    overCap = true
                    break@loop
                }
                is EnqueueResult.NotOffered, is EnqueueResult.NotPaired -> Unit
            }
        }
        return NextEpisodesResult(next.episodes.size, queued, held, overCap)
    }

    /** Stops the transfer and keeps the partial file; Resume continues it with an HTTP range request. */
    fun pause(assetId: String) {
        val profileId = activeProfileId() ?: return
        storeFor(profileId).update(assetId) { record ->
            if (record.state == DownloadState.Queued || record.state == DownloadState.Preparing ||
                record.state == DownloadState.Downloading
            ) {
                record.copy(state = DownloadState.Paused, error = null)
            } else {
                record
            }
        }
        workManager.cancelUniqueWork(workName(profileId, assetId))
    }

    fun resume(assetId: String) {
        val profileId = activeProfileId() ?: return
        val store = storeFor(profileId)
        val record = store.record(assetId) ?: return
        if (record.state != DownloadState.Paused && record.state != DownloadState.Failed) return
        store.update(assetId) { it.copy(state = DownloadState.Queued, error = null) }
        if (record.isPhoto) {
            schedulePhotos(profileId, ExistingWorkPolicy.APPEND_OR_REPLACE)
        } else {
            scheduleDownload(profileId, assetId, record.profileKey, ExistingWorkPolicy.REPLACE)
        }
    }

    /** Pauses every title that is waiting or moving; each keeps its partial file. */
    fun pauseAll() {
        store().snapshot()
            .filter { it.state == DownloadState.Queued || it.state == DownloadState.Preparing || it.state == DownloadState.Downloading }
            .forEach { pause(it.assetId) }
    }

    /** Resumes every paused or failed title (a failed one is tried again). */
    fun resumeAll() {
        store().snapshot().filter { it.state == DownloadState.Paused || it.state == DownloadState.Failed }.forEach { resume(it.assetId) }
    }

    /** Removes every download of the person using the phone, finished or not, and tells the Engine's list. */
    fun deleteAll() {
        store().snapshot().forEach { delete(it.assetId) }
    }

    /** Free bytes on the storage downloads are written to, or null when it cannot be read. */
    fun freeBytes(): Long? = app.noBackupFilesDir.usableSpace.takeIf { it > 0L }

    /**
     * Lets a transfer start only if the phone keeps its reserve free after this one and the other moving downloads have written what
     * they still have to. The check and [markMoving] (which makes this one count for the next caller) happen under one lock, so
     * downloads that start together cannot each take the same room. Returns false when there is not enough room.
     */
    fun claimFreeSpace(store: OfflineStore, assetId: String, stillToWriteBytes: Long, markMoving: () -> Unit): Boolean =
        synchronized(spaceLock) {
            val free = freeBytes()
            val others = OfflineStorageLogic.stillToCome(store.snapshot(), assetId)
            if (free != null && !OfflineStorageLogic.fitsFreeSpace(free, stillToWriteBytes, others)) return false
            markMoving()
            true
        }

    /**
     * The Wi-Fi-only choice changed: titles that are queued or moving start their work again so the new connection rule applies
     * (a running transfer stops and continues from the bytes already on disk).
     */
    fun onNetworkChoiceChanged() {
        val profileId = activeProfileId() ?: return
        val unfinished = store().snapshot().filter {
            it.state == DownloadState.Queued || it.state == DownloadState.Preparing || it.state == DownloadState.Downloading
        }
        unfinished.filterNot { it.isPhoto }
            .forEach { scheduleDownload(profileId, it.assetId, it.profileKey, ExistingWorkPolicy.REPLACE) }
        if (unfinished.any { it.isPhoto }) schedulePhotos(profileId, ExistingWorkPolicy.REPLACE)
    }

    // ---- Bookmarks of downloaded titles (read and saved offline, sent by the sync) ----

    /**
     * The bookmarks of a downloaded video or audiobook as the phone can show them with no connection: the Engine's list as it was when
     * the download finished (or last synced), plus any added since while offline.
     */
    fun bookmarksFor(workId: String): List<TvBookmark> {
        val store = store()
        return OfflineBookmarkLogic.forDisplay(store.cachedBookmarks(workId), store.pendingBookmarks(), workId)
    }

    /**
     * Saves a bookmark at [positionSeconds] of a downloaded title while there may be no connection. It waits on the phone and the sync
     * sends it as soon as there is one. Returns false when the file is not a download of this person's, or its kind has no bookmarks.
     */
    fun addBookmarkOffline(assetId: String, positionSeconds: Double, durationSeconds: Double?, note: String = ""): Boolean {
        val store = store()
        val record = store.record(assetId) ?: return false
        val workId = record.workId ?: return false
        if (!record.isComplete || !OfflineBookmarkLogic.keepsBookmarks(record.entityType)) return false
        store.addPendingBookmark(
            PendingBookmark(UUID.randomUUID().toString(), workId, assetId, positionSeconds, durationSeconds, System.currentTimeMillis(), note.trim()),
        )
        scheduleSync()
        return true
    }

    /** Removes a bookmark that was added offline and has not been sent yet. A bookmark the Engine holds is deleted online only. */
    fun removeWaitingBookmark(bookmarkId: String) {
        OfflineBookmarkLogic.localIdOf(bookmarkId)?.let { store().removePendingBookmark(it) }
    }

    /** Reads the Engine's bookmark list for a downloaded title and keeps it on the phone. Best effort: offline it is read at the next sync. */
    internal suspend fun cacheBookmarksOf(client: TuvimaClient, store: OfflineStore, record: DownloadRecord) {
        val workId = record.workId ?: return
        if (!OfflineBookmarkLogic.keepsBookmarks(record.entityType)) return
        tryOrNull { client.bookmarks(workId) }?.let { store.cacheBookmarks(workId, it) }
    }

    /** Deletes the file, forgets the progress kept for it and tells the Engine's list (retried later when offline). */
    fun delete(assetId: String) {
        val profileId = activeProfileId() ?: return
        val store = storeFor(profileId)
        workManager.cancelUniqueWork(workName(profileId, assetId))
        val record = store.remove(assetId) ?: return
        store.deleteFiles(record)
        forgetSyncedReading(store, record)
        store.removeProgress(assetId)
        record.workId?.let { work ->
            // The bookmark list of a title is kept only while a copy of it is on the phone.
            if (store.snapshot().none { it.workId == work }) store.forgetBookmarks(work)
        }
        val variantId = record.variantId
        if (record.isPhoto) {
            // A kept photo is listed under its View item id; a delete the Engine does not know is already done.
            store.addReport(
                PendingReport(ReportKind.Delete, assetId, assetId, 0L, System.currentTimeMillis(), OfflineKind.Photo),
            )
        } else if (variantId != null) {
            store.addReport(PendingReport(ReportKind.Delete, assetId, variantId, 0L, System.currentTimeMillis()))
        }
        scheduleSync()
    }

    /**
     * The Engine refused to list the kept photo [itemId] because this device already lists as many entries as it may (across
     * every person who used it). Its unreported copy is removed, the photos still waiting stop here, and the person is told.
     */
    fun onDeviceLimitReached(store: OfflineStore, itemId: String) {
        val plan = OfflineLogic.planDeviceLimitReached(store.snapshot(), itemId)
        plan.drop?.let { purge(store, it) }
        plan.stop.forEach { waiting ->
            store.update(waiting.assetId) {
                it.copy(state = DownloadState.Failed, error = OfflineLogic.DEVICE_LIMIT_MESSAGE)
            }
        }
        limitNotice.value = OfflineLogic.DEVICE_LIMIT_MESSAGE
    }

    /** Removes a finished download that has expired. The Engine already dropped it, so there is nothing to report. */
    fun purge(store: OfflineStore, record: DownloadRecord) {
        store.remove(record.assetId)
        store.deleteFiles(record)
        forgetSyncedReading(store, record)
    }

    private fun forgetSyncedReading(store: OfflineStore, record: DownloadRecord) {
        if (record.kind != OfflineKind.Book) return
        val key = ReadingKey(record.readerDevice ?: return, record.assetId, record.sourceHash ?: return, record.readerSha256.orEmpty())
        store.reading.update(key) { row ->
            row?.copy(notes = row.notes.filter { it.pending })?.takeIf { it.pending != null || it.notes.isNotEmpty() }
        }
    }

    fun purgeLocallyExpired() {
        val store = store()
        val now = System.currentTimeMillis()
        store.snapshot().filter { OfflineLogic.isExpired(it, now) }.forEach { purge(store, it) }
    }

    /** Starts the work again for downloads a closed app or a restart left half done. Running work is left alone. */
    fun resumeInterrupted() {
        val profileId = activeProfileId() ?: return
        val unfinished = store().snapshot().filter {
            it.state == DownloadState.Queued || it.state == DownloadState.Preparing ||
                it.state == DownloadState.Downloading
        }
        unfinished.filterNot { it.isPhoto }
            .forEach { scheduleDownload(profileId, it.assetId, it.profileKey, ExistingWorkPolicy.KEEP) }
        // Kept photos share one worker that takes them in turn.
        if (unfinished.any { it.isPhoto }) schedulePhotos(profileId, ExistingWorkPolicy.KEEP)
    }

    /** Called when the app opens and when the person switches profile. */
    fun onProfileActivated() {
        purgeLocallyExpired()
        resumeInterrupted()
        scheduleSync()
    }

    /**
     * Reports stores and deletes to the Engine's list, drops downloads the Engine expired, and replays progress
     * recorded offline. It waits for a connection, so calling it while offline simply schedules it.
     */
    fun scheduleSync() {
        val request = OneTimeWorkRequestBuilder<OfflineSyncWorker>()
            // Reports and progress are tiny, so they go out over any connection even when downloads wait for Wi-Fi.
            .setConstraints(anyConnection())
            .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 1L, TimeUnit.MINUTES)
            .addTag(TAG)
            .build()
        workManager.enqueueUniqueWork(SYNC_WORK, ExistingWorkPolicy.REPLACE, request)
    }

    /** Removes every download and every unsent record from this phone; used when it signs out. */
    fun clearAll() {
        workManager.cancelAllWorkByTag(TAG)
        synchronized(stores) {
            stores.values.forEach { it.clearAll() }
            stores.clear()
        }
        File(app.noBackupFilesDir, "offline").deleteRecursively()
    }

    private fun scheduleDownload(profileId: String, assetId: String, profileKey: String, policy: ExistingWorkPolicy) {
        val request = OneTimeWorkRequestBuilder<OfflineDownloadWorker>()
            .setInputData(
                workDataOf(
                    OfflineDownloadWorker.KEY_ASSET_ID to assetId,
                    OfflineDownloadWorker.KEY_PROFILE_KEY to profileKey,
                    OfflineDownloadWorker.KEY_PROFILE_ID to profileId,
                ),
            )
            .setConstraints(connected(app.chargeForAudio && OfflineLogic.audioChoices.any { it.key == profileKey }))
            .setBackoffCriteria(BackoffPolicy.LINEAR, 30L, TimeUnit.SECONDS)
            .addTag(TAG)
            .build()
        workManager.enqueueUniqueWork(workName(profileId, assetId), policy, request)
    }

    private fun schedulePhotos(profileId: String, policy: ExistingWorkPolicy) {
        val request = OneTimeWorkRequestBuilder<OfflinePhotoWorker>()
            .setInputData(workDataOf(OfflinePhotoWorker.KEY_PROFILE_ID to profileId))
            .setConstraints(connected())
            .setBackoffCriteria(BackoffPolicy.LINEAR, 30L, TimeUnit.SECONDS)
            .addTag(TAG)
            .build()
        workManager.enqueueUniqueWork("photos-${safeName(profileId)}", policy, request)
    }

    /** What a transfer waits for: any connection, or only an unmetered one when the person chose Wi-Fi only. */
    private fun connected(charging: Boolean = false): Constraints = Constraints.Builder().setRequiresCharging(charging).setRequiredNetworkType(
        when (OfflineStorageLogic.networkFor(app.wifiOnlyDownloads())) {
            DownloadNetwork.UnmeteredOnly -> NetworkType.UNMETERED
            DownloadNetwork.AnyConnection -> NetworkType.CONNECTED
        },
    ).build()

    private fun anyConnection(): Constraints = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()

    private fun workName(profileId: String, assetId: String): String = "download-${safeName(profileId)}-$assetId"

    private fun safeName(value: String): String = value.filter { it.isLetterOrDigit() || it == '-' }.ifEmpty { "profile" }

    companion object {
        const val TAG = "tuvima-offline"
        const val SYNC_WORK = "tuvima-offline-sync"
        private const val UNPAIRED = "unpaired"
        private const val PAGE_SIZE = 200
        private const val MAX_GALLERY_PAGES = 50
        private const val DATE_LENGTH = 10
    }
}

/** The words shown after a download was asked for. */
internal fun enqueueMessage(result: EnqueueResult): String = when (result) {
    is EnqueueResult.Queued -> "Download started. Track it under Downloads."
    is EnqueueResult.AlreadyHeld -> when (result.state) {
        DownloadState.Complete -> "This is already downloaded."
        else -> "This is already in your downloads."
    }
    is EnqueueResult.OverCap ->
        "Storage limit reached (${OfflineLogic.formatBytes(result.committedBytes)} of " +
            "${OfflineLogic.formatBytes(result.capBytes)}). Delete a download or raise the limit in Settings."
    is EnqueueResult.NotOffered -> "This file cannot be downloaded."
    is EnqueueResult.NotPaired -> "Connect this phone to a server first."
    is EnqueueResult.ListFull -> "This phone already lists as many downloads as the server keeps track of. Delete one first."
}

/** The words shown after a photo was asked to be kept on the phone. */
internal fun photoKeepMessage(result: EnqueueResult): String = when (result) {
    is EnqueueResult.Queued ->
        "Keeping a 2048 px preview of this photo on this phone to save space. Track it under Downloads."
    is EnqueueResult.AlreadyHeld -> "This photo is already kept on this phone."
    is EnqueueResult.NotOffered -> "Only photos can be kept on this phone, not videos."
    is EnqueueResult.OverCap, is EnqueueResult.ListFull, is EnqueueResult.NotPaired -> enqueueMessage(result)
}

internal fun keepGalleryMessage(result: KeepGalleryResult): String {
    val limit = when (result.stop) {
        PhotoKeepStop.StorageCap -> " Stopped at the storage limit; raise it in Settings to keep more."
        PhotoKeepStop.ListFull -> " Stopped because the server tracks no more downloads for this phone."
        PhotoKeepStop.None -> ""
    }
    return when {
        result.found == 0 -> "This gallery has no photos to keep."
        result.queued == 0 && result.stop == PhotoKeepStop.None -> "These photos are already kept on this phone."
        result.queued == 0 -> "No photos were kept." + limit
        else ->
            "Keeping ${result.queued} photo(s) as 2048 px previews to save space. Track them under Downloads.$limit"
    }
}

internal fun nextEpisodesMessage(result: NextEpisodesResult): String = when {
    result.found == 0 -> "There are no more episodes after this one in your library."
    result.overCap && result.queued == 0 -> "Storage limit reached. Delete a download or raise the limit in Settings."
    result.overCap -> "Started ${result.queued} download(s); stopped at the storage limit."
    result.queued == 0 -> "The next episodes are already in your downloads."
    result.queued == 1 -> "Started downloading the next episode."
    else -> "Started downloading the next ${result.queued} episodes."
}
