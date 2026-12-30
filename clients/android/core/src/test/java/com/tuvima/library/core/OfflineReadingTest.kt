package com.tuvima.library.core

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.Rule
import org.junit.rules.TemporaryFolder

class OfflineReadingTest {
    @get:Rule val tmp = TemporaryFolder()

    @Test fun verifiesCompleteBytesIncludingAnEarlierPartialDownload() {
        val json = JSONObject().put("hash", "edition").put("format", "epub").put("days", 7)
            .put("bytes", 3L).put("title", "Story")
        assertThrows(IllegalArgumentException::class.java) { OfflineReading.manifest(json) }
        val digest = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        for (invalid in listOf(digest.uppercase(), digest.drop(1), "x".repeat(64))) {
            assertThrows(IllegalArgumentException::class.java) { OfflineReading.manifest(json.put("sha256", invalid)) }
        }
        val manifest = OfflineReading.manifest(json.put("sha256", digest))
        val file = tmp.newFile()
        file.writeText("a")
        assertFalse(manifest.verifies(file))
        file.appendText("bc")
        assertTrue(manifest.verifies(file))
        file.writeText("xbc")
        assertFalse(manifest.verifies(file))
    }

    @Test fun offlineStorageTimeoutAndThrottlingAreRetriableAndNeverPurgeTheJournal() {
        for (status in listOf(null, 401, 408, 429, 500, 503)) assertFalse(OfflineReading.lostAccess(status))
        for (status in listOf(403, 404, 410)) assertTrue(OfflineReading.lostAccess(status))
    }

    @Test fun readingUsesTheOriginalFormatAndNeverTheAudiobookRoute() {
        assertTrue(OfflineReading.supported("Book"))
        assertTrue(OfflineReading.supported("comicIssue"))
        assertFalse(OfflineReading.supported("Audiobook"))
        assertFalse(OfflineReading.supported("movie"))
        val json = JSONObject().put("hash", "edition").put("format", "cbz").put("days", 7)
            .put("bytes", 234L).put("title", "Issue 3").put("sha256", "a".repeat(64))
        assertEquals("cbz", OfflineReading.manifest(json).format)
        assertThrows(IllegalArgumentException::class.java) { OfflineReading.manifest(json.put("format", "../pdf")) }
        assertTrue(ClientRoutes.readingFile("asset", "v1&other").endsWith("/offline-reading/asset/file?hash=v1%26other"))
    }

    @Test fun resumeRequiresExactSourceAndReplayBindsRevisionTimeAndLocation() {
        val point = ReadingPoint(cfi = "epubcfi(/6/4!/4/2)")
        val reply = JSONObject().put("content_hash", "a").put("revision", 4).put("extended_properties", point.fields())
        assertEquals(point, OfflineReading.resume(reply, "a").locator)
        assertTrue(OfflineReading.resume(reply.put("progress_pct", 100.0), "a").completed)
        assertNull(OfflineReading.resume(reply, "b").locator)
        assertTrue(OfflineReading.resume(reply, "b").conflict)
        val replay = OfflineReading.replay("a", point, 4, 25.0, 10000, "session")
        assertTrue(replay.getBoolean("offline"))
        assertEquals("a", replay.getString("expected_content_hash"))
        assertEquals(4L, replay.getLong("expected_revision"))
        assertEquals(OfflineLogic.formatIsoUtc(10000), replay.getString("client_timestamp"))
        assertEquals(point, OfflineReading.position(replay.getJSONObject("extended_properties")))
        val note = OfflineReading.note("a", "key", "text", ReadingPoint(4))
        assertEquals("key", note.getString("id"))
        assertEquals(4, note.getInt("page"))
        assertFalse(note.has("cfi"))
    }
}
