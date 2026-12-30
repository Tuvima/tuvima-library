package com.tuvima.library.mobile

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters
import com.tuvima.library.core.BoundProfile
import com.tuvima.library.core.ClientRoutes
import com.tuvima.library.core.DownloadRecord
import com.tuvima.library.core.DownloadState
import com.tuvima.library.core.OfflineLogic
import com.tuvima.library.core.OfflineKind
import com.tuvima.library.core.OfflineProgressEntry
import com.tuvima.library.core.OfflineStorageLogic
import com.tuvima.library.core.OfflineSubtitles
import com.tuvima.library.core.PendingReport
import com.tuvima.library.core.ProfileChangedException
import com.tuvima.library.core.ReportKind
import com.tuvima.library.core.SyncGuard
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TuvimaHttpException
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException

/**
 * Downloads one offline copy. It asks the Engine to prepare the variant (once), waits until it is ready, then
 * downloads the file from `/api/v1/playback/{assetId}/offline/{variantId}` with HTTP range requests, so a stopped
 * or interrupted download continues from the bytes already on disk. When the file is complete it is recorded and
 * reported to the Engine's device download list by the sync worker.
 */
class OfflineDownloadWorker(context: Context, parameters: WorkerParameters) : CoroutineWorker(context, parameters) {
    override suspend fun doWork(): Result {
        val assetId = inputData.getString(KEY_ASSET_ID) ?: return Result.failure()
        val profileId = inputData.getString(KEY_PROFILE_ID) ?: return Result.failure()
        val app = applicationContext as TuvimaMobileApplication
        val client = app.client ?: app.savedServer()?.let(app::connect) ?: return Result.failure()
        val store = app.offline.storeFor(profileId)
        val record = store.record(assetId) ?: return Result.success()
        if (record.state == DownloadState.Paused) return Result.success()
        // A download belongs to the person who asked for it; it waits until they are using the phone again.
        val guard = SyncGuard.startFor(profileId, client::profileBinding)
        if (guard == null) {
            store.update(assetId) { it.copy(state = DownloadState.Paused, error = "Switch back to this profile to continue.") }
            return Result.success()
        }
        return try {
            // Bound to this person: a profile switch mid-download stops every further request instead of sending it with
            // the next person's sign-in. What is on disk stays in this person's own store.
            withContext(BoundProfile(guard.binding)) { download(app, client, store, record, guard) }
        } catch (cancelled: CancellationException) {
            // Stopped by Pause, Delete or the system (for example the connection dropped). Keep the partial file.
            val current = store.record(assetId)
            if (current == null) {
                record.filePath?.let { File(it).delete() }
                record.artworkPath?.let { File(it).delete() }
            } else if (current.state == DownloadState.Preparing || current.state == DownloadState.Downloading) {
                store.update(assetId) { it.copy(state = DownloadState.Queued) }
            }
            throw cancelled
        } catch (switched: ProfileChangedException) {
            store.update(assetId) { it.copy(state = DownloadState.Paused, error = "Switch back to this profile to continue.") }
            Result.success()
        } catch (failure: Exception) {
            // The phone's own storage is full: waiting will not help, so say so and keep the partial file for Retry.
            if (failure is IOException && OfflineStorageLogic.isOutOfSpace(failure.message)) {
                return fail(store, assetId, OfflineStorageLogic.NOT_ENOUGH_SPACE)
            }
            val permanent = failure is TuvimaHttpException && failure.statusCode in 400..499 &&
                failure.statusCode != 401 && failure.statusCode != 408 && failure.statusCode != 429
            if (!permanent && runAttemptCount < MAX_ATTEMPTS) {
                store.update(assetId) { it.copy(state = DownloadState.Queued, error = "Waiting to retry: ${userMessage(failure)}") }
                Result.retry()
            } else {
                fail(store, assetId, userMessage(failure))
            }
        }
    }

    private suspend fun download(
        app: TuvimaMobileApplication,
        client: TuvimaClient,
        store: OfflineStore,
        start: DownloadRecord,
        guard: SyncGuard,
    ): Result {
        val assetId = start.assetId
        store.update(assetId) { it.copy(state = DownloadState.Preparing, error = null) }
        if (start.kind == OfflineKind.Book) return downloadBook(app, client, store, start, guard)

        // Keep the artwork on the phone so the list still shows it without a connection.
        val artworkUrl = start.artworkUrl
        if (start.artworkPath == null && artworkUrl != null) {
            val bytes = tryOrNull { client.authenticatedBytes(artworkUrl) }
            if (bytes != null && bytes.isNotEmpty()) {
                val file = store.artworkFile(assetId)
                file.parentFile?.mkdirs()
                file.writeBytes(bytes)
                store.update(assetId) { it.copy(artworkPath = file.absolutePath) }
            }
        }

        var current = store.record(assetId) ?: return Result.success()
        var manifest = client.playbackManifest(assetId, "local")
        var variant = OfflineLogic.chooseReadyVariant(manifest.offlineVariants, current.profileKey, current.variantId)

        if (variant == null && current.variantId != null) {
            // The variant this download was using is no longer ready on the Engine: start over with a new one.
            store.deleteMedia(current)
            current = store.update(assetId) {
                it.copy(variantId = null, filePath = null, bytesDone = 0L, totalBytes = 0L, variantRequested = false)
            } ?: return Result.success()
        }

        if (variant == null) {
            if (!current.variantRequested) {
                client.requestOfflineVariant(assetId, current.profileKey)
                current = store.update(assetId) { it.copy(variantRequested = true) } ?: return Result.success()
            }
            // The Engine prepares the copy in the background. Wait a while here, then let WorkManager come back later.
            for (attempt in 0 until READY_POLLS) {
                delay(READY_POLL_MS)
                manifest = client.playbackManifest(assetId, "local")
                variant = OfflineLogic.chooseReadyVariant(manifest.offlineVariants, current.profileKey, current.variantId)
                if (variant != null) break
            }
        }
        val ready = variant
        if (ready == null) {
            if (manifest.offlineVariants.any { it.status == "ready" && it.profileKey == current.profileKey } &&
                current.profileKey in listOf(OfflineLogic.QUALITY_ORIGINAL, OfflineLogic.QUALITY_LOSSLESS, OfflineLogic.QUALITY_SMALL)) {
                return fail(store, assetId, "This server returned a different format. Update the server or choose Balanced.")
            }
            if (runAttemptCount >= MAX_WAIT_ATTEMPTS) {
                return fail(store, assetId, if (current.profileKey == OfflineLogic.QUALITY_ORIGINAL)
                    "No compatible original is ready. Choose Balanced or FLAC." else "The Engine did not finish preparing the offline copy.")
            }
            store.update(assetId) { it.copy(state = DownloadState.Queued, error = "The Engine is still preparing this copy.") }
            return Result.retry()
        }

        val extension = when (current.profileKey) {
            OfflineLogic.QUALITY_ORIGINAL -> requireNotNull(ready.container)
            OfflineLogic.QUALITY_LOSSLESS -> "flac"
            OfflineLogic.QUALITY_AUDIO, OfflineLogic.QUALITY_SMALL -> "m4a"
            else -> "mp4"
        }
        val file = store.mediaFile(ready.id, extension)
        file.parentFile?.mkdirs()
        val expected = ready.fileSizeBytes ?: 0L
        if (expected > 0L && file.length() > expected) file.delete()
        val onDisk = if (file.isFile) file.length() else 0L

        // The storage cap: what the other downloads hold, plus this one's partial file, plus the bytes still to come.
        val others = store.snapshot().filter { it.assetId != assetId }
        val committed = OfflineLogic.committedBytes(others) + onDisk
        val remaining = if (expected > 0L) (expected - onDisk).coerceAtLeast(0L) else 0L
        if (remaining > 0L && !OfflineLogic.canQueue(committed, app.storageCapBytes(), remaining)) {
            file.delete()
            store.update(assetId) { it.copy(bytesDone = 0L) }
            return fail(store, assetId, "Storage limit reached. Delete a download or raise the limit in Settings.")
        }

        // The phone itself must keep some room free, whatever the storage limit says; the partial file stays for Retry. Downloads of a
        // batch start together, so the check counts what the other moving downloads still have to write, and the claim (this check plus
        // marking this one as moving) is made under one lock so two starting at once cannot both take the same room.
        val stillToCome = if (expected > 0L) (expected - onDisk).coerceAtLeast(0L) else 0L
        val started = app.offline.claimFreeSpace(store, assetId, stillToCome) {
            store.update(assetId) {
                it.copy(
                    state = DownloadState.Downloading,
                    variantId = ready.id,
                    totalBytes = expected,
                    bytesDone = onDisk,
                    expiresAtMs = ready.expiresAtMs,
                    filePath = file.absolutePath,
                    error = null,
                )
            }
        }
        if (!started) {
            store.update(assetId) { it.copy(bytesDone = onDisk, totalBytes = expected) }
            return fail(store, assetId, OfflineStorageLogic.NOT_ENOUGH_SPACE)
        }

        if (expected <= 0L || onDisk < expected) {
            var lastUpdate = 0L
            client.downloadToFile(ClientRoutes.offlineFile(assetId, ready.id), file) { copied, total ->
                val now = System.currentTimeMillis()
                if (now - lastUpdate >= PROGRESS_INTERVAL_MS) {
                    lastUpdate = now
                    store.updateTransient(assetId) {
                        it.copy(bytesDone = copied, totalBytes = total ?: it.totalBytes)
                    }
                }
            }
        }

        val length = file.length()
        if (length == 0L || (expected > 0L && length != expected)) {
            // Cut short: the next attempt continues from these bytes.
            store.update(assetId) { it.copy(state = DownloadState.Queued, bytesDone = length) }
            return Result.retry()
        }

        // Use the same manifest that offered this copy. Keep normalized chapter times, never stream URLs.
        val matches = manifest.assetId.equals(assetId, ignoreCase = true)
        val chapters = if (matches && OfflineLogic.audioChoices.any { it.key == current.profileKey }) {
            manifest.chapters.filter { chapter ->
                chapter.startSeconds.isFinite() && chapter.startSeconds >= 0 &&
                    (chapter.endSeconds?.let { it.isFinite() && it > chapter.startSeconds } ?: true)
            }
        } else emptyList()
        val words = if (matches && OfflineLogic.audioChoices.any { it.key == current.profileKey }) {
            tryOrNull {
                val track = com.tuvima.library.core.LyricsFollow.pickTrack(client.lyricsTracks(assetId))
                track?.let { client.textTrackText(assetId, it.id) }?.takeIf { it.toByteArray().size <= 131072 }
            }
        } else null
        val captions = if (matches && current.profileKey == OfflineLogic.QUALITY_MOBILE) {
            OfflineSubtitles.candidates(manifest.subtitleTracks).mapNotNull { track ->
                val url = track.deliveryUrl ?: return@mapNotNull null
                tryOrNull { client.offlineSubtitle(assetId, url) }?.let { track to it }
            }
        } else emptyList()

        if (!guard.isBound()) throw ProfileChangedException()
        val storedAt = System.currentTimeMillis()
        val done = store.update(assetId) {
            if (it.state != DownloadState.Downloading || it.variantId != ready.id || it.queuedAtMs != start.queuedAtMs) return@update it
            it.copy(
                chapters = chapters,
                lyricsText = words,
                sourceHash = ready.sourceHash,
                deliveryFormat = listOfNotNull(ready.container, ready.audioCodec).distinct().joinToString(" · ").uppercase().ifBlank { null },
                trackGainDb = manifest.trackGainDb.takeIf { matches },
                albumGainDb = manifest.albumGainDb.takeIf { matches },
                subtitles = store.saveSubtitles(it, captions, app.storageCapBytes()),
                state = DownloadState.Complete,
                bytesDone = length,
                totalBytes = length,
                storedAtMs = storedAt,
                expiresAtMs = ready.expiresAtMs,
                filePath = file.absolutePath,
                reportedToServer = false,
                error = null,
            )
        }
        if (done == null) {
            // Deleted while it was finishing.
            file.delete()
            return Result.success()
        }
        if (!done.isComplete || done.queuedAtMs != start.queuedAtMs) return Result.success()
        store.addReport(PendingReport(ReportKind.Store, assetId, ready.id, length, storedAt))

        // Start the file where the Engine says the person left off, when nothing was recorded here yet.
        val server = tryOrNull { client.serverProgress(assetId) }
        if (server != null) {
            store.seedProgress(
                OfflineProgressEntry(
                    assetId = assetId,
                    positionSeconds = server.positionSeconds ?: 0.0,
                    durationSeconds = null,
                    progressPct = server.progressPct,
                    recordedAtMs = server.lastAccessedMs ?: storedAt,
                    pending = false,
                    revision = server.revision,
                ),
            )
        }
        // Keep the title's bookmarks on the phone too, so they read with no connection.
        app.offline.cacheBookmarksOf(client, store, done)
        app.offline.scheduleSync()
        return Result.success()
    }

    private suspend fun downloadBook(
        app: TuvimaMobileApplication, client: TuvimaClient, store: OfflineStore,
        start: DownloadRecord, guard: SyncGuard,
    ): Result {
        val asset = start.assetId
        val device = start.readerDevice ?: throw ProfileChangedException()
        fun checkOwner() {
            if (!guard.isBound() || device != client.currentDeviceId()) throw ProfileChangedException()
        }
        checkOwner()
        val manifest = client.readingManifest(asset)
        val resume = client.readingResume(asset, manifest.hash)
        checkOwner()
        val file = store.mediaFile("read-" + java.util.UUID.fromString(asset), manifest.format)
        val others = store.snapshot().filterNot { it.assetId == asset }
        if (!OfflineLogic.canQueue(OfflineLogic.committedBytes(others), app.storageCapBytes(), manifest.bytes)) {
            return fail(store, asset, "This book would exceed your storage limit.")
        }
        // A partial transfer is resumable only for exactly the same file.
        if (start.sourceHash != manifest.hash || start.readerSha256 != manifest.sha256 || file.length() > manifest.bytes) {
            store.deleteFiles(start)
            if (file.exists() && !file.delete()) throw IOException("Could not replace this download.")
        }
        file.parentFile?.mkdirs()
        val started = app.offline.claimFreeSpace(store, asset, manifest.bytes - file.length()) {
            store.update(asset) {
                it.copy(state = DownloadState.Downloading, totalBytes = manifest.bytes, bytesDone = file.length(),
                    sourceHash = manifest.hash, readerSha256 = manifest.sha256, deliveryFormat = manifest.format, filePath = file.absolutePath)
            }
        }
        if (!started) return fail(store, asset, OfflineStorageLogic.NOT_ENOUGH_SPACE)
        if (store.record(asset)?.state != DownloadState.Downloading) return Result.success()
        try {
            if (file.length() < manifest.bytes) {
                var lastUpdate = 0L
                client.downloadToFile(ClientRoutes.readingFile(asset, manifest.hash), file) { copied, _ ->
                    checkOwner()
                    if (copied > manifest.bytes) throw IOException("The book changed during download.")
                    val now = System.currentTimeMillis()
                    if (now - lastUpdate >= PROGRESS_INTERVAL_MS) {
                        lastUpdate = now
                        store.updateTransient(asset) { it.copy(bytesDone = copied) }
                    }
                }
            }
            if (file.length() != manifest.bytes) throw IOException("Incomplete book download.")
            if (!manifest.verifies(file, ::checkOwner)) {
                if (!file.delete()) return fail(store, asset, "Could not remove an incomplete book. Delete the download and retry.")
                store.update(asset) { it.copy(bytesDone = 0) }
                throw IOException("The downloaded book did not match its edition.")
            }
            try {
                ReadingPublication.open(file)
            } catch (_: Exception) {
                file.delete()
                return fail(store, asset, "This reader supports PDF, numbered CBZ and simple text EPUB files.")
            }
            checkOwner()
            val confirmed = client.readingManifest(asset)
            checkOwner()
            if (confirmed.hash != manifest.hash || confirmed.sha256 != manifest.sha256 ||
                confirmed.bytes != manifest.bytes || confirmed.format != manifest.format) {
                file.delete()
                return fail(store, asset, "This edition changed. Download it again.")
            }
            if (store.record(asset)?.state != DownloadState.Downloading) return Result.success()
            store.reading.seed(ReadingKey(device, asset, manifest.hash, manifest.sha256), resume)
            val now = System.currentTimeMillis()
            store.update(asset) {
                it.copy(title = confirmed.title, subtitle = confirmed.author, state = DownloadState.Complete,
                    bytesDone = manifest.bytes, storedAtMs = now,
                    expiresAtMs = now + java.util.concurrent.TimeUnit.DAYS.toMillis(manifest.days.toLong()))
            }
            return Result.success()
        } finally {
            if (store.record(asset) == null) file.delete()
        }
    }

    private fun fail(store: OfflineStore, assetId: String, message: String): Result {
        store.update(assetId) { it.copy(state = DownloadState.Failed, error = message) }
        return Result.failure()
    }

    companion object {
        const val KEY_ASSET_ID = "asset_id"
        const val KEY_PROFILE_KEY = "profile_key"
        const val KEY_PROFILE_ID = "profile_id"
        private const val MAX_ATTEMPTS = 8
        private const val MAX_WAIT_ATTEMPTS = 20
        private const val READY_POLLS = 45
        private const val READY_POLL_MS = 2_000L
        private const val PROGRESS_INTERVAL_MS = 400L
    }
}

/** Runs [block] and returns null when it fails for any reason except being cancelled. */
internal suspend fun <T> tryOrNull(block: suspend () -> T): T? = try {
    block()
} catch (cancelled: CancellationException) {
    throw cancelled
} catch (failure: Exception) {
    null
}
