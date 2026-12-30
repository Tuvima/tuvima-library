package com.tuvima.library.mobile

import com.tuvima.library.core.ReadingPoint
import com.tuvima.library.core.ReadingResume
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.util.zip.ZipEntry
import java.util.zip.ZipFile
import java.util.zip.ZipOutputStream

class ReadingJournalTest {
    @get:Rule val tmp = TemporaryFolder()
    private val key = ReadingKey("device", "asset", "edition", "a".repeat(64))

    @Test fun delayedReceiptNeverRebasesOfflineMovesOnAnotherDevicesRevision() {
        for (queued in listOf(false, true)) {
            val home = tmp.newFolder()
            val journal = ReadingJournal(home)
            journal.seed(key, ReadingResume(3, ReadingPoint(1)))
            val sent = journal.move(key, ReadingPoint(4), 40.0, 123, "s")!!.pending!!
            if (queued) journal.move(key, ReadingPoint(5), 50.0, 456, "s")
            // The first response was lost. The retry now observes a later position from elsewhere.
            val result = journal.acknowledgePosition(key, sent, ReadingResume(5, ReadingPoint(8)))!!
            assertTrue(result.review)
            assertEquals(3L, result.revision)
            if (!queued) {
                assertNull(result.pending)
                journal.move(key, ReadingPoint(5), 50.0, 456, "s")
            }
            val reopened = ReadingJournal(home).get(key)!!
            assertEquals(ReadingPoint(5), reopened.locator)
            assertEquals(3L, reopened.pending!!.getLong("expected_revision"))
        }
    }

    @Test fun aDifferentCompletionStateOnTheSamePageCannotAdvanceTheReplayBase() {
        val journal = ReadingJournal(tmp.newFolder())
        val page = ReadingPoint(10)
        journal.seed(key, ReadingResume(3, page))
        val sent = journal.move(key, page, 100.0, 123, "s")!!.pending!!
        val result = journal.acknowledgePosition(key, sent, ReadingResume(5, page))!!
        assertTrue(result.review)
        assertEquals(3L, result.revision)
    }

    @Test fun retriesRemainPrivateAndNoteAcksDoNotAdvanceProgress() {
        val home = tmp.newFolder()
        val journal = ReadingJournal(home)
        journal.seed(key, ReadingResume(3, null))
        journal.save(key, ReadingPoint(1), "first")
        journal.move(key, ReadingPoint(2), 10.0, 123, "s")
        val sent = journal.get(key)!!
        val reopened = ReadingJournal(home)
        assertNull(reopened.get(key.copy(hash = "replacement")))
        assertNull(reopened.get(key.copy(sha256 = "b".repeat(64))))
        assertNull(reopened.get(key.copy(device = "other")))
        assertNull(ReadingJournal(tmp.newFolder()).get(key))
        assertEquals(sent.notes, reopened.get(key)!!.notes)
        reopened.save(key, ReadingPoint(2), "second")
        val afterNote = reopened.acknowledgeNote(key, sent.notes.single().id)!!
        assertEquals(listOf(false, true), afterNote.notes.map { it.pending })
        assertEquals(3L, afterNote.pending!!.getLong("expected_revision"))
        reopened.move(key, ReadingPoint(3), 20.0, 456, "s")
        val afterProgress = reopened.acknowledgePosition(key, sent.pending!!, ReadingResume(4, ReadingPoint(2)))!!
        assertEquals(ReadingPoint(3), afterProgress.locator)
        assertEquals(4L, afterProgress.pending!!.getLong("expected_revision"))
        assertEquals(afterNote.notes, afterProgress.notes)
        val conflict = reopened.acknowledgePosition(key, afterProgress.pending, ReadingResume(5, ReadingPoint(8), true))!!
        assertTrue(conflict.review)
        assertEquals(4L, conflict.revision)
        assertEquals(ReadingPoint(3), conflict.locator)
        assertTrue(conflict.notes.last().pending)
        reopened.clear()
        assertTrue(journal.all().isEmpty())
    }

    private fun archive(vararg entries: Pair<String, String>): ZipFile {
        val file = tmp.newFile()
        ZipOutputStream(file.outputStream()).use { zip ->
            for ((name, text) in entries) {
                zip.putNextEntry(ZipEntry(name))
                zip.write(text.toByteArray())
                zip.closeEntry()
            }
        }
        return ZipFile(file)
    }

    @Test fun comicOrderAndSpoilerBoundaryAreExact() {
        val pages = archive("01.jpg" to "data", "02.png" to "data").use { ReadingArchive.pages(it, false) }
        val notes = listOf(LocalNote("1", ReadingPoint(1), "now", true), LocalNote("2", ReadingPoint(2), "later", false))
        assertEquals("now", notesThrough(pages, 0, notes).single().second.text)
        assertEquals(2, notesThrough(pages, 1, notes).size)
        assertThrows(IllegalArgumentException::class.java) {
            archive("02.jpg" to "data", "01.jpg" to "data").use { ReadingArchive.pages(it, false) }
        }
    }

    private fun epub(body: String) = archive(
        "META-INF/container.xml" to """<container><rootfiles><rootfile full-path="OPS/index.opf"/></rootfiles></container>""",
        "OPS/index.opf" to """<package><metadata/><manifest><item id="part" href="text.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="part"/></spine></package>""",
        "OPS/text.xhtml" to body,
    )

    @Test fun epubKeepsExactSpineAndBlockPositionsWithoutLoadingScriptsOrEntities() {
        val pages = epub("<html><head/><body><script>hidden</script><p>One</p><p>Two</p></body></html>")
            .use { ReadingArchive.pages(it, true) }
        assertEquals("One\n\nTwo", pages.single().text)
        assertEquals("epubcfi(/6/2!/4/4)", pages.single().point.cfi)
        assertThrows(IllegalArgumentException::class.java) {
            epub("""<!DOCTYPE html [<!ENTITY x SYSTEM "file:///invalid">]><html><head/><body><p>&x;</p></body></html>""")
                .use { ReadingArchive.pages(it, true) }
        }
        assertThrows(IllegalArgumentException::class.java) {
            epub("oversized").use { ReadingArchive.bounded(it, "OPS/text.xhtml", 4) }
        }
    }
}
