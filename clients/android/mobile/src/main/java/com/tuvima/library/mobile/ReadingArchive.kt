package com.tuvima.library.mobile

import com.tuvima.library.core.ReadingPoint
import org.w3c.dom.Element
import org.xml.sax.InputSource
import java.io.StringReader
import java.net.URI
import java.util.zip.ZipFile
import javax.xml.parsers.DocumentBuilderFactory

internal data class ReadingPage(val point: ReadingPoint, val text: String? = null, val image: String? = null)

internal fun notesThrough(pages: List<ReadingPage>, index: Int, notes: List<LocalNote>): List<Pair<Int, LocalNote>> {
    val seen = pages.take(index + 1).mapIndexed { i, page -> page.point to i }.toMap()
    return notes.mapNotNull { note -> seen[note.point]?.let { it to note } }.sortedByDescending { it.first }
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
            val blocks = body.children()
            var first = -1
            val buffer = StringBuilder()
            fun flush() {
                if (buffer.isEmpty()) return
                require(pages.size < 10000)
                val cfi = "epubcfi(/6/" + (index + 1) * 2 + "!/4/" + (first + 1) * 2 + ")"
                pages.add(ReadingPage(ReadingPoint(cfi = cfi), text = buffer.toString()))
                buffer.clear()
            }
            for ((ordinal, block) in blocks.withIndex()) {
                val text = block.visibleText().replace(spaces, " ").trim()
                if (text.isEmpty()) continue
                if (buffer.length + text.length > 1800) flush()
                if (buffer.isEmpty()) first = ordinal else buffer.append("\n\n")
                buffer.append(text)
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

    private fun Element.visibleText(): String = buildString {
        fun visit(node: org.w3c.dom.Node, depth: Int) {
            require(depth < 64)
            if (node is Element && (node.localName in setOf("script", "style", "svg", "iframe", "object") ||
                    node.hasAttribute("hidden"))) return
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
