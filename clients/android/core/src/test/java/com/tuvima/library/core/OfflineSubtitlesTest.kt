package com.tuvima.library.core

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class OfflineSubtitlesTest {
    @Test
    fun onlyThisAssetsCaptionRoutesOnThePairedServerAreAllowed() {
        val home = "https://engine.invalid"
        val outside = "https://outside.invalid"
        val addresses = ServerAddresses(home, outside)
        val path = "/stream/abc/subtitles"
        fun route(url: String) = OfflineSubtitles.path("abc", url, addresses)
        assertEquals("$path?language=en-US", route("$home$path?language=en-US"))
        assertEquals("$path/embedded/3", route("$outside$path/embedded/3"))
        assertNull(route("$home.example$path/embedded/3"))
        assertNull(route("$home/stream/other/subtitles/embedded/3"))
        assertNull(route("$home$path?language=en&token=invalid"))
        assertNull(route("$home$path/embedded/3?redirect=1"))
        assertNull(route("$home$path/embedded/../3"))
        assertNull(route("$home/stream/abc"))
    }

    @Test
    fun prioritizesDistinctDefaultAndForcedTracksWithDeliveryRoutes() {
        val plain = SubtitleTrack(0, "en", "srt", null, false, false, "english")
        val forced = plain.copy(index = 1, isForced = true, deliveryUrl = "forced")
        val preferred = plain.copy(index = 2, isDefault = true, deliveryUrl = "preferred")
        val bitmap = plain.copy(index = 3, codec = "pgs", isDefault = true, deliveryUrl = null)
        assertEquals(listOf(forced, preferred), OfflineSubtitles.candidates(listOf(plain, bitmap, forced, forced, preferred)))
    }

    @Test
    fun webVttMustBeBoundedAndCompleteEvenWithoutALengthHeader() {
        val bytes = "\uFEFFWEBVTT\r\n\r\n00:00:01.000 --> 00:00:02.000\r\nOne\r\n".toByteArray()
        assertArrayEquals(bytes, OfflineSubtitles.read(bytes.inputStream(), -1L))
        assertNull(OfflineSubtitles.read(bytes.inputStream(), bytes.size + 1L))
        assertNull(OfflineSubtitles.read(bytes.copyOf(OfflineSubtitles.MAX_BYTES + 1).inputStream(), -1L))
        assertNull(OfflineSubtitles.read("WEBVTT\n".byteInputStream(), -1L))
        assertNull(OfflineSubtitles.read("<html>error</html>".byteInputStream(), -1L))
    }
}
