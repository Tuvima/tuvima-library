package com.tuvima.library.mobile

import com.tuvima.library.core.OfflineReading
import com.tuvima.library.core.SyncGuard
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TuvimaHttpException
import kotlinx.coroutines.CancellationException

/** Called under BoundProfile. Each replay requires fresh access to the exact source version. */
internal suspend fun syncReading(
    client: TuvimaClient, offline: OfflineDownloads, store: OfflineStore, guard: SyncGuard,
): Boolean {
    val entries = store.reading.all()
    if (entries.isEmpty()) return true
    val device = client.currentDeviceId() ?: return false
    fun active() = guard.isBound() && device == client.currentDeviceId()
    var complete = true
    for (row in entries) {
        val key = row.key
        if (key.device != device) continue
        if (!active()) return false
        fun held() = store.record(key.asset)?.takeIf {
            it.isComplete && it.readerDevice == device && it.sourceHash == key.hash && it.readerSha256.orEmpty() == key.sha256
        }
        val publication = try {
            client.readingManifest(key.asset)
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            if (!active()) return false
            if (OfflineReading.lostAccess((failure as? TuvimaHttpException)?.statusCode)) {
                held()?.let { offline.purge(store, it) }
                store.reading.update(key) { null }
            } else complete = false
            continue
        }
        if (!active()) return false
        if (publication.hash != key.hash || publication.sha256 != key.sha256) {
            // Never move unsent edits onto the replacement edition.
            held()?.let { offline.purge(store, it) }
            continue
        }
        for (note in row.notes.filter { it.pending }) {
            if (!active()) return false
            try {
                client.sendReadingNote(key.asset, OfflineReading.note(key.hash, note.id, note.text, note.point))
                if (!active()) return false
                store.reading.acknowledgeNote(key, note.id)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                complete = false
                break
            }
        }
        if (!active()) return false
        try {
            val sent = row.pending
            if (sent != null) {
                val result = client.replayReading(key.asset, key.hash, sent)
                if (!active()) return false
                store.reading.acknowledgePosition(key, sent, result)
            } else if (held() != null) {
                val resume = client.readingResume(key.asset, key.hash)
                if (!active()) return false
                if (held() != null) store.reading.refresh(key, row.revision, resume)
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            complete = false
        }
        if (held() == null && active()) {
            store.reading.update(key) { current ->
                current?.takeIf { it.pending != null || it.notes.any { n -> n.pending } }
            }
        }
    }
    return complete
}
