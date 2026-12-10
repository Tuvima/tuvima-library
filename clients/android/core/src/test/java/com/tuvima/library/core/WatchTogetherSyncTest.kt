package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The advice plan and the local-action detector, which keep a player in step with the room (the Dashboard reads the same rules). */
class WatchTogetherSyncTest {
    private fun advice(
        action: String,
        target: Double = 0.0,
        speed: Double = 1.0,
        rate: Double = 1.0,
    ) = WatchTogetherSyncAdvice(action, target, speed, 0.0, false, false, WatchTogetherPlayStates.PLAYING, rate, 1L)

    private fun view(playing: Boolean = true, position: Double = 10.0, rate: Double = 1.0) = WatchTogetherPlayerView(playing, position, rate)

    @Test
    fun aPlayerInStepIsLeftAlone() {
        assertTrue(WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.NONE, 10.0), view()).isEmpty())
    }

    @Test
    fun aPausedPlayerInAPlayingRoomIsToldToPlay() {
        assertEquals(
            listOf(WatchTogetherPlayerStep.Play),
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.NONE), view(playing = false)),
        )
    }

    @Test
    fun aPlayerWellOutIsSoughtToTheRoomsPlaceAndPlays() {
        assertEquals(
            listOf(WatchTogetherPlayerStep.SeekTo(120.0), WatchTogetherPlayerStep.Play),
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.SEEK, 120.0), view(playing = false, position = 5.0)),
        )
    }

    @Test
    fun aSlightlyOutPlayerIsNudgedToTheAdvisedSpeedAndBackToTheRoomsSpeedLater() {
        assertEquals(
            listOf(WatchTogetherPlayerStep.SetRate(1.05)),
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.NUDGE, speed = 1.05), view()),
        )
        assertEquals(
            listOf(WatchTogetherPlayerStep.SetRate(1.0)),
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.NONE, rate = 1.0), view(rate = 1.05)),
        )
    }

    @Test
    fun aHeldRoomPausesThePlayerAndMovesItOnlyWhenItIsMoreThanHalfASecondOut() {
        assertEquals(
            listOf(WatchTogetherPlayerStep.Pause),
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.HOLD, 10.2), view(playing = true, position = 10.0)),
        )
        assertEquals(
            listOf(WatchTogetherPlayerStep.Pause, WatchTogetherPlayerStep.SeekTo(30.0)),
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.HOLD, 30.0), view(playing = true, position = 10.0)),
        )
        assertTrue(WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.HOLD, 10.1), view(playing = false, position = 10.0)).isEmpty())
    }

    private fun sample(playing: Boolean, position: Double, atMs: Long, rate: Double = 1.0) =
        WatchTogetherPlayerSample(playing, position, rate, atMs)

    @Test
    fun theFirstLookOnlyRemembersWhereThePlayerIs() {
        assertNull(WatchTogetherLocalActionDetector().observe(sample(true, 5.0, 0)))
    }

    @Test
    fun aPlayerThatKeepsPlayingNormallyIsNotAnAction() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(true, 5.0, 0))
        assertNull(detector.observe(sample(true, 5.5, 500)))
        assertNull(detector.observe(sample(true, 6.0, 1000)))
    }

    @Test
    fun aPersonPausingAndPlayingAreActions() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(true, 5.0, 0))
        assertEquals(
            WatchTogetherLocalAction(WatchTogetherControlActions.PAUSE, 5.5, 1.0),
            detector.observe(sample(false, 5.5, 500)),
        )
        assertEquals(
            WatchTogetherLocalAction(WatchTogetherControlActions.PLAY, 5.5, 1.0),
            detector.observe(sample(true, 5.5, 1000)),
        )
    }

    @Test
    fun aJumpOfMoreThanTwoAndAHalfSecondsIsASeekAndAShorterOneIsNot() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(true, 5.0, 0))
        assertNull(detector.observe(sample(true, 7.0, 500)))
        assertEquals(
            WatchTogetherLocalAction(WatchTogetherControlActions.SEEK, 300.0, 1.0),
            detector.observe(sample(true, 300.0, 1000)),
        )
    }

    @Test
    fun aPausedPlayerThatStaysPausedIsNotASeekEvenAfterALongTime() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(false, 50.0, 0))
        assertNull(detector.observe(sample(false, 50.0, 60_000)))
    }

    @Test
    fun aChangeOfSpeedIsAnAction() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(true, 5.0, 0))
        assertEquals(
            WatchTogetherLocalAction(WatchTogetherControlActions.SPEED, 5.5, 1.5),
            detector.observe(sample(true, 5.5, 500, rate = 1.5)),
        )
    }

    @Test
    fun whatTheRoomMadeThePlayerDoNeverEchoesBackDuringTheQuietTime() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(true, 5.0, 0))
        // The app paused and jumped the player because the room told it to.
        detector.applied(sample(false, 100.0, 1000))
        assertNull(detector.observe(sample(false, 100.0, 1500)))
        assertNull(detector.observe(sample(true, 100.0, 2999)))
        // Once the quiet time is over the person's own press counts again.
        assertEquals(
            WatchTogetherControlActions.PAUSE,
            detector.observe(sample(false, 100.0, 3500))?.action,
        )
    }

    @Test
    fun resetForgetsTheLastLook() {
        val detector = WatchTogetherLocalActionDetector()
        detector.observe(sample(true, 5.0, 0))
        detector.reset()
        assertNull(detector.observe(sample(false, 900.0, 500)))
    }

    @Test
    fun theWordsMatchTheDashboardsOwn() {
        assertEquals("Maya invited you to watch together", WatchTogetherWording.inviteLine("Maya"))
        assertEquals("Someone invited you to watch together", WatchTogetherWording.inviteLine("  "))
        val paused = WatchTogetherLastAction("p", "Maya", WatchTogetherControlActions.PAUSE, "t")
        assertEquals("Maya paused", WatchTogetherWording.actionLabel(paused))
        assertEquals("Maya jumped to another place", WatchTogetherWording.actionLabel(paused.copy(action = WatchTogetherControlActions.SEEK)))
        assertNull(WatchTogetherWording.actionLabel(paused.copy(action = "mystery")))
        assertEquals("A film or episode from this Library", WatchTogetherWording.FALLBACK_TITLE)
    }
}
