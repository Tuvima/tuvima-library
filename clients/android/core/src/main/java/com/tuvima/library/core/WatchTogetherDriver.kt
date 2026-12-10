package com.tuvima.library.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlin.math.abs

/** What a video player shows right now, for Watch Together to compare with the room. */
data class WatchTogetherPlayerSnapshot(
    /** The file the player is on (or has just been asked to open). */
    val assetId: String,
    /** The title's page id, when the screen knows it. */
    val workId: String?,
    /** True when the person wants it playing (a stall while buffering is still playing, not a pause). */
    val isPlaying: Boolean,
    val positionSeconds: Double,
    val rate: Double,
    /** The picture is stalled or still loading. */
    val isBuffering: Boolean,
)

/** The app's video player as the driver sees it; every method is called on the thread the player lives on. */
interface WatchTogetherPlayerPort {
    /** The player's look, or null while there is no player to look at (connecting, stopped, between two titles). */
    fun snapshot(): WatchTogetherPlayerSnapshot?

    fun play()

    fun pause()

    fun seekTo(seconds: Double)

    /** Sets the speed for the room's sake; it is not the person's own speed choice and must not be remembered as one. */
    fun changeRate(rate: Double)

    /** Moves the player to the room's title. Returns false when it cannot start right now (the driver asks again later). */
    fun openTitle(assetId: String, workId: String?): Boolean
}

/**
 * The player's side of Watch Together (the Dashboard's WatchTogetherPlayerBridge). While the person is in a room it looks at the player
 * every half second: it tells the room when the person paused, played, jumped or changed the speed (anyone may), reports the player's place
 * about every two seconds and does what the Engine's answer says (a small speed nudge, then a jump, or holding while the room is paused or
 * waiting). It moves the player to the room's title when the room changes it and tells the room when the person picks another episode. While
 * the player cannot report it reads the room about every two seconds instead, so a room that ended or moved on is still noticed. Nothing
 * here relays video: every member streams from the Engine with the ordinary player.
 */
class WatchTogetherDriver(
    private val room: WatchTogetherRoom,
    private val player: WatchTogetherPlayerPort,
) {
    private val detector = WatchTogetherLocalActionDetector()
    private var sessionId: String? = null
    private var agreedAsset: String? = null
    private var navigatingTo: String? = null
    private var attached = false
    private var lastReportMs: Long? = null
    private var lastContactMs: Long? = null
    private var roomRate = 1.0

    /** Runs until cancelled. A failure inside one look is handed to [onError] and the next look goes on. */
    suspend fun run(nowMs: () -> Long = System::currentTimeMillis, onError: (Exception) -> Unit = {}) {
        while (true) {
            try {
                tick(nowMs())
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                onError(failure)
            }
            delay(TICK_MS)
        }
    }

    /**
     * Call when looking stops for a while (the screen went away and the player was paused with it): whatever the player did meanwhile is not
     * the person's doing, so the next look starts from where the player is and the room's first answer puts it back in step.
     */
    fun settle() {
        attached = false
        detector.reset()
    }

    /** One look at the player and the room. [nowMs] is any steady clock in milliseconds. */
    suspend fun tick(nowMs: Long) {
        room.ensureSameProfile()
        room.expireActionLabel(nowMs)
        val session = room.state.value.session
        if (session == null) {
            leftRoom()
            return
        }
        if (!WatchTogetherIds.same(sessionId, session.sessionId)) startRoom(session, nowMs)

        val look = player.snapshot()
        if (look == null) {
            // Nothing to compare yet (connecting, or between two titles): what the player does next is its own start, not the person's doing.
            detector.reset()
            attached = false
            contactIfDue(nowMs)
            return
        }
        if (!WatchTogetherIds.same(look.assetId, session.assetId)) {
            titleDiffers(session, look)
            contactIfDue(nowMs)
            return
        }

        agreedAsset = look.assetId
        navigatingTo = null
        val sample = WatchTogetherPlayerSample(look.isPlaying, look.positionSeconds, look.rate, nowMs)
        if (!attached || look.isBuffering) {
            // Before the room first answered, and while the picture stalls, the player's own movement is not the person's doing.
            detector.applied(sample)
        } else {
            val action = detector.observe(sample)
            if (action != null) {
                sendLocalAction(action)
                lastReportMs = nowMs
                lastContactMs = nowMs
                return
            }
        }

        if (due(lastReportMs, nowMs, REPORT_EVERY_MS)) {
            lastReportMs = nowMs
            lastContactMs = nowMs
            val advice = room.report(sample.positionSeconds, look.isBuffering)
            if (advice != null) {
                roomRate = advice.rate
                applyAdvice(advice, sample, nowMs)
                attached = true
            }
            return
        }
        contactIfDue(nowMs)
    }

    private suspend fun sendLocalAction(action: WatchTogetherLocalAction) {
        room.control(
            WatchTogetherControl(
                action = action.action,
                positionSeconds = if (action.action == WatchTogetherControlActions.SEEK) action.positionSeconds else null,
                rate = if (action.action == WatchTogetherControlActions.SPEED) action.rate else null,
            ),
        )
    }

    // The player is on something other than the room's title. Either this person just picked another episode (the room hears it), or the
    // room moved on (the player follows it).
    private suspend fun titleDiffers(session: WatchTogetherSession, look: WatchTogetherPlayerSnapshot) {
        if (WatchTogetherIds.same(agreedAsset, session.assetId)) {
            room.control(WatchTogetherControl(WatchTogetherControlActions.CHANGE_TITLE, assetId = look.assetId, workId = look.workId))
            val updated = room.state.value.session
            if (updated != null && WatchTogetherIds.same(updated.assetId, look.assetId)) {
                agreedAsset = look.assetId
                navigatingTo = null
                attached = false
                detector.reset()
                return
            }
            // The room refused (a host-only room, a title this profile may not watch): its title wins, so the player goes back to it.
            agreedAsset = null
        }
        val current = room.state.value.session ?: return
        if (WatchTogetherIds.same(navigatingTo, current.assetId)) return
        if (player.openTitle(current.assetId, current.workId)) {
            navigatingTo = current.assetId
            attached = false
            detector.reset()
        }
    }

    private fun applyAdvice(advice: WatchTogetherSyncAdvice, before: WatchTogetherPlayerSample, nowMs: Long) {
        val steps = WatchTogetherAdvicePlan.plan(advice, WatchTogetherPlayerView(before.isPlaying, before.positionSeconds, before.rate))
        var playing = before.isPlaying
        var position = before.positionSeconds
        var rate = before.rate
        for (step in steps) {
            when (step) {
                WatchTogetherPlayerStep.Pause -> {
                    player.pause()
                    playing = false
                }
                WatchTogetherPlayerStep.Play -> {
                    player.play()
                    playing = true
                }
                is WatchTogetherPlayerStep.SeekTo -> {
                    player.seekTo(step.seconds)
                    position = step.seconds
                }
                is WatchTogetherPlayerStep.SetRate -> {
                    player.changeRate(step.rate)
                    rate = step.rate
                }
            }
        }
        // What the room made the player do is not the person's own doing: it is not sent back. The first answer also settles the join.
        if (steps.isNotEmpty() || !attached) detector.applied(WatchTogetherPlayerSample(playing, position, rate, nowMs))
    }

    private suspend fun contactIfDue(nowMs: Long) {
        if (!due(lastContactMs, nowMs, POLL_EVERY_MS)) return
        lastContactMs = nowMs
        room.refreshSession()
    }

    private fun startRoom(session: WatchTogetherSession, nowMs: Long) {
        sessionId = session.sessionId
        agreedAsset = null
        navigatingTo = null
        attached = false
        roomRate = session.rate
        lastReportMs = null
        lastContactMs = nowMs
        detector.reset()
    }

    // The room is over for this person (they left, it ended, they switched profile): the speed goes back to the room's, never left nudged.
    private fun leftRoom() {
        if (sessionId == null) return
        sessionId = null
        agreedAsset = null
        navigatingTo = null
        attached = false
        detector.reset()
        val look = player.snapshot()
        if (look != null && abs(look.rate - roomRate) > RATE_TOLERANCE) player.changeRate(roomRate)
    }

    private fun due(last: Long?, nowMs: Long, everyMs: Long): Boolean = last == null || nowMs - last >= everyMs

    companion object {
        /** How often the player is looked at; a person's own pause or jump reaches the room within this long. */
        const val TICK_MS = 500L

        /** How often the player's place is reported (the Engine asks for a report every couple of seconds). */
        const val REPORT_EVERY_MS = 2_000L

        /** How often the room is read when no report went out (about every two seconds, in place of the Dashboard's live channel). */
        const val POLL_EVERY_MS = 2_000L

        private const val RATE_TOLERANCE = 0.001
    }
}
