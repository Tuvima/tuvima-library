package com.tuvima.library.core

import org.junit.Assert.*
import org.junit.Test

class PlaylistDraftTest {
    private val a = SongChoice("a", "First")
    private val b = SongChoice("b", "Second")
    private val base = PlaylistDraft("id", "Playlist", "v1", songs = listOf(a, b, a))

    @Test fun moveAndRemovePreserveOtherOccurrences() {
        assertEquals(listOf(b, a), base.move(1, 0).remove(1).songs)
        assertEquals(listOf(a, b, a), base.songs)
    }

    @Test fun retriesReuseIdentityAndDuplicatesGetFreshIds() {
        val copy = base.duplicate()
        assertNotEquals(base.id, copy.id)
        assertEquals("create", copy.saveAction)
        val send = { copy.request("profile", copy.saveAction, "", emptyList()).toString() }
        assertEquals(send(), send())
        assertTrue(send().contains("""["a","b","a"]"""))
    }

    @Test fun mergeKeepsRemoteAdditionsAndUsesLatestRevision() {
        val latest = base.copy(name = "Renamed", revision = "v2", songs = listOf(a, b, a, b))
        assertEquals(latest.copy(songs = listOf(b, a, b)), base.remove(0).reapply(base, latest))
    }

    @Test fun rulesMustBeCompleteAndYearBounded() {
        assertFalse(PlaylistCondition().valid)
        assertFalse(PlaylistCondition("year", "gte", "-3").valid)
        assertTrue(PlaylistCondition("year", "gte", "2000").valid)
    }
}
