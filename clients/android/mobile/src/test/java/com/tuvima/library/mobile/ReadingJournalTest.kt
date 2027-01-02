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

    @Test fun refreshRespectsOpenSessionsUnsentMovesAndIntentionalRereads() {
        val home = tmp.newFolder()
        val journal = ReadingJournal(home)
        journal.seed(key, ReadingResume(5, ReadingPoint(97)))
        journal.save(key, ReadingPoint(97), "Keep this")
        val reread = ReadingResume(6, ReadingPoint(2))
        journal.opened("one", key)
        journal.refresh(key, 5, reread)
        assertEquals(5L, journal.get(key)!!.revision)
        journal.closed("one")
        journal.refresh(key, 5, reread.copy(conflict = true))
        assertTrue(journal.get(key)!!.review)
        assertEquals(ReadingPoint(97), journal.get(key)!!.locator)
        journal.refresh(key, 5, reread)
        journal.refresh(key, 5, ReadingResume(7, ReadingPoint(88)))
        val refreshed = ReadingJournal(home).get(key)!!
        assertFalse(refreshed.review)
        assertEquals(ReadingPoint(2), refreshed.locator)
        assertTrue(refreshed.notes.single().pending)
        journal.move(key, ReadingPoint(4), 4.0, 123, "two")
        journal.refresh(key, 6, ReadingResume(8, ReadingPoint(72)))
        assertEquals(6L, journal.get(key)!!.revision)
        assertEquals(ReadingPoint(4), journal.get(key)!!.locator)
    }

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

    @Test fun earlierMentionsStopBeforeThisPageAndRespectRewinds() {
        val pages = listOf("Annex", "Ann arrived. Ann sat down.", "ANN returned", "Ann left", "Ann later").mapIndexed { i, s ->
            ReadingPage(ReadingPoint(i + 1), s)
        }
        val hits = earlierMentions(pages, 4, "Ann")
        assertEquals(3, hits.pages)
        assertEquals(listOf(1, 3), hits.examples.map { it.page })
        assertEquals(1, earlierMentions(pages, 2, "Ann").examples.single().page)
        assertEquals(0, earlierMentions(pages, 1, "Ann").pages)
    }

    @Test fun wrappedChaptersKeepNestedReadingPositionsAcrossManyPages() {
        val body = buildString {
            append("<html><head/><body><section><div><p aria-hidden='true'>secret</p>")
            repeat(120) { append("<p>Block $it " + "detail ".repeat(150) + "</p>") }
            append("</div></section></body></html>")
        }
        val pages = epub(body).use { ReadingArchive.pages(it, true) }
        assertEquals(120, pages.size)
        assertFalse(pages.first().text!!.contains("secret"))
        assertEquals("epubcfi(/6/2!/4/2/2/4)", pages.first().point.cfi)
        assertEquals(0, readingPageIndex(pages, ReadingPoint(cfi = "epubcfi(/6/2!/4/2)")))
        val old = LocalNote("old", ReadingPoint(cfi = "epubcfi(/6/2!/4/2)"), "ending", false)
        val inline = LocalNote("inline", ReadingPoint(cfi = "epubcfi(/6/2!/4/2/2/6/1:8)"), "next", true)
        val notes = listOf(old, inline)
        assertEquals(listOf(119, 1), notesThrough(pages, 119, notes).map { it.first })
        assertEquals(inline, notesThrough(pages, 118, notes).single().second)
        assertEquals(0, notesThrough(pages, 0, notes).size)
        assertEquals(119, readingPageIndex(pages, ReadingPoint(cfi = "epubcfi(/6/2[chapter]!/4/2/2/242/1:12)")))
        assertEquals(-1, readingPageIndex(pages, ReadingPoint(cfi = "epubcfi(/6/4!/4/2/2/242/1:12)")))
    }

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
