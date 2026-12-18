package com.tuvima.library.mobile

import com.tuvima.library.core.AudioNow
import com.tuvima.library.core.Chapter
import com.tuvima.library.core.DownloadRecord
import com.tuvima.library.core.DownloadState
import com.tuvima.library.core.NowPlayingLogic
import com.tuvima.library.core.OfflineLogic
import com.tuvima.library.core.OfflineProgressEntry
import com.tuvima.library.core.PendingBookmark
import com.tuvima.library.core.ServerProgress
import com.tuvima.library.core.SleepTimer
import com.tuvima.library.core.SubtitleTrack
import com.tuvima.library.core.TvMediaKind
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

class OfflineStoreTest {
    @get:Rule val files = TemporaryFolder()

    private val sent = OfflineProgressEntry("book", 600.0, 1000.0, 60.0, 100_000L, pending = true, revision = 3)

    // Only the file's presence and length matter here. No decoder or connection is involved.
    private fun download(store: OfflineStore, audio: Boolean = true): DownloadRecord {
        val file = store.mediaFile("variant", if (audio) "m4a" else "mp4")
        file.parentFile!!.mkdirs()
        file.writeBytes(ByteArray(64))
        return DownloadRecord(
            assetId = sent.assetId, variantId = "variant", title = "Fixture", subtitle = null,
            artworkUrl = null, artworkPath = null, entityType = if (audio) "Audiobook" else "Movie",
            showId = null, profileKey = if (audio) OfflineLogic.QUALITY_AUDIO else OfflineLogic.QUALITY_MOBILE,
            state = DownloadState.Complete, bytesDone = file.length(), totalBytes = file.length(),
            storedAtMs = 50_000L, expiresAtMs = null, filePath = file.absolutePath, reportedToServer = true,
            variantRequested = true, error = null, queuedAtMs = 10_000L, workId = "work",
        ).also(store::upsert)
    }

    private fun OfflineStore.save(path: String, position: Long, at: Long, seek: Boolean = false) =
        recordPlayback(sent.assetId, path, position, 1_000_000L, ended = false, explicitSeek = seek, nowMs = at)

    @Test
    fun replayCannotClearARewindRecordedInTheSameMillisecond() {
        val root = files.newFolder()
        val store = OfflineStore(root)
        val path = download(store).filePath!!
        store.seedProgress(sent)
        assertTrue(store.save(path, 2_000L, sent.recordedAtMs, seek = true))
        val answer = ServerProgress(4, 60.0, sent.recordedAtMs, 600.0)
        store.completeReplay(sent, answer)
        store.completeReplay(sent, answer)

        val reopened = OfflineStore(root)
        assertEquals(2_000L, OfflineLogic.resumeStartMs(reopened.progress("book")))
        val rewind = sent.copy(positionSeconds = 2.0, progressPct = 0.2, revision = 4)
        assertEquals(listOf(rewind), OfflineLogic.replayOrder(reopened.progress()))
    }

    @Test
    fun aPendingRecordingMustStillConflictWithANewerActionOnAnotherDevice() {
        val root = files.newFolder()
        val store = OfflineStore(root)
        val path = download(store, audio = false).filePath!!
        store.seedProgress(sent)
        assertTrue(store.save(path, 601_000L, 101_000L))
        val next = store.progress("book")!!
        val otherDevice = ServerProgress(5, 20.0, 102_000L, 200.0)
        store.completeReplay(sent, otherDevice)

        // Copying revision 5 here would bypass the Engine's timestamp check on the next PUT.
        val reopened = OfflineStore(root)
        assertEquals(3L, next.revision)
        assertEquals(listOf(next), OfflineLogic.replayOrder(reopened.progress()))
        reopened.completeReplay(next, otherDevice)
        reopened.completeReplay(sent, ServerProgress(4, 60.0, sent.recordedAtMs, 600.0))
        val resumed = OfflineStore(root)
        assertEquals(200_000L, OfflineLogic.resumeStartMs(resumed.progress("book")))
        assertEquals(5L, resumed.progress("book")!!.revision)
        assertTrue(OfflineLogic.replayOrder(resumed.progress()).isEmpty())
    }

    @Test
    fun interruptedDownloadPlaybackKeepsBookmarksAndAnExplicitRestartOnlyForItsProfile() {
        val root = files.newFolder()
        val store = OfflineStore(root)
        val record = download(store)
        val path = record.filePath!!
        store.seedProgress(sent.copy(pending = false))
        val bookmark = PendingBookmark("local", "work", "book", 600.0, 1000.0, 101_000L)
        store.addPendingBookmark(bookmark)
        assertFalse(store.save(path, 0L, 102_000L))
        assertEquals(600_000L, OfflineLogic.resumeStartMs(OfflineStore(root).progress("book")))
        // Clock moved backwards, then the person explicitly rewound to the beginning while paused.
        assertTrue(store.save(path, 0L, 99_000L, seek = true))
        assertFalse(store.save(path, 0L, 103_000L))
        val reopened = OfflineStore(root)
        assertEquals(record, reopened.localMedia("book", 104_000L))
        assertEquals(listOf(bookmark), reopened.pendingBookmarks())
        assertEquals(sent.copy(positionSeconds = 0.0, progressPct = 0.0, recordedAtMs = 99_000L), reopened.progress("book"))

        val other = OfflineStore(files.newFolder())
        download(other)
        assertFalse(other.save(path, 700_000L, 105_000L, seek = true))
        assertTrue(other.progress().isEmpty())
        assertTrue(other.pendingBookmarks().isEmpty())
    }

    @Test
    fun coldStartRejectsIncompleteExpiredMissingAndTruncatedMedia() {
        val root = files.newFolder()
        val store = OfflineStore(root)
        val movie = download(store, audio = false)
        fun local() = OfflineStore(root).localMedia(movie.assetId, 100_000L)
        assertEquals(movie, local())
        store.upsert(movie.copy(state = DownloadState.Queued))
        assertNull(local())
        store.upsert(movie.copy(expiresAtMs = 100_000L))
        assertNull(local())
        store.upsert(movie)
        val file = File(movie.filePath!!)
        file.writeBytes(ByteArray(8))
        assertNull(local())
        val checked = OfflineStore(root)
        checked.checkStoredMedia(100_000L)
        assertEquals(DownloadState.Failed, checked.record("book")!!.state)
        assertEquals(8L, checked.record("book")!!.bytesDone)
        assertTrue(file.delete())
        assertNull(local())
        val missing = OfflineStore(root)
        missing.checkStoredMedia(100_000L)
        assertEquals(0L, missing.record("book")!!.bytesDone)
    }

    @Test
    fun aRepeatedPauseDoesNotMakeAnOldPositionNewer() {
        val store = OfflineStore(files.newFolder())
        val path = download(store).filePath!!
        store.seedProgress(sent)
        assertTrue(store.save(path, 600_000L, 101_000L))
        assertEquals(sent, store.progress("book"))
        val other = ServerProgress(4, 60.0, sent.recordedAtMs + 1, 600.0)
        store.completeReplay(sent, other)
        assertEquals(other.lastAccessedMs, store.progress("book")!!.recordedAtMs)
        assertFalse(store.save(path, 600_000L, 102_000L))
        assertTrue(OfflineLogic.replayOrder(store.progress()).isEmpty())
    }

    @Test
    fun reopenedBookUsesLocalChaptersForSeekingAndSleep() {
        val root = files.newFolder()
        val store = OfflineStore(root)
        val chapters = listOf(Chapter(0, "One", 0.0, 60.0), Chapter(1, "Two", 60.0, null))
        store.upsert(download(store).copy(chapters = chapters))
        val record = OfflineStore(root).localMedia("book", 101_000L)!!
        assertEquals(chapters, record.chapters)
        val now = AudioNow("book", TvMediaKind.Audiobook, record.title, chapters = record.chapters, isDownload = true)
        assertEquals("Two", NowPlayingLogic.chapterName(now.chapters, 65.0))
        assertEquals(120.0, NowPlayingLogic.seekFromTimeline(now, 0.5, 65.0, 180.0, wholeBook = false), 0.0)
        assertEquals(90.0, NowPlayingLogic.seekFromTimeline(now, 0.5, 65.0, 180.0, wholeBook = true), 0.0)
        assertEquals(SleepTimer.EndOfChapter(2, 180.0),
            NowPlayingLogic.sleepTimerFor("end-of-chapter", 0L, now.chapters, 65.0, 180.0))
    }

    @Test
    fun localVideoCaptionsRespectTheCapAndDisappearWithTheirDownload() {
        val root = files.newFolder()
        val store = OfflineStore(root)
        val movie = download(store, audio = false)
        val track = SubtitleTrack(3, "en", "srt", "English", false, true, "https://engine.invalid/stream/book/subtitles/embedded/3")
        val data = "WEBVTT\n\n00:00:01.000 --> 00:00:02.000\nHello\n".toByteArray()
        val tracks = listOf(track to data)
        val total = movie.bytesDone + data.size
        assertTrue(store.saveSubtitles(movie, tracks, total - 1).isEmpty())
        store.upsert(movie.copy(subtitles = store.saveSubtitles(movie, tracks, total)))
        assertFalse(File(root, "index.json").readText().contains("engine.invalid"))

        val reopened = OfflineStore(root)
        val record = reopened.localMedia("book", 101_000L)!!
        assertEquals(total, OfflineLogic.committedBytes(listOf(record)))
        val saved = reopened.localSubtitles(record).single()
        assertTrue(saved.isForced)
        assertEquals("en", saved.language)
        assertEquals("webvtt", saved.codec)
        val file = File(java.net.URI(saved.deliveryUrl!!))
        assertTrue(file.readBytes().contentEquals(data))
        assertTrue(OfflineStore(files.newFolder()).localSubtitles(record).isEmpty())
        file.writeText("WEBVTT")
        assertTrue(reopened.localSubtitles(record).isEmpty())
        assertEquals(record, reopened.localMedia("book", 101_000L))
        assertTrue(reopened.saveSubtitles(record, emptyList(), total).isEmpty())
        assertFalse(file.exists())
        assertEquals(record.subtitles, reopened.saveSubtitles(record, tracks, total))
        assertTrue(file.exists())
        reopened.deleteFiles(record)
        assertFalse(file.exists())
    }
}
