package com.tuvima.library.core

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The room the app is in and the invitations waiting, against a hand-written stand-in for the Engine. */
class WatchTogetherRoomTest {
    private var clock = 0L
    private var profile: String? = "profile-1"

    private fun newRoom(engine: FakeWatchTogetherEngine) = WatchTogetherRoom(engine, activeProfileId = { profile }, nowMs = { clock })

    @Test
    fun waitingInvitationsAreReadNewestFirst() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply {
            waiting = mutableListOf(invite("old", invitedAtMs = 1_000L), invite("new", invitedAtMs = 9_000L))
        }
        val room = newRoom(engine)
        room.refreshInvites()
        assertEquals(listOf("new", "old"), room.state.value.invites.map { it.sessionId })
    }

    @Test
    fun anInvitationThatWasTurnedDownGoesAtOnceAndTheEngineIsToldOnce() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply { waiting = mutableListOf(invite("s1")) }
        val room = newRoom(engine)
        room.refreshInvites()
        room.decline(room.state.value.invites.single())
        assertTrue(room.state.value.invites.isEmpty())
        assertEquals(1, engine.calls.count { it == "decline" })
        room.refreshInvites()
        assertTrue(room.state.value.invites.isEmpty())
    }

    @Test
    fun joiningEntersTheRoomAndRemovesTheInvitation() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply {
            room = roomSession()
            waiting = mutableListOf(invite("session-1"))
        }
        val room = newRoom(engine)
        room.refreshInvites()
        val call = room.join(room.state.value.invites.single())
        assertTrue(call is WatchTogetherCall.Ok)
        assertEquals("session-1", room.state.value.session?.sessionId)
        assertTrue(room.state.value.invites.isEmpty())
        assertNull(room.state.value.notice)
    }

    @Test
    fun aRefusedJoinSaysTheEnginesSentenceAndStaysOutOfTheRoom() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply {
            room = roomSession()
            joinRefusal = WatchTogetherCall.Refused(WatchTogetherRefusals.KID_NOT_ALLOWED, "Ask a parent to let this profile join.")
            waiting = mutableListOf(invite("session-1"))
        }
        val room = newRoom(engine)
        room.refreshInvites()
        room.join(room.state.value.invites.single())
        assertNull(room.state.value.session)
        assertEquals("Ask a parent to let this profile join.", room.state.value.notice)
        // The invitation stays so the person can try again after a parent says yes.
        assertEquals(1, room.state.value.invites.size)
    }

    @Test
    fun aJoinToARoomThatIsGoneDropsTheInvitation() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply {
            joinRefusal = WatchTogetherCall.Refused(WatchTogetherRefusals.NOT_FOUND, "That session is not available.")
            waiting = mutableListOf(invite("session-1"))
        }
        val room = newRoom(engine)
        room.refreshInvites()
        room.join(room.state.value.invites.single())
        assertTrue(room.state.value.invites.isEmpty())
    }

    @Test
    fun aJoinWhenTheEngineCannotBeReachedSaysSo() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply { down = true }
        val room = newRoom(engine)
        room.join(invite())
        assertEquals(WatchTogetherWording.UNREACHABLE, room.state.value.notice)
    }

    private suspend fun joined(engine: FakeWatchTogetherEngine): WatchTogetherRoom {
        engine.room = engine.room ?: roomSession()
        val room = newRoom(engine)
        room.join(invite("session-1"))
        return room
    }

    @Test
    fun invitationsToTheRoomWeAreInAreNotOfferedAgain() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        engine.waiting = mutableListOf(invite("session-1"), invite("other"))
        room.refreshInvites()
        assertEquals(listOf("other"), room.state.value.invites.map { it.sessionId })
    }

    @Test
    fun aReportThatShowsANewerVersionReadsTheRoomAgain() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        engine.change { it.copy(assetId = "asset-b") }
        val advice = room.report(10.0, isBuffering = false)
        assertNotNull(advice)
        assertEquals("asset-b", room.state.value.session?.assetId)
        assertEquals(1, engine.calls.count { it == "session" })
    }

    @Test
    fun aReportWithNothingNewDoesNotReadTheRoomAgain() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        room.report(10.0, isBuffering = false)
        assertEquals(0, engine.calls.count { it == "session" })
    }

    @Test
    fun anOlderReadingNeverReplacesANewerOne() = runBlocking {
        val engine = FakeWatchTogetherEngine().apply { room = roomSession(version = 5L, assetId = "asset-new") }
        val room = joined(engine)
        engine.room = roomSession(version = 3L, assetId = "asset-old")
        room.refreshSession()
        assertEquals("asset-new", room.state.value.session?.assetId)
    }

    @Test
    fun aRoomThatNoLongerKnowsThePersonIsOverForThem() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        engine.roomGone = true
        room.refreshSession()
        assertNull(room.state.value.session)
        assertEquals(WatchTogetherWording.SESSION_ENDED, room.state.value.notice)
    }

    @Test
    fun aHostOnlyRefusalKeepsThePersonInTheRoomWithTheEnginesSentence() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        engine.controlRefusal = WatchTogetherCall.Refused(WatchTogetherRefusals.HOST_ONLY, "Only the host can pause.")
        room.control(WatchTogetherControl(WatchTogetherControlActions.PAUSE))
        assertNotNull(room.state.value.session)
        assertEquals("Only the host can pause.", room.state.value.notice)
        room.clearNotice()
        assertNull(room.state.value.notice)
    }

    @Test
    fun anUnreachableEngineLeavesThePersonInTheRoom() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        engine.down = true
        room.refreshSession()
        room.report(5.0, false)
        assertNotNull(room.state.value.session)
        assertNull(room.state.value.notice)
    }

    @Test
    fun leavingClearsTheRoomHereAndTellsTheEngine() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        room.leave()
        assertNull(room.state.value.session)
        assertEquals(1, engine.calls.count { it == "leave" })
        // Leaving twice tells the Engine once.
        room.leave()
        assertEquals(1, engine.calls.count { it == "leave" })
    }

    @Test
    fun whoPausedIsShownForThreeSecondsThenGoes() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        clock = 10_000L
        engine.change { it.copy(lastAction = WatchTogetherLastAction("p1", "Maya", WatchTogetherControlActions.PAUSE, "t1")) }
        room.refreshSession()
        assertEquals("Maya paused", room.state.value.actionLabel)
        clock = 12_900L
        room.expireActionLabel(clock)
        assertEquals("Maya paused", room.state.value.actionLabel)
        clock = 13_000L
        room.expireActionLabel(clock)
        assertNull(room.state.value.actionLabel)
    }

    @Test
    fun theSameActionReadTwiceIsNotShownAgain() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        clock = 10_000L
        engine.change { it.copy(lastAction = WatchTogetherLastAction("p1", "Maya", WatchTogetherControlActions.PAUSE, "t1")) }
        room.refreshSession()
        clock = 14_000L
        room.expireActionLabel(clock)
        engine.change { it }
        room.refreshSession()
        assertNull(room.state.value.actionLabel)
    }

    @Test
    fun switchingProfileLetsGoOfTheRoom() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        profile = "profile-2"
        room.ensureSameProfile()
        assertFalse(room.state.value.inSession)
        profile = "profile-1"
    }

    @Test
    fun theCatchingUpAndSlowConnectionNotesFollowEachAnswer() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val room = joined(engine)
        engine.showCatchingUp = true
        engine.suggestLowerQuality = true
        room.report(500.0, false)
        assertTrue(room.state.value.catchingUp)
        assertTrue(room.state.value.suggestLowerQuality)
        engine.showCatchingUp = false
        engine.suggestLowerQuality = false
        room.report(600.0, false)
        assertFalse(room.state.value.catchingUp)
        assertFalse(room.state.value.suggestLowerQuality)
    }
}
