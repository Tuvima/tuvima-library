package com.tuvima.library.core

import kotlin.math.roundToInt

/*
 * Remote rules and per-device display settings for the television apps (spec tv-speed-and-remote-navigation, D4 to D6).
 * Pure Kotlin so the rules are unit-tested on the JVM; the Compose screens in `tv` only connect them to the screen.
 */

/** Which kind of screen the television app is showing, for the Back rule. */
enum class TvScreenKind { Server, Loading, Pairing, Home, Browse, Error }

/** What the Back key does. */
enum class TvBackOutcome {
    /** Return to the screen the person came from. */
    GoUp,

    /** Stop a page that is still loading and return to the screen before it. */
    CancelLoad,

    /** Pairing goes up to the address screen (the person may have typed the wrong address). */
    ToServer,

    /** Nothing is above: ask before leaving the app. */
    ConfirmExit,

    /** The confirmation is showing: Back answers "stay". */
    DismissConfirm,
}

object TvBackRules {
    /**
     * Back always goes up exactly one level and never closes the app by itself: from Home (or any screen with nothing above it)
     * it asks first, and Back on that question means "stay".
     *
     * @param hasHistory a screen the person came from is kept.
     * @param loadCancelable a page is loading and the screen before it can be put back.
     */
    fun outcome(kind: TvScreenKind, hasHistory: Boolean, loadCancelable: Boolean, confirmShowing: Boolean): TvBackOutcome = when {
        confirmShowing -> TvBackOutcome.DismissConfirm
        kind == TvScreenKind.Loading && loadCancelable -> TvBackOutcome.CancelLoad
        kind == TvScreenKind.Pairing -> TvBackOutcome.ToServer
        hasHistory -> TvBackOutcome.GoUp
        else -> TvBackOutcome.ConfirmExit
    }
}

object TvFocusKeys {
    /**
     * One key per item for a lazy list, so the item that has focus keeps it when the list is rebuilt or grows (and the screen never
     * jumps back to the first tile). An id seen twice (a title in one row twice) gets its occurrence number so keys never collide,
     * which would crash the list.
     */
    fun unique(ids: List<String>): List<String> {
        val seen = HashMap<String, Int>()
        return ids.map { id ->
            val count = (seen[id] ?: 0) + 1
            seen[id] = count
            if (count == 1) id else "$id#$count"
        }
    }
}

object TvRowWrap {
    /** A row with fewer tiles than this does not wrap: the person can see the other end. */
    const val MIN_ITEMS = 10

    /**
     * Where focus goes when Right is pressed on the last tile or Left on the first of a long row (the row wraps), or null when the
     * press should move focus as usual.
     */
    fun target(count: Int, index: Int, right: Boolean): Int? = when {
        count < MIN_ITEMS -> null
        right && index == count - 1 -> 0
        !right && index == 0 -> count - 1
        else -> null
    }
}

enum class TvRowDensity(val key: String, val label: String, val scale: Float) {
    Normal("normal", "Normal", 1.0f),
    Compact("compact", "Compact", 0.8f),
    Large("large", "Large", 1.25f),
    ;

    /** A size in dp-equivalents drawn at this density. */
    fun scaled(value: Int): Int = (value * scale).roundToInt()

    companion object {
        fun fromKey(key: String?): TvRowDensity = entries.firstOrNull { it.key == key } ?: Normal
    }
}

/**
 * The choices kept on this television only. [reduceAnimation] is null until the person picks one, which means "use the device's
 * default" (on for a slow device).
 */
data class TvDisplaySettings(
    val density: TvRowDensity = TvRowDensity.Normal,
    val reduceAnimation: Boolean? = null,
    /** "Match frame rate and resolution" (spec hdr-and-surround D5): off until the person turns it on. */
    val matchFrameRate: Boolean = false,
) {
    fun effectiveReduceAnimation(deviceIsSlow: Boolean): Boolean = reduceAnimation ?: deviceIsSlow
}

object TvDeviceSpeed {
    /** Below these a television is "slow" for the speed budget: Reduce animation starts on. */
    const val MIN_CORES = 4
    const val MIN_MEMORY_MB = 2048L

    /** [totalMemoryMb] is null when the system would not say; then only the low-RAM flag and the core count decide. */
    fun isSlow(isLowRamDevice: Boolean, cores: Int, totalMemoryMb: Long?): Boolean =
        isLowRamDevice || cores < MIN_CORES || (totalMemoryMb != null && totalMemoryMb < MIN_MEMORY_MB)
}
