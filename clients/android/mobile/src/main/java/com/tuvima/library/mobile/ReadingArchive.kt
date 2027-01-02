package com.tuvima.library.mobile

import com.tuvima.library.core.ReadingPoint
import org.w3c.dom.Element
import org.xml.sax.InputSource
import java.io.StringReader
import java.net.URI
import java.util.zip.ZipFile
import javax.xml.parsers.DocumentBuilderFactory

internal data class ReadingPage(
    val point: ReadingPoint, val text: String? = null, val image: String? = null,
    val blocks: List<String> = emptyList(),
)

// Only project a point onto its containing text block in this exact file.
// A parent locator from a previous whole-chapter download opens its first page.
internal fun readingPageIndex(pages: List<ReadingPage>, point: ReadingPoint?): Int {
    val exact = pages.indexOfFirst { it.point == point }
    if (exact >= 0) return exact
    return blockIndex(pages, point, last = false)
}

private fun blockIndex(pages: List<ReadingPage>, point: ReadingPoint?, last: Boolean): Int {
    val cfi = point?.cfi ?: return -1
    if (!cfi.startsWith("epubcfi(") || !cfi.endsWith(")") || ',' in cfi) return -1
    val path = cfi.removePrefix("epubcfi(").dropLast(1).replace(Regex("\\[[^\\]]*]"), "")
    if (!Regex("/6/[0-9]+!/4(?:/[0-9]+)+(?::[0-9]+)?").matches(path)) return -1
    val matches: (ReadingPage) -> Boolean = { page ->
        page.blocks.any { it == path || path.startsWith("$it/") || it.startsWith("$path/") }
    }
    return if (last) pages.indexOfLast(matches) else pages.indexOfFirst(matches)
}

internal fun notesThrough(pages: List<ReadingPage>, index: Int, notes: List<LocalNote>): List<Pair<Int, LocalNote>> {
    if (notes.isEmpty() || index !in pages.indices) return emptyList()
    val positions = pages.mapIndexed { i, page -> page.point to i }.toMap().toMutableMap()
    return notes.mapNotNull { note ->
        // Old whole-section notes can mention the end of the section. Withhold
        // them through the last matching page, even though resume opens the first.
        val at = positions.getOrPut(note.point) { blockIndex(pages, note.point, last = true) }
        if (at in 0..index) at to note else null
    }.sortedByDescending { it.first }
}

internal data class OfflineMention(val page: Int, val excerpt: String)
internal data class OfflineMentions(val pages: Int, val examples: List<OfflineMention>)

// Search strictly earlier pages, with no network lookup and no change to progress.
internal fun earlierMentions(pages: List<ReadingPage>, index: Int, query: String): OfflineMentions {
    val term = query.trim()
    if (term.length !in 2..80 || term.none { it.isLetterOrDigit() } || index !in pages.indices) {
        return OfflineMentions(0, emptyList())
    }
    var first: OfflineMention? = null
    var last: OfflineMention? = null
    var count = 0
    for (i in 0 until index) {
        val text = pages[i].text ?: continue
        var at = text.indexOf(term, ignoreCase = true)
        while (at >= 0) {
            val end = at + term.length
            if (text.getOrNull(at - 1)?.isLetterOrDigit() != true && text.getOrNull(end)?.isLetterOrDigit() != true) {
                val left = (at - 48).coerceAtLeast(0)
                val right = (end + 64).coerceAtMost(text.length)
                val hit = OfflineMention(i, text.substring(left, right).trim())
                if (first == null) first = hit
                last = hit
                count++
                break
            }
            at = text.indexOf(term, at + 1, ignoreCase = true)
        }
    }
    return OfflineMentions(count, listOfNotNull(first, last).distinctBy { it.page })
}

/** Closed subset of archives. No extraction, external resources, script execution, CSS, or guessed page ordering. */
internal object ReadingArchive {
    fun bounded(zip: ZipFile, path: String, limit: Int): ByteArray {
        val entry = requireNotNull(zip.getEntry(path))
        require(entry.size in 1L..limit.toLong())
        val bytes = ByteArray(entry.size.toInt())
        zip.getInputStream(entry).use { stream ->
            var offset = 0
            while (offset < bytes.size) {
                val n = stream.read(bytes, offset, bytes.size - offset)
                require(n > 0)
                offset += n
            }
            require(stream.read() == -1)
        }
        return bytes
    }

    fun pages(zip: ZipFile, epub: Boolean): List<ReadingPage> {
        require(zip.size() in 1..10000)
        val names = zip.entries().asSequence().map { it.name }.toList()
        require(names.distinct().size == names.size)
        if (!epub) {
            val pages = names.filterNot { it.equals("ComicInfo.xml", true) }
            require(pages.isNotEmpty())
            val width = pages.first().substringBefore('.').length
            return pages.mapIndexed { i, name ->
                val number = name.substringBefore('.')
                require(name.substringAfter('.').lowercase() in setOf("jpg", "png") &&
                    number == (i + 1).toString().padStart(width, '0') && number.length == width)
                ReadingPage(ReadingPoint(page = i + 1), image = name)
            }
        }
        var remaining = 8 * 1024 * 1024
        val factory = DocumentBuilderFactory.newInstance().apply {
            isNamespaceAware = true
            isExpandEntityReferences = false
        }
        fun xml(path: String): Element {
            val bytes = bounded(zip, path, minOf(remaining, 1024 * 1024))
            remaining -= bytes.size
            val text = bytes.decodeToString(throwOnInvalidSequence = true).removePrefix("\uFEFF")
                .replace("<!DOCTYPE html>", "")
            require('\u0000' !in text && !text.contains("<!DOCTYPE", true) && !text.contains("<!ENTITY", true))
            val reader = factory.newDocumentBuilder()
            reader.setEntityResolver { _, _ -> error("External references are not supported.") }
            return reader.parse(InputSource(StringReader(text))).documentElement
        }
        val opf = xml("META-INF/container.xml").children().single { it.localName == "rootfiles" }
            .children().first().getAttribute("full-path")
        require(!opf.startsWith("/") && ".." !in opf.split('/'))
        val parts = xml(opf).children()
        val items = parts.single { it.localName == "manifest" }.children()
        val manifest = items.associateBy { it.getAttribute("id") }
        require(items.size == manifest.size && parts[2].localName == "spine")
        val pages = mutableListOf<ReadingPage>()
        val spaces = Regex("\\s+")
        val spine = parts[2].children()
        require(spine.size <= 2000)
        for ((index, item) in spine.withIndex()) {
            require(item.localName == "itemref")
            if (item.getAttribute("linear") == "no") continue
            val entry = requireNotNull(manifest[item.getAttribute("idref")])
            require(entry.getAttribute("media-type") == "application/xhtml+xml")
            val uri = URI("/$opf").resolve(entry.getAttribute("href"))
            require(!uri.isAbsolute && uri.authority == null && uri.fragment == null && uri.query == null &&
                ".." !in uri.path.split('/'))
            val root = xml(uri.path.removePrefix("/"))
            val body = root.children()[1]
            require(body.localName == "body")
            val paths = mutableListOf<String>()
            val buffer = StringBuilder()
            fun flush() {
                if (buffer.isEmpty()) return
                require(pages.size < 10000)
                val cfi = "epubcfi(" + paths.first() + ")"
                pages.add(ReadingPage(ReadingPoint(cfi = cfi), text = buffer.toString(), blocks = paths.toList()))
                paths.clear()
                buffer.clear()
            }
            fun appendBlock(block: Element, path: String, depth: Int) {
                require(depth < 64)
                if (block.suppressed()) return
                if (block.localName in setOf("section", "article", "main", "div", "blockquote")) {
                    val children = block.children()
                    val mixed = generateSequence(block.firstChild) { it.nextSibling }
                        .any { it is org.w3c.dom.Text && it.data.isNotBlank() }
                    if (!mixed && children.isNotEmpty()) {
                        children.forEachIndexed { i, child -> appendBlock(child, "$path/" + (i + 1) * 2, depth + 1) }
                        return
                    }
                }
                val text = block.visibleText().replace(spaces, " ").trim()
                if (text.isEmpty()) return
                if (buffer.length + text.length > 1800) flush()
                if (buffer.isNotEmpty()) buffer.append("\n\n")
                paths.add(path)
                buffer.append(text)
            }
            if (!body.suppressed()) body.children().forEachIndexed { i, child ->
                appendBlock(child, "/6/" + (index + 1) * 2 + "!/4/" + (i + 1) * 2, 0)
            }
            flush()
        }
        require(pages.isNotEmpty())
        return pages
    }

    private fun Element.children(): List<Element> = buildList {
        var child = firstChild
        while (child != null) {
            if (child is Element) add(child)
            child = child.nextSibling
        }
    }

    private fun Element.suppressed() = localName in setOf("script", "style", "svg", "iframe", "object", "template") ||
        hasAttribute("hidden") || getAttribute("aria-hidden").equals("true", true)

    private fun Element.visibleText(): String = buildString {
        fun visit(node: org.w3c.dom.Node, depth: Int) {
            require(depth < 64)
            if (node is Element && node.suppressed()) return
            if (node is org.w3c.dom.Text) append(node.data)
            var child = node.firstChild
            while (child != null) {
                visit(child, depth + 1)
                child = child.nextSibling
            }
            if (node.localName in setOf("p", "div", "br", "li", "h1", "h2", "h3")) append(' ')
        }
        visit(this@visibleText, 0)
    }
}
