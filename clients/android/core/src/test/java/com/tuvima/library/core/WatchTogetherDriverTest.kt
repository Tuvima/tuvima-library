package com.tuvima.library.core

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Drives the player loop against a stand-in Engine and a hand-written player, one look every half second on a fake clock (nothing waits).
 * The done-when of the packet: an invitation shows, joining puts the player in step, and the player stays in step through pause, seek and
 * episode change, both ways.
 */
class WatchTogetherDriverTest {
    private val engine = FakeWatchTogetherEngine()
    private val player = FakeWatchTogetherPlayer()
    private var clock = 0L
    private lateinit var room: WatchTogetherRoom
    private lateinit var driver: WatchTogetherDriver

    private suspend fun join(roomAtStart: WatchTogetherSession = roomSession(positionSeconds = 100.0)) {
        engine.room = roomAtStart
        engine.waiting = mutableListOf(invite("session-1"))
        room = WatchTogetherRoom(engine, nowMs = { clock })
        driver = WatchTogetherDriver(room, player)
        room.refreshInvites()
        room.join(room.state.value.invites.single())
    }

    /** Lets [ms] of the fake clock pass, one look every half second; the player keeps playing in real time if [advance] is set. */
    private suspend fun tickFor(ms: Long, advance: Boolean = true) {
        var left = ms
        while (left > 0) {
            clock += WatchTogetherDriver.TICK_MS
            left -= WatchTogetherDriver.TICK_MS
            if (advance && player.playing && !player.buffering) player.position += WatchTogetherDriver.TICK_MS / 1000.0 * player.rate
            // The room's own clock runs on while it plays.
            val current = engine.room
            if (current != null && current.state == WatchTogetherPlayStates.PLAYING) {
                engine.room = current.copy(positionSeconds = current.positionSeconds + WatchTogetherDriver.TICK_MS / 1000.0 * current.rate)
            }
            driver.tick(clock)
        }
    }

    @Test
    fun anInvitationIsFoundJoinedAndThePlayerIsMovedIntoStepWithoutEchoingItBack() = runBlocking {
        join()
        player.position = 0.0
        driver.tick(clock)
        assertEquals(listOf(100.0), player.seeks)
        tickFor(10_000)
        assertTrue("What the room made the player do must never be sent back", engine.controls.isEmpty())
        assertTrue(kotlin.math.abs(player.position - engine.room!!.positionSeconds) < 2.5)
    }

    @Test
    fun aJoinerWhoStartsPlayingIntoAPausedRoomIsHeldNotUnpausingTheOthers() = runBlocking {
        join(roomSession(state = WatchTogetherPlayStates.PAUSED, positionSeconds = 50.0))
        player.position = 0.0
        player.playing = true
        tickFor(5_000)
        assertTrue(engine.controls.isEmpty())
        assertFalse(player.playing)
        assertEquals(50.0, player.position, 0.5)
    }

    @Test
    fun whenAnotherMemberPausesThePlayerPausesAtTheRoomsPlace() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        engine.change { it.copy(state = WatchTogetherPlayStates.PAUSED, positionSeconds = 130.0) }
        tickFor(4_000, advance = false)
        assertFalse(player.playing)
        assertEquals(130.0, player.position, 0.5)
        assertTrue(engine.controls.isEmpty())
    }

    @Test
    fun whenTheRoomResumesThePausedPlayerPlaysAgain() = runBlocking {
        join(roomSession(state = WatchTogetherPlayStates.PAUSED, positionSeconds = 50.0))
        player.position = 50.0
        tickFor(3_000, advance = false)
        assertFalse(player.playing)
        engine.change { it.copy(state = WatchTogetherPlayStates.PLAYING) }
        tickFor(4_000)
        assertTrue(player.playing)
        assertTrue(engine.controls.isEmpty())
    }

    @Test
    fun aPersonPausingTheirOwnPlayerPausesTheRoom() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        player.playing = false
        tickFor(1_000, advance = false)
        assertEquals(listOf(WatchTogetherControlActions.PAUSE), engine.controls.map { it.action })
        assertEquals(WatchTogetherPlayStates.PAUSED, engine.room!!.state)
    }

    @Test
    fun aPersonSeekingTheirOwnPlayerMovesTheRoom() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        player.position = 600.0
        tickFor(1_000)
        val control = engine.controls.single()
        assertEquals(WatchTogetherControlActions.SEEK, control.action)
        assertEquals(600.0, control.positionSeconds!!, 1.5)
    }

    @Test
    fun aStallWhileBufferingIsNeitherAPauseNorASeek() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        // The picture stalls for six seconds: the position stops while the person still wants it playing.
        player.buffering = true
        tickFor(6_000, advance = false)
        player.buffering = false
        tickFor(1_000)
        assertTrue(engine.controls.isEmpty())
        assertTrue(engine.reports.any { it.second })
    }

    @Test
    fun aPlayerThatFellFarBehindAfterALongStallIsSoughtBackToTheRoomWithoutTellingTheRoom() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        // The picture stalls for half a minute while the room plays on, then the phone is a long way behind.
        player.buffering = true
        tickFor(30_000, advance = false)
        player.buffering = false
        tickFor(3_000)
        assertTrue(player.seeks.isNotEmpty())
        assertEquals(engine.room!!.positionSeconds, player.position, 3.0)
        assertTrue(engine.controls.isEmpty())
    }

    @Test
    fun whenTheRoomChangesEpisodeThePlayerIsMovedOnceAndTheChangeIsNotSentBack() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        engine.change { it.copy(assetId = "asset-b", workId = "5f1d2c3b-0000-4000-8000-0000000000b1", positionSeconds = 0.0) }
        tickFor(6_000)
        assertEquals(listOf("asset-b"), player.opened)
        assertTrue(engine.controls.isEmpty())
        // The player now shows the new episode and settles into step with it.
        player.assetId = "asset-b"
        player.position = 0.0
        player.seeks.clear()
        tickFor(6_000)
        assertEquals(listOf("asset-b"), player.opened)
        assertTrue(engine.controls.isEmpty())
    }

    @Test
    fun aTitleThePlayerCannotOpenRightNowIsAskedAgainLater() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        player.openAccepted = false
        engine.change { it.copy(assetId = "asset-b") }
        tickFor(4_000)
        assertTrue(player.opened.size > 1)
        player.openAccepted = true
        val before = player.opened.size
        tickFor(3_000)
        assertEquals(before + 1, player.opened.size)
        tickFor(3_000)
        assertEquals(before + 1, player.opened.size)
    }

    @Test
    fun aPersonChoosingAnotherEpisodeTellsTheRoom() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        player.assetId = "asset-b"
        player.workId = "5f1d2c3b-0000-4000-8000-0000000000b1"
        player.position = 0.0
        tickFor(2_000)
        val control = engine.controls.single()
        assertEquals(WatchTogetherControlActions.CHANGE_TITLE, control.action)
        assertEquals("asset-b", control.assetId)
        assertEquals("asset-b", room.state.value.session?.assetId)
        assertTrue("The player is already on the new episode, so nothing is opened", player.opened.isEmpty())
    }

    @Test
    fun aChangeOfTitleTheRoomRefusesBringsThePlayerBackToTheRoomsTitle() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        engine.controlRefusal = WatchTogetherCall.Refused(WatchTogetherRefusals.HOST_ONLY, "Only the host can choose another episode.")
        player.assetId = "asset-b"
        tickFor(2_000)
        assertEquals(listOf("asset-a"), player.opened.distinct())
        assertEquals("Only the host can choose another episode.", room.state.value.notice)
        // The refused request is not repeated every half second.
        assertTrue(engine.calls.count { it == "control" } <= 1)
    }

    @Test
    fun aPersonsSpeedChangeReachesTheRoomAndTheRoomsNudgeDoesNot() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        player.rate = 1.5
        tickFor(1_000)
        assertEquals(WatchTogetherControlActions.SPEED, engine.controls.single().action)
        assertEquals(1.5, engine.controls.single().rate!!, 0.0)
    }

    @Test
    fun aRoomThatEndedIsNoticedWhileThePlayerIsStillConnecting() = runBlocking {
        join()
        player.available = false
        tickFor(1_000)
        engine.roomGone = true
        tickFor(3_000)
        assertNull(room.state.value.session)
        assertEquals(WatchTogetherWording.SESSION_ENDED, room.state.value.notice)
    }

    @Test
    fun leavingTheRoomPutsTheSpeedBackToTheRoomsAndStopsAllCalls() = runBlocking {
        join(roomSession(positionSeconds = 100.0, rate = 1.0))
        player.position = 100.0
        tickFor(3_000)
        player.rate = 1.05
        driver.tick(clock)
        room.leave()
        driver.tick(clock + 500)
        assertEquals(1.0, player.rate, 0.0)
        val calls = engine.calls.size
        tickFor(10_000)
        assertEquals(calls, engine.calls.size)
    }

    @Test
    fun withNoPlayerYetTheRoomIsStillReadAboutEveryTwoSeconds() = runBlocking {
        join()
        player.available = false
        tickFor(10_000)
        val reads = engine.calls.count { it == "session" }
        assertTrue("expected about 5 reads, got $reads", reads in 4..6)
        assertEquals(0, engine.reports.size)
    }

    @Test
    fun withAPlayerTheRoomIsReportedToAboutEveryTwoSecondsAndNotReadSeparately() = runBlocking {
        join()
        player.position = 100.0
        tickFor(10_000)
        assertTrue("expected about 5 reports, got ${engine.reports.size}", engine.reports.size in 4..6)
        assertEquals(0, engine.calls.count { it == "session" })
    }

    @Test
    fun aPlayerPausedWhileTheScreenWasAwayIsPutBackInStepNotTakenForAPersonPausing() = runBlocking {
        join()
        player.position = 100.0
        tickFor(4_000)
        // The screen stops looking, the phone pauses the video with it, and the screen comes back later.
        driver.settle()
        player.playing = false
        tickFor(6_000, advance = false)
        assertTrue("Being paused by the phone must not pause the room", engine.controls.isEmpty())
        assertTrue(player.playing)
        assertEquals(WatchTogetherPlayStates.PLAYING, engine.room!!.state)
    }
}
