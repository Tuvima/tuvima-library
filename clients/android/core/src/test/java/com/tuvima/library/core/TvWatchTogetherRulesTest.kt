package com.tuvima.library.core

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TvWatchTogetherRulesTest {
    // ---- Where an invitation is looked for ----

    @Test
    fun invitationsAreLookedForOnlyWherePeopleBrowse() {
        assertTrue(TvTogetherRules.lookForInvites(TvScreenKind.Home))
        assertTrue(TvTogetherRules.lookForInvites(TvScreenKind.Browse))
        for (kind in listOf(TvScreenKind.Server, TvScreenKind.Pairing, TvScreenKind.Error, TvScreenKind.Loading)) {
            assertFalse("$kind", TvTogetherRules.lookForInvites(kind))
        }
    }

    // ---- A television in a room follows it and never changes episode itself ----

    @Test
    fun aTelevisionInARoomMayNotChangeEpisodeButOneOutsideMay() {
        assertFalse(TvTogetherRules.mayChangeTitle(inRoom = true))
        assertTrue(TvTogetherRules.mayChangeTitle(inRoom = false))
    }

    @Test
    fun inARoomTheEpisodesToolGoesAndLeaveWatchTogetherComesLast() {
        val tools = TvPlayerLogic.tools(TvMediaKind.Episode, hasEpisodes = true, canBookmark = true)
        val inRoom = TvTogetherRules.tools(tools, inRoom = true)
        assertEquals(
            listOf("audio-subtitles", "bookmarks", "playback-settings", TvTogetherRules.LEAVE_TOOL_KEY),
            inRoom.map { it.key },
        )
        assertEquals("Leave Watch together", inRoom.last().label)
    }

    @Test
    fun outsideARoomTheToolsAreLeftAsTheyAre() {
        val tools = TvPlayerLogic.tools(TvMediaKind.Episode, hasEpisodes = true, canBookmark = true)
        assertEquals(tools, TvTogetherRules.tools(tools, inRoom = false))
    }

    @Test
    fun theLeaveToolOpensNoPanel() {
        assertNull(TvPlayerLogic.panelOf(TvTogetherRules.LEAVE_TOOL_KEY))
    }

    // ---- When the player has something to compare with the room ----

    @Test
    fun thePlayerIsOnlyLookedAtOnceItHasOpenedATitleAndHasNothingToSayInItsPlace() {
        assertTrue(TvTogetherRules.playerReady(hasPlayer = true, hasManifest = true, showingProblem = false, opening = false))
        assertFalse(TvTogetherRules.playerReady(hasPlayer = false, hasManifest = false, showingProblem = false, opening = false))
        assertFalse(TvTogetherRules.playerReady(hasPlayer = true, hasManifest = false, showingProblem = false, opening = false))
        assertFalse(TvTogetherRules.playerReady(hasPlayer = true, hasManifest = true, showingProblem = true, opening = false))
        assertFalse(TvTogetherRules.playerReady(hasPlayer = true, hasManifest = true, showingProblem = false, opening = true))
    }

    /** The television player as the driver sees it: the screen's file name flips as soon as the next title is read, before the picture does. */
    private class TvLikePlayer(val inner: FakeWatchTogetherPlayer) : WatchTogetherPlayerPort {
        var opening = false

        override fun snapshot(): WatchTogetherPlayerSnapshot? =
            if (TvTogetherRules.playerReady(true, true, false, opening)) inner.snapshot() else null

        override fun play() = inner.play()

        override fun pause() = inner.pause()

        override fun seekTo(seconds: Double) = inner.seekTo(seconds)

        override fun changeRate(rate: Double) = inner.changeRate(rate)

        override fun openTitle(assetId: String, workId: String?): Boolean {
            inner.openTitle(assetId, workId)
            opening = true
            inner.assetId = assetId
            // The picture is still the old episode, far into it.
            inner.position = 1_000.0
            return true
        }
    }

    @Test
    fun theOldPicturePlayingUnderTheNewFilesNameIsNeverReportedAsAPlaceInTheNewTitle() = runBlocking {
        val engine = FakeWatchTogetherEngine()
        val fake = FakeWatchTogetherPlayer()
        val tv = TvLikePlayer(fake)
        var clock = 0L
        engine.room = roomSession(positionSeconds = 1_000.0)
        engine.waiting = mutableListOf(invite("session-1"))
        val room = WatchTogetherRoom(engine, nowMs = { clock })
        val driver = WatchTogetherDriver(room, tv)
        room.refreshInvites()
        room.join(room.state.value.invites.single())
        fake.position = 1_000.0
        suspend fun look(ms: Long) {
            var left = ms
            while (left > 0) {
                clock += WatchTogetherDriver.TICK_MS
                left -= WatchTogetherDriver.TICK_MS
                driver.tick(clock)
            }
        }
        look(4_000)

        engine.change { it.copy(assetId = "asset-b", positionSeconds = 0.0) }
        var guard = 0
        while (fake.opened.isEmpty() && guard++ < 40) look(WatchTogetherDriver.TICK_MS)
        assertEquals(listOf("asset-b"), fake.opened)

        // The title is being read: the screen already says asset-b but the picture is still 1,000 seconds into the old episode.
        val reportsBefore = engine.reports.size
        look(6_000)
        assertTrue("A room's own title change must never come back from the television", engine.controls.isEmpty())
        assertTrue(
            "The old picture's place must not be reported as this player's place in the new title",
            engine.reports.drop(reportsBefore).none { it.first > 500.0 },
        )

        // The new title has opened and starts from its beginning.
        fake.position = 0.0
        tv.opening = false
        look(6_000)
        assertTrue(engine.controls.isEmpty())
        assertEquals(listOf("asset-b"), fake.opened)
    }
}
