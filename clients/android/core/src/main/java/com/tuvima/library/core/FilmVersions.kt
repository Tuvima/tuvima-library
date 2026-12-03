package com.tuvima.library.core

import java.util.Locale

// The smaller copies of a film (spec mobile-versions-of-films) as the phone's Download sheet shows them. The Engine sends codes and numbers
// (`GET /films/{workId}/versions`, snake_case; a route of the Dashboard's own, outside `/api/v1`); the sentences are made here from each
// version's `queue_state` and `estimate_minutes`, with the same words as the Dashboard's "..." menu row, so a state reads the same on a phone,
// a tablet and the browser (acceptance A6). Only the Mobile version is ever downloaded to a device; High is shown, never downloaded.
// Pure Kotlin, checked by plain JVM unit tests.

/**
 * One version of a film: [label] is "mobile" or "high"; [state] is "waiting", "preparing", "ready", "failed" or "removed". [queueState] says why a
 * version that is not finished is where it is ("queued_for_tonight", "preparing", "paused", "not_enough_space", "checking_computer",
 * "trying_again", "read_only_folder" or "ready"); it is null for a failed or removed one. [estimateMinutes] is about how long making it still takes.
 */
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
    val queueState: String? = null,
    val estimateMinutes: Int? = null,
)

/**
 * A film's versions, Mobile first. [readOnlyReason] is set when none is made because of where the film lives ("folder is read-only"). The
 * `high*` parts describe the extra High version the Engine may make on the computer; the phone only reads them.
 */
data class FilmVersions(
    val workId: String,
    val assetId: String?,
    val versions: List<FilmVersion>,
    val readOnlyReason: String?,
    val highAddsNothing: Boolean = false,
    val highAddsNothingReason: String? = null,
    val highSizeEstimateBytes: Long? = null,
    val highTimeEstimateMinutes: Int? = null,
)

/** One line of the version list the sheet shows when a film has more than one version. Information only: only Mobile is downloaded. */
data class FilmVersionRow(val label: String, val name: String, val detail: String)

/** What the film page's Download sheet draws. */
data class FilmDownloadSheet(
    /** "Ready to download · 0.7 GB", "Preparing · about 40 minutes", "Waiting for tonight" and the other states; empty when nothing is known. */
    val stateText: String,
    /** What the copy holds ("One English stereo track · subtitles"); null when the Engine has not said yet. */
    val holdsText: String?,
    /** The versions that exist with their sizes; empty unless the film has more than one. High is listed as information only. */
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

    const val QUEUE_QUEUED_FOR_TONIGHT = "queued_for_tonight"
    const val QUEUE_PREPARING = "preparing"
    const val QUEUE_PAUSED = "paused"
    const val QUEUE_NOT_ENOUGH_SPACE = "not_enough_space"
    const val QUEUE_CHECKING_COMPUTER = "checking_computer"
    const val QUEUE_TRYING_AGAIN = "trying_again"
    const val QUEUE_READ_ONLY_FOLDER = "read_only_folder"
    const val QUEUE_READY = "ready"

    /** The one profile key a device download of a film asks for. High is never downloaded: it plays only on the home network. */
    const val DOWNLOAD_PROFILE_KEY = OfflineLogic.QUALITY_MOBILE

    private const val GB = 1024.0 * 1024.0 * 1024.0

    /** True for a film's own page (not an episode): the one place the Download sheet and its versions apply. Episodes, music and audiobooks download as before. */
    fun isFilmEntity(entityType: String): Boolean {
        val type = entityType.lowercase(Locale.ROOT)
        return "movie" in type && "episode" !in type
    }

    fun mobile(film: FilmVersions): FilmVersion? = film.versions.firstOrNull { it.label.equals(LABEL_MOBILE, ignoreCase = true) }

    /** The versions that exist: only a finished (ready) copy is listed; one still being made, failed or removed is not. */
    fun existing(film: FilmVersions): List<FilmVersion> = film.versions.filter { it.state == STATE_READY }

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

    /** The state line of a film's Mobile version, in the Dashboard's words, from its queue state; empty when the film's versions are not known. */
    fun stateText(film: FilmVersions?): String {
        if (film == null) return ""
        film.readOnlyReason?.takeIf { it.isNotBlank() }?.let { return "Not available · $it" }
        val copy = mobile(film) ?: return "Not made yet"
        return when (copy.state) {
            STATE_FAILED -> "Trying again"
            STATE_REMOVED -> "Removed"
            else -> when (copy.queueState) {
                QUEUE_READY -> sizeText(copy.sizeBytes)?.let { "Ready to download · $it" } ?: "Ready to download"
                QUEUE_PREPARING -> "Preparing · " + (estimateText(copy.estimateMinutes) ?: "${copy.progressPct.coerceIn(0, 100)}%")
                QUEUE_PAUSED -> "Paused"
                QUEUE_NOT_ENOUGH_SPACE -> "Not enough space"
                QUEUE_CHECKING_COMPUTER -> "Checking this computer"
                QUEUE_TRYING_AGAIN -> "Trying again"
                QUEUE_READ_ONLY_FOLDER -> "Not available · folder is read-only"
                else -> "Waiting for tonight"
            },
        }
    }

    /** What one version holds, joined as "One English stereo track · subtitles"; null when the Engine named nothing. */
    fun holdsText(version: FilmVersion?): String? =
        listOfNotNull(version?.picture, version?.audio, version?.subtitles)
            .map { it.trim() }
            .filter { it.isNotEmpty() }
            .joinToString(" · ")
            .ifEmpty { null }

    /** The line beside a version in the list: its size, and for High where it can be played, since it is never downloaded to a device. */
    private fun versionDetail(version: FilmVersion): String {
        val size = sizeText(version.sizeBytes)
        return if (version.label.equals(LABEL_HIGH, ignoreCase = true)) {
            listOfNotNull(size, "also on your computer, only plays on your home network").joinToString(" · ")
        } else {
            size ?: "Ready"
        }
    }

    fun nameFor(label: String): String = if (label.equals(LABEL_HIGH, ignoreCase = true)) "High" else "Mobile"

    fun sheet(film: FilmVersions?): FilmDownloadSheet {
        val listed = film?.let { existing(it) }.orEmpty()
        return FilmDownloadSheet(
            stateText = stateText(film),
            holdsText = holdsText(film?.let { mobile(it) }),
            versions = if (listed.size > 1) {
                listed.map { FilmVersionRow(it.label.lowercase(Locale.ROOT), nameFor(it.label), versionDetail(it)) }
            } else {
                emptyList()
            },
        )
    }
}
