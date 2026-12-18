package com.tuvima.library.mobile

import com.tuvima.library.core.TransferStatus
import java.io.ByteArrayOutputStream
import java.io.IOException
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class CameraBackupTest {
    @Test fun overlappingFoldersAndNewOnlyRespectTheBoundaryAndOriginalGeneration() {
        val file = CameraFile("one", "v1", "Camera", "image.jpg", 4, 100, false)
        val raw = file.copy(uri = "two", name = "image.dng")
        val movie = file.copy(uri = "three", name = "film.mp4", video = true)
        val roll = listOf(file, raw, movie, file, file.copy(folder = "Downloads", uri = "four"))
        val sources = CameraSelection(setOf("Camera"), true, 99)
        assertEquals(listOf(file, raw, movie), sources.files(roll))
        assertEquals(2, sources.files(roll).distinctBy { it.logicalItem }.size)
        assertEquals(listOf(file, raw), sources.copy(videos = false).files(roll))
        assertEquals(emptyList<CameraFile>(), sources.copy(since = 100).files(roll))
        assertEquals(emptyList<CameraFile>(), sources.files(listOf(file.copy(captured = 9, added = 120))))
        assertEquals(2, setOf(file.identity, file.copy(version = "v2").identity).size)
    }

    @Test fun resumeUsesTheServerOffsetAfterALostAcknowledgementAndNeverReplaysTheCommit() = runBlocking {
        val original = ByteArray(10_000_000) { it.toByte() }
        val destination = ByteArrayOutputStream()
        var committed = 0
        var acknowledged = 0L
        suspend fun transfer(drop: Boolean) {
            val start = TransferStatus("s", destination.size().toLong(), if (committed == 1) "filed" else null)
            sendOriginal(
                original.inputStream(), original.size.toLong(), start, {},
                append = { offset, bytes ->
                    assertEquals(destination.size().toLong(), offset)
                    require(bytes.size in 1..4194304)
                    destination.write(bytes)
                    if (drop) throw IOException("reply lost")
                    start.copy(offset = destination.size().toLong())
                },
                complete = {
                    committed++
                    start.copy(offset = destination.size().toLong(), itemId = "filed")
                },
                acknowledge = { acknowledged = it.offset },
            )
        }
        try {
            transfer(true)
            error("interruption expected")
        } catch (_: IOException) {
            assertEquals(0L, acknowledged)
            assertEquals(4194304, destination.size())
        }
        transfer(false)
        transfer(false)
        assertArrayEquals(original, destination.toByteArray())
        assertEquals(1, committed)
        assertEquals(original.size.toLong(), acknowledged)
    }

    @Test fun changedSourceOrDestinationPreventsCommit() {
        var calls = 0
        val start = TransferStatus("s", 0, null)
        assertThrows(ChangedOriginal::class.java) {
            runBlocking {
                sendOriginal(
                    byteArrayOf(1).inputStream(), 1, start,
                    verify = { if (++calls == 3) throw ChangedOriginal() },
                    append = { _, _ -> start.copy(offset = 1) },
                    complete = { error("must not commit") },
                    acknowledge = {},
                )
            }
        }
        assertEquals(3, calls)
    }

    @Test fun anUnexpectedOffsetDoesNotAdvanceTheManifest() {
        var offset = -1L
        val start = TransferStatus("s", 0, null)
        assertThrows(IllegalStateException::class.java) {
            runBlocking {
                sendOriginal(
                    byteArrayOf(1).inputStream(), 1, start, {},
                    append = { _, _ -> start.copy(offset = 2) },
                    complete = { error("must not commit") },
                    acknowledge = { offset = it.offset },
                )
            }
        }
        assertEquals(0L, offset)
    }

    @Test fun hashUsesUnmodifiedBytesAndRejectsTruncation() {
        runBlocking {
            val digest = originalDigest("abc".byteInputStream(), 3) {}
            assertEquals("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", digest)
        }
        assertThrows(ChangedOriginal::class.java) {
            runBlocking { originalDigest("ab".byteInputStream(), 3) {} }
        }
    }
}
