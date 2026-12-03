package com.tuvima.library.core

import kotlin.math.abs
import kotlin.math.roundToInt

/*
 * "Match frame rate and resolution" for the television app (spec hdr-and-surround, D5 and WP5). When the person turns the setting on,
 * a film that is 24 frames a second asks the television to show 24 (or a clean multiple of it) instead of 60, so motion is not
 * stuttered, and the picture size is matched too. Pure Kotlin so the choice is unit-tested on the JVM; the `tv` module only reads
 * the screen's modes, asks for the one chosen here, and puts the system's own choice back when playback ends.
 */

/** One way the screen can run: Android's `Display.Mode`, without Android. */
data class TvDisplayMode(val id: Int, val width: Int, val height: Int, val refreshRate: Float)

object TvFrameRateMatch {
    /** The mode id that means "the system's own choice": asked for when playback ends so the screen goes back. */
    const val SYSTEM_DEFAULT_MODE_ID = 0

    /** Frame rates above this are not film or television rates; nothing is asked for. */
    const val MAX_FPS = 120.0

    /** How far a screen rate may be from a whole multiple of the content rate (per multiple): 24.000 and 23.976 are the same film. */
    private const val RATE_TOLERANCE_HZ = 0.1

    /** How many whole times the screen rate [refreshRate] shows each frame of [fps] content (1 is ideal), or null when it does not fit. */
    fun multipleOf(refreshRate: Float, fps: Double): Int? {
        if (!(fps > 0.0) || !(refreshRate > 0f)) return null
        val times = (refreshRate / fps).roundToInt()
        if (times < 1) return null
        return if (abs(refreshRate - times * fps) <= RATE_TOLERANCE_HZ * times) times else null
    }

    /**
     * The mode to ask for while this title plays, or null to leave the screen alone (the content's rate is unknown, the screen is
     * already right, or nothing better exists). A mode that shows each frame a whole number of times comes first, the fewest times
     * best (24 for 24p, then 48, then 72); among those the smallest mode that holds the picture, so a 1080p film asks for 1080p and a
     * 4K film for 4K; with no size to go by the screen's current size is kept. With no suitable rate the size alone is matched at the
     * rate the screen already runs.
     */
    fun pick(modes: List<TvDisplayMode>, current: TvDisplayMode, fps: Double?, width: Int?, height: Int?): TvDisplayMode? {
        if (fps == null || !(fps > 0.0) || fps > MAX_FPS) return null
        val fitting = modes.mapNotNull { mode -> multipleOf(mode.refreshRate, fps)?.let { mode to it } }
        val pool = fitting.ifEmpty { modes.filter { abs(it.refreshRate - current.refreshRate) < 0.01f }.map { it to 1 } }
        val best = pool.minWithOrNull(
            compareBy<Pair<TvDisplayMode, Int>>(
                { it.second },
                { sizeCost(it.first, current, width, height) },
                { abs(it.first.refreshRate - it.second * fps) },
                { it.first.id },
            ),
        )?.first ?: return null
        return best.takeUnless { it.id == current.id }
    }

    /** Lower is better: the smallest mode that holds the picture, else the biggest there is; with no size known, the current one. */
    private fun sizeCost(mode: TvDisplayMode, current: TvDisplayMode, width: Int?, height: Int?): Long {
        if (width == null || height == null || width <= 0 || height <= 0) {
            return if (mode.width == current.width && mode.height == current.height) 0L else 1L
        }
        val modeArea = mode.width.toLong() * mode.height
        val contentArea = width.toLong() * height
        return if (mode.width >= width && mode.height >= height) modeArea - contentArea else NOT_ENOUGH + (contentArea - modeArea)
    }

    private const val NOT_ENOUGH = 1_000_000_000_000L
}
