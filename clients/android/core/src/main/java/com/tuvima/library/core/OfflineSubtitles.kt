package com.tuvima.library.core

import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.URI

/** Metadata for one WebVTT file beside the video. Never persist a delivery URL or token. */
data class OfflineSubtitle(val language: String?, val label: String?, val forced: Boolean, val bytes: Long)

object OfflineSubtitles {
    const val MAX_TRACKS = 2
    const val MAX_BYTES = 1024 * 1024

    /** A track without a delivery route (such as a bitmap track) cannot be kept separately. */
    fun candidates(tracks: List<SubtitleTrack>): List<SubtitleTrack> =
        tracks.filterNot { it.deliveryUrl.isNullOrBlank() }
            .sortedByDescending { it.isDefault || it.isForced }
            .distinctBy { it.deliveryUrl }.take(MAX_TRACKS)

    /** Both supported Engine routes normalize text to WebVTT, including embedded SubRip tracks. */
    fun path(assetId: String, url: String, addresses: ServerAddresses): String? {
        if (!addresses.owns(url) || !assetId.matches(Regex("[a-zA-Z0-9-]+"))) return null
        val uri = runCatching { URI(url) }.getOrNull() ?: return null
        if (uri.rawFragment != null) return null
        val base = "/stream/$assetId/subtitles"
        val route = uri.rawPath
        return when {
            route.equals(base, ignoreCase = true) && uri.rawQuery.orEmpty().matches(Regex("language=[A-Za-z0-9_-]+")) ->
                "$route?${uri.rawQuery}"
            route.matches(Regex("$base/embedded/[0-9]+", RegexOption.IGNORE_CASE)) && uri.rawQuery == null -> route
            else -> null
        }
    }

    /** Also bound responses without Content-Length. Never keep HTML error pages or partial files as captions. */
    fun read(input: InputStream, expected: Long): ByteArray? {
        if (expected > MAX_BYTES) return null
        val out = ByteArrayOutputStream()
        val buffer = ByteArray(DEFAULT_BUFFER_SIZE)
        while (true) {
            val count = input.read(buffer)
            if (count < 0) break
            if (out.size() + count > MAX_BYTES) return null
            out.write(buffer, 0, count)
        }
        if (expected >= 0 && expected != out.size().toLong()) return null
        val bytes = out.toByteArray()
        val text = bytes.toString(Charsets.UTF_8).removePrefix("\uFEFF")
        return bytes.takeIf { text.lineSequence().first().trimEnd() == "WEBVTT" && "-->" in text }
    }
}
