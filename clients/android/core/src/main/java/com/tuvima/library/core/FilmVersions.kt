package com.tuvima.library.core

import java.util.Locale

// The smaller copies of a film (spec mobile-versions-of-films) as the phone's Download sheet shows them. The Engine sends codes and numbers
// (`GET /films/{workId}/versions`, snake_case); the sentences are made here, with the same words as the Dashboard's "..." menu row, so a
// state reads the same on a phone, a tablet and the browser (acceptance A6). Pure Kotlin, checked by plain JVM unit tests.

/** One version of a film: [label] is "mobile" or "high"; [state] is "waiting", "preparing", "ready", "failed" or "removed". */
data class FilmVersion(
    val id: String,
    val label: String,
    val state: String,
    val sizeBytes: Long,
    val progressPct: Int,
    /** What the copy holds, in the Engine's words: picture, sound and subtitles. Any may be missing until the copy is made. */
    val picture: String?,
    val audio: String?,
    val subtitles: String?,
    val audioLanguage: String?,
    val lastUsedAtMs: Long?,
    val keepForGood: Boolean,
    val removedOnPurpose: Boolean,
    val lastError: String?,
)

/** A film's versions, Mobile first. [readOnlyReason] is set when none is made because of where the film lives ("folder is read-only"). */
data class FilmVersions(
    val workId: String,
    val assetId: String?,
    val versions: List<FilmVersion>,
    val readOnlyReason: String?,
)

/**
 * What the Engine knows about the queue as a whole, which a film's own answer does not carry. Each part is optional: without it the
 * sheet words the state from the film's own versions alone.
 */
data class FilmQueueNotes(
    val paused: Boolean = false,
    val storageFull: Boolean = false,
    /** True while this computer's speed is being measured ("Checking this computer"). */
    val measuring: Boolean = false,
    /** About how many minutes the film still needs while it is being prepared. */
    val estimateMinutes: Int? = null,
)

/** One line of the version list the sheet shows when a film has more than one version. */
data class FilmVersionRow(val label: String, val name: String, val detail: String)

/** What the film page's Download sheet draws. */
data class FilmDownloadSheet(
    /** "Ready to download · 0.7 GB", "Preparing · about 40 minutes", "Queued for tonight" and the other states; empty when nothing is known. */
    val stateText: String,
    /** What the copy holds ("One English stereo track · subtitles"); null when the Engine has not said yet. */
    val holdsText: String?,
    /** The versions that exist with their sizes; empty unless the film has more than one. */
    val versions: List<FilmVersionRow>,
)

object FilmVersionWords {
    const val LABEL_MOBILE = "mobile"
    const val LABEL_HIGH = "high"

    const val STATE_WAITING = "waiting"
    const val STATE_PREPARING = "preparing"
    const val STATE_READY = "ready"
    const val STATE_FAILED = "failed"
    const val STATE_REMOVED = "removed"

    private const val GB = 1024.0 * 1024.0 * 1024.0

    /** True for a film's own page (not an episode): the one place the Download sheet and its versions apply. Episodes, music and audiobooks download as before. */
    fun isFilmEntity(entityType: String): Boolean {
        val type = entityType.lowercase(Locale.ROOT)
        return "movie" in type && "episode" !in type
    }

    fun mobile(film: FilmVersions): FilmVersion? = film.versions.firstOrNull { it.label.equals(LABEL_MOBILE, ignoreCase = true) }

    /** The versions that exist: a removed one is not listed. */
    fun existing(film: FilmVersions): List<FilmVersion> = film.versions.filter { it.state != STATE_REMOVED }

    /** A copy's size as the Dashboard writes it: "0.7 GB" (one decimal from about 100 MB up), smaller sizes in MB or KB; null when there is none. */
    fun sizeText(bytes: Long): String? = when {
        bytes <= 0L -> null
        bytes >= GB / 10 -> String.format(Locale.ROOT, "%.1f GB", bytes / GB)
        else -> OfflineLogic.formatBytes(bytes)
    }

    /** "about 40 minutes" or "about 3 hours"; null when the Engine gave no estimate. */
    fun estimateText(minutes: Int?): String? = when {
        minutes == null || minutes <= 0 -> null
        minutes < 90 -> "about $minutes minutes"
        else -> "about ${Math.round(minutes / 60.0)} hours"
    }

    /** The state line of a film's Mobile version, in the Dashboard's words; empty when the film's versions are not known. */
    fun stateText(film: FilmVersions?, notes: FilmQueueNotes = FilmQueueNotes()): String {
        if (film == null) return ""
        film.readOnlyReason?.takeIf { it.isNotBlank() }?.let { return "Not available · $it" }
        val copy = mobile(film) ?: return "Not made yet"
        return when (copy.state) {
            STATE_READY -> sizeText(copy.sizeBytes)?.let { "Ready to download · $it" } ?: "Ready to download"
            STATE_PREPARING -> "Preparing · " + (estimateText(notes.estimateMinutes) ?: "${copy.progressPct.coerceIn(0, 100)}%")
            STATE_FAILED -> "Trying again"
            STATE_REMOVED -> "Removed"
            else -> when {
                notes.paused -> "Paused"
                notes.storageFull -> "Not enough space"
                notes.measuring -> "Checking this computer"
                else -> "Queued for tonight"
            }
        }
    }

    /** What one version holds, joined as "One English stereo track · subtitles"; null when the Engine named nothing. */
    fun holdsText(version: FilmVersion?): String? =
        listOfNotNull(version?.picture, version?.audio, version?.subtitles)
            .map { it.trim() }
            .filter { it.isNotEmpty() }
            .joinToString(" · ")
            .ifEmpty { null }

    /** The chip beside a version in the list: the size once ready, otherwise where it stands. */
    private fun versionDetail(version: FilmVersion): String = when (version.state) {
        STATE_READY -> sizeText(version.sizeBytes) ?: "Ready"
        STATE_PREPARING -> "Preparing · ${version.progressPct.coerceIn(0, 100)}%"
        STATE_FAILED -> "Trying again"
        else -> "Queued"
    }

    fun nameFor(label: String): String = if (label.equals(LABEL_HIGH, ignoreCase = true)) "High" else "Mobile"

    /** The profile key a download of the chosen version asks for. A film has one mobile size; "high" only when that extra version was chosen. */
    fun profileKeyFor(label: String?): String =
        if (label != null && label.equals(LABEL_HIGH, ignoreCase = true)) LABEL_HIGH else OfflineLogic.QUALITY_MOBILE

    fun sheet(film: FilmVersions?, notes: FilmQueueNotes = FilmQueueNotes()): FilmDownloadSheet {
        val listed = film?.let { existing(it) }.orEmpty()
        return FilmDownloadSheet(
            stateText = stateText(film, notes),
            holdsText = holdsText(film?.let { mobile(it) }),
            versions = if (listed.size > 1) {
                listed.map { FilmVersionRow(it.label.lowercase(Locale.ROOT), nameFor(it.label), versionDetail(it)) }
            } else {
                emptyList()
            },
        )
    }
}
