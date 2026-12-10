package com.tuvima.library.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The chat wire shapes, written the way the Engine's contract (WatchTogetherChatContracts.cs) serializes them. */
class WatchTogetherChatModelsTest {
    @Test
    fun aStatusReadsEveryFieldTheAppUses() {
        val status = parseWatchTogetherChatStatus(
            JSONObject(
                """{"sessionId":"s1","available":true,"on":true,"reason":null,"heading":"Faruqi Library","caps":{"people":25,"chars":500,"rooms":3},"extra":1}""",
            ),
        )
        assertEquals("s1", status.sessionId)
        assertTrue(status.available)
        assertTrue(status.on)
        assertNull(status.reason)
        assertEquals("Faruqi Library", status.heading)
        assertEquals(WatchTogetherChatCaps(25, 500, 3), status.caps)
        assertFalse(status.hidden)
    }

    @Test
    fun aStatusReadsTheTuvimaIdAddressAndClientIdWhenTheEngineGivesBoth() {
        val status = parseWatchTogetherChatStatus(
            JSONObject("""{"sessionId":"s1","available":true,"on":true,"tuvimaIdAddress":"https://id.example/","tuvimaIdClientId":"tuvima-library"}"""),
        )
        assertEquals(TuvimaIdAddress("https://id.example/", "tuvima-library"), status.tuvimaId)
    }

    @Test
    fun aStatusWithNullOrOnlyHalfOfTheTuvimaIdPairHasNoAddress() {
        val none = parseWatchTogetherChatStatus(
            JSONObject("""{"sessionId":"s1","available":true,"on":true,"tuvimaIdAddress":null,"tuvimaIdClientId":null}"""),
        )
        assertNull(none.tuvimaId)
        val half = parseWatchTogetherChatStatus(JSONObject("""{"sessionId":"s1","available":true,"on":true,"tuvimaIdAddress":"https://id.example/"}"""))
        assertNull(half.tuvimaId)
    }

    @Test
    fun aHiddenStatusIsHiddenWhateverElseItSays() {
        val status = parseWatchTogetherChatStatus(JSONObject("""{"sessionId":"s1","available":false,"on":false,"reason":"hidden"}"""))
        assertTrue(status.hidden)
        assertEquals(WatchTogetherChatCaps(), status.caps)
    }

    @Test
    fun aSeatReadsTheTicketTheAddressAndTheOwnSeat() {
        val seat = parseWatchTogetherChatSeat(
            JSONObject("""{"ticket":"t","address":"wss://social.example/v1/rooms","heading":"H","seat":"abc","expiresAtUtc":"2026-12-10T10:02:00+00:00","caps":{"people":25,"chars":500,"rooms":3}}"""),
        )
        assertEquals("t", seat.ticket)
        assertEquals("wss://social.example/v1/rooms", seat.address)
        assertEquals("abc", seat.seat)
        assertEquals("H", seat.heading)
    }

    @Test
    fun theCardReadsItsWordingAndTheProfilesAnswer() {
        val card = parseWatchTogetherChatCard(
            JSONObject("""{"title":"Before you chat","points":["One","Two","Three"],"accept":"Chat","decline":"Not now","agreed":true}"""),
        )
        assertEquals("Before you chat", card.title)
        assertEquals(listOf("One", "Two", "Three"), card.points)
        assertEquals("Chat", card.accept)
        assertEquals("Not now", card.decline)
        assertTrue(card.agreed)
    }

    @Test
    fun theBodiesUseTheEnginesNames() {
        assertEquals("""{"on":true}""", watchTogetherChatSwitchBody(true).toString())
        assertEquals("""{"agreed":false}""", watchTogetherChatCardBody(false).toString())
    }

    @Test
    fun theChatRoutesAreUnderTheWatchTogetherRoutes() {
        assertEquals("/api/v1/watch-together/sessions/s1/chat", ClientRoutes.watchTogetherChat("s1"))
        assertEquals("/api/v1/watch-together/sessions/s1/chat/seat", ClientRoutes.watchTogetherChatSeat("s1"))
        assertEquals("/api/v1/watch-together/chat/card", ClientRoutes.WATCH_TOGETHER_CHAT_CARD)
    }

    @Test
    fun aNoteForAnEngineRefusalNeverMentionsTuvimaIdForALocalSignIn() {
        val caps = WatchTogetherChatCaps()
        assertNull(WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.HIDDEN, caps))
        assertNull(WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.NOT_IN_PLAN, caps))
        assertEquals("Chat is off for this session.", WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.CHAT_OFF, caps))
        assertEquals(
            "This server can have 3 chat rooms open at once, and they are all in use.",
            WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.ROOM_LIMIT, caps),
        )
    }
}
