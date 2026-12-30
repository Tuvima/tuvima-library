package com.tuvima.library.core

import org.json.JSONObject
import java.io.File
import java.security.MessageDigest

data class ReadingManifest(
    val hash: String, val format: String, val bytes: Long, val days: Int, val title: String, val author: String?,
    val sha256: String,
) {
    /** Include any existing prefix after a resumed transfer. The catalogue hash may cover only a sample. */
    fun verifies(file: File, checkOwner: () -> Unit = {}): Boolean {
        if (file.length() != bytes) return false
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { stream ->
            val buffer = ByteArray(64 * 1024)
            while (true) {
                checkOwner()
                val count = stream.read(buffer)
                if (count < 0) break
                digest.update(buffer, 0, count)
            }
        }
        return digest.digest().joinToString("") { "%02x".format(it) } == sha256
    }
}

data class ReadingPoint(val page: Int? = null, val cfi: String? = null) {
    init {
        require((page != null) xor (cfi != null))
        require(page == null || page >= 1)
        require(cfi == null || cfi.startsWith("epubcfi(/") && cfi.endsWith(")") && cfi.length <= 2048)
    }

    fun fields(): JSONObject = JSONObject().apply {
        if (page != null) put("page", page.toString()) else put("cfi", cfi)
    }
}

data class ReadingResume(val revision: Long, val locator: ReadingPoint?, val conflict: Boolean = false,
    val completed: Boolean = false)

object OfflineReading {
    const val PROFILE = "original-reading"
    fun supported(entityType: String) = entityType.lowercase() in setOf("book", "comicissue", "comic")

    // An authorized publication can be temporarily unavailable, e.g. an offline network drive (503).
    fun lostAccess(status: Int?) = status == 403 || status == 404 || status == 410

    fun manifest(json: JSONObject): ReadingManifest {
        val hash = json.getString("hash")
        val format = json.getString("format")
        val bytes = json.getLong("bytes")
        val days = json.getInt("days")
        val digest = json.optString("sha256", "")
        require(digest.matches(Regex("[0-9a-f]{64}")))
        require(hash.isNotBlank() && hash.length <= 256 && format in setOf("epub", "pdf", "cbz") && bytes > 0 && days > 0)
        return ReadingManifest(hash, format, bytes, days, json.getString("title"),
            if (json.isNull("author")) null else json.optString("author").ifBlank { null }, digest)
    }

    fun position(json: JSONObject): ReadingPoint? {
        val cfi = json.optString("cfi", "")
        val page = json.optInt("page", json.optInt("last_page_read", -1))
        return when {
            cfi.startsWith("epubcfi(/") && cfi.endsWith(")") && cfi.length <= 2048 -> ReadingPoint(cfi = cfi)
            page > 0 -> ReadingPoint(page)
            else -> null
        }
    }

    fun resume(json: JSONObject, hash: String): ReadingResume {
        val same = json.optString("content_hash") == hash
        return ReadingResume(json.optLong("revision", 0),
            if (same) json.optJSONObject("extended_properties")?.let(::position) else null,
            !same || json.optBoolean("progress_conflict_pending", false), json.optDouble("progress_pct", 0.0) == 100.0)
    }

    fun replay(hash: String, point: ReadingPoint, revision: Long, percent: Double, time: Long, session: String): JSONObject =
        JSONObject().put("expected_content_hash", hash).put("expected_revision", revision)
            .put("offline", true).put("client_timestamp", OfflineLogic.formatIsoUtc(time))
            .put("progress_pct", percent.coerceIn(0.0, 100.0))
            .put("extended_properties", point.fields().put("media_kind", "reading")
                .put("reader", if (point.page != null) "page" else "foliate").put("reader_session_id", session))

    fun note(hash: String, id: String, text: String, point: ReadingPoint): JSONObject =
        JSONObject().put("hash", hash).put("id", id).put("text", text).apply {
            if (point.page != null) put("page", point.page) else put("cfi", point.cfi)
        }
}
