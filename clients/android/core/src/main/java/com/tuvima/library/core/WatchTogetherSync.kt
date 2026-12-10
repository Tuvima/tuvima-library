package com.tuvima.library.core

import kotlin.math.abs

// Staying in step (spec watch-together-v5 WP4; the Dashboard's WatchTogetherAdvicePlan and WatchTogetherLocalActionDetector, read the same
// way). The Engine is the clock: it has already decided how far out a player is, and the app only maps "none", "nudge", "seek" and "hold"
// onto play, pause, seek and speed. Pure Kotlin so Android TV can reuse it.

/** One thing to do to the player. */
sealed interface WatchTogetherPlayerStep {
    data object Pause : WatchTogetherPlayerStep
    data object Play : WatchTogetherPlayerStep
    data class SeekTo(val seconds: Double) : WatchTogetherPlayerStep
    data class SetRate(val rate: Double) : WatchTogetherPlayerStep
}

/** How this player is doing right now. */
data class WatchTogetherPlayerView(val isPlaying: Boolean, val positionSeconds: Double, val rate: Double)

/**
 * Turns the Engine's one-line advice into the few things the player must do, and leaves the player alone when it already does what the
 * room does, so a settled room costs nothing.
 */
object WatchTogetherAdvicePlan {
    /** A paused player this close to the room's place is left where it is (a jump for a few tenths of a second would only flicker). */
    const val HOLD_SEEK_THRESHOLD_SECONDS = 0.5

    private const val RATE_TOLERANCE = 0.001

    fun plan(advice: WatchTogetherSyncAdvice, player: WatchTogetherPlayerView): List<WatchTogetherPlayerStep> {
        val steps = mutableListOf<WatchTogetherPlayerStep>()
        when (advice.action) {
            WatchTogetherAdviceKinds.HOLD -> {
                // The room is paused or waiting: stop where the room is.
                if (player.isPlaying) steps.add(WatchTogetherPlayerStep.Pause)
                if (abs(player.positionSeconds - advice.targetPositionSeconds) > HOLD_SEEK_THRESHOLD_SECONDS) {
                    steps.add(WatchTogetherPlayerStep.SeekTo(advice.targetPositionSeconds))
                }
                addRate(steps, player, advice.rate)
            }
            WatchTogetherAdviceKinds.SEEK -> {
                steps.add(WatchTogetherPlayerStep.SeekTo(advice.targetPositionSeconds))
                addPlay(steps, player)
                addRate(steps, player, advice.rate)
            }
            WatchTogetherAdviceKinds.NUDGE -> {
                addPlay(steps, player)
                addRate(steps, player, advice.speedFactor)
            }
            else -> {
                // None: in step. The only job left is to be at the room's own speed again after a nudge.
                addPlay(steps, player)
                addRate(steps, player, advice.rate)
            }
        }
        return steps
    }

    private fun addPlay(steps: MutableList<WatchTogetherPlayerStep>, player: WatchTogetherPlayerView) {
        if (!player.isPlaying) steps.add(WatchTogetherPlayerStep.Play)
    }

    private fun addRate(steps: MutableList<WatchTogetherPlayerStep>, player: WatchTogetherPlayerView, rate: Double) {
        if (rate > 0.0 && abs(player.rate - rate) > RATE_TOLERANCE) steps.add(WatchTogetherPlayerStep.SetRate(rate))
    }
}

/** One look at this player: is it playing, where, how fast, and when ([atMs] is any steady clock in milliseconds). */
data class WatchTogetherPlayerSample(val isPlaying: Boolean, val positionSeconds: Double, val rate: Double, val atMs: Long)

/** What this person just did to their own player that the room should hear about. */
data class WatchTogetherLocalAction(val action: String, val positionSeconds: Double, val rate: Double)

/**
 * Tells "this person paused, played, jumped or changed the speed" apart from "the player did that because the room told it to". Anyone may
 * pause or seek, so a person's own action goes to the room; what the room itself caused never echoes back. Feed it a sample each tick and
 * call [applied] whenever the app changes the player itself.
 */
class WatchTogetherLocalActionDetector {
    private var last: WatchTogetherPlayerSample? = null
    private var quietUntilMs = Long.MIN_VALUE

    /** Forget everything (a new title or a new room starts from what the player shows next). */
    fun reset() {
        last = null
        quietUntilMs = Long.MIN_VALUE
    }

    /** The app changed the player itself: take the new state as the starting point and ignore its settling. */
    fun applied(now: WatchTogetherPlayerSample) {
        last = now
        quietUntilMs = now.atMs + QUIET_AFTER_APPLY_MS
    }

    fun observe(sample: WatchTogetherPlayerSample): WatchTogetherLocalAction? {
        val before = last
        last = sample
        if (before == null || sample.atMs < quietUntilMs) return null

        if (before.isPlaying != sample.isPlaying) {
            val action = if (sample.isPlaying) WatchTogetherControlActions.PLAY else WatchTogetherControlActions.PAUSE
            return WatchTogetherLocalAction(action, sample.positionSeconds, sample.rate)
        }

        val elapsedSeconds = (sample.atMs - before.atMs) / 1000.0
        val expected = before.positionSeconds + if (before.isPlaying) elapsedSeconds * before.rate else 0.0
        if (abs(sample.positionSeconds - expected) > JUMP_SECONDS) {
            return WatchTogetherLocalAction(WatchTogetherControlActions.SEEK, sample.positionSeconds, sample.rate)
        }

        if (abs(sample.rate - before.rate) > RATE_TOLERANCE) {
            return WatchTogetherLocalAction(WatchTogetherControlActions.SPEED, sample.positionSeconds, sample.rate)
        }

        return null
    }

    companion object {
        /** After the app moves the player, the player settles for this long before its movement counts as the person's own. */
        const val QUIET_AFTER_APPLY_MS = 2_000L

        /** A position this far from where playing would have taken it is a jump the person made (a drag on the timeline, a skip). */
        const val JUMP_SECONDS = 2.5

        private const val RATE_TOLERANCE = 0.01
    }
}

/** The plain sentences of Watch Together on the apps, in the Dashboard's own words. */
object WatchTogetherWording {
    const val JOIN = "Join"
    const val NOT_NOW = "Not now"
    const val LEAVE = "Leave"
    const val CLOSE = "Close"
    const val TOGETHER = "Together"
    const val WATCH_TOGETHER = "Watch together"
    const val CATCHING_UP = "Catching up"
    const val SESSION_ENDED = "The session ended."
    const val NOT_IN_SESSION = "You are not in a session."
    const val UNREACHABLE = "Library could not reach your server, so Watch together is not available right now."
    const val SLOW_CONNECTION =
        "Your connection is slower than everyone else's, so the room is no longer waiting for you. A lower quality in Settings will help you keep up."

    /** Shown for an invitation whose title the app cannot name yet. */
    const val FALLBACK_TITLE = "A film or episode from this Library"

    /** "Maya paused" stays on screen this long. */
    const val ACTION_SHOWN_MS = 3_000L

    fun inviteLine(hostName: String): String {
        val who = hostName.trim().ifEmpty { "Someone" }
        return "$who invited you to watch together"
    }

    /** "Maya paused", "Jordan jumped to another place"; null for an action this app has no words for. */
    fun actionLabel(action: WatchTogetherLastAction): String? {
        val who = action.displayName.trim().ifEmpty { "Someone" }
        return when (action.action) {
            WatchTogetherControlActions.PAUSE -> "$who paused"
            WatchTogetherControlActions.PLAY -> "$who pressed play"
            WatchTogetherControlActions.SEEK -> "$who jumped to another place"
            WatchTogetherControlActions.SPEED -> "$who changed the speed"
            WatchTogetherControlActions.CHANGE_TITLE -> "$who chose something else to watch"
            else -> null
        }
    }
}
