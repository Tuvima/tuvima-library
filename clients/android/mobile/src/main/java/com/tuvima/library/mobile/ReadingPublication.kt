package com.tuvima.library.mobile

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.pdf.PdfRenderer
import android.os.ParcelFileDescriptor
import com.tuvima.library.core.ReadingPoint
import java.io.File
import java.util.zip.ZipFile
import kotlin.math.roundToInt

/** Nothing stays open between pages. Render one bounded image at a time. */
internal class ReadingPublication private constructor(private val file: File, val pages: List<ReadingPage>) {
    companion object {
        private const val EDGE = 2048
        fun open(file: File): ReadingPublication {
            val pages = when (file.extension) {
                "epub", "cbz" -> ZipFile(file).use { ReadingArchive.pages(it, file.extension == "epub") }
                "pdf" -> pdf(file) { renderer ->
                    require(renderer.pageCount in 1..10000)
                    List(renderer.pageCount) { ReadingPage(ReadingPoint(it + 1)) }
                }
                else -> error("Unsupported file")
            }
            return ReadingPublication(file, pages)
        }

        private fun <T> pdf(file: File, action: (PdfRenderer) -> T): T =
            ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY).use { descriptor ->
                PdfRenderer(descriptor).use(action)
            }
    }

    fun notesThrough(index: Int, notes: List<LocalNote>) = notesThrough(pages, index, notes)

    fun bitmap(index: Int): Bitmap {
        val name = pages[index].image
        if (name != null) {
            val bytes = ZipFile(file).use { ReadingArchive.bounded(it, name, 16 * 1024 * 1024) }
            val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)
            require(options.outWidth in 1..32768 && options.outHeight in 1..32768)
            options.inJustDecodeBounds = false
            options.inSampleSize = 1
            while (maxOf(options.outWidth, options.outHeight) > EDGE * options.inSampleSize) options.inSampleSize *= 2
            return requireNotNull(BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options))
        }
        return pdf(file) { renderer ->
            renderer.openPage(index).use { page ->
                require(page.width > 0 && page.height > 0)
                val scale = EDGE.toDouble() / maxOf(page.width, page.height)
                Bitmap.createBitmap((page.width * scale).roundToInt().coerceAtLeast(1),
                    (page.height * scale).roundToInt().coerceAtLeast(1), Bitmap.Config.ARGB_8888).apply {
                    eraseColor(Color.WHITE)
                    page.render(this, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                }
            }
        }
    }
}
