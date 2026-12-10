package com.tuvima.library.core

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The room connection's pure rules, the same as the Dashboard's `watch-together-chat.js` (contract 14.5 and 14.6). */
class WatchTogetherChatProtocolTest {
    @Test
    fun aSayIsTrimmedAndNeverEmpty() {
        assertEquals(ChatSayCheck.Ok("hello"), WatchTogetherChatProtocol.checkSay("  hello  ", null, 0L))
        assertEquals(ChatSayCheck.Refused("empty"), WatchTogetherChatProtocol.checkSay("   ", null, 0L))
        assertEquals(ChatSayCheck.Refused("empty"), WatchTogetherChatProtocol.checkSay(null, null, 0L))
    }

    @Test
    fun aSayOverFiveHundredCharactersIsRefusedAndExactlyFiveHundredIsNot() {
        assertEquals(ChatSayCheck.Refused("too_long"), WatchTogetherChatProtocol.checkSay("a".repeat(501), null, 0L))
        assertTrue(WatchTogetherChatProtocol.checkSay("a".repeat(500), null, 0L) is ChatSayCheck.Ok)
    }

    @Test
    fun aSayNeverGoesFasterThanOneASecond() {
        assertEquals(ChatSayCheck.Refused("slow_down"), WatchTogetherChatProtocol.checkSay("hi", 1_000L, 1_999L))
        assertTrue(WatchTogetherChatProtocol.checkSay("hi", 1_000L, 2_000L) is ChatSayCheck.Ok)
    }

    @Test
    fun retriesWaitOneTwoFourThenEightSecondsAtMost() {
        assertEquals(listOf(1_000L, 2_000L, 4_000L, 8_000L, 8_000L), (0..4).map { WatchTogetherChatProtocol.retryDelayMs(it) })
    }

    @Test
    fun aBusyChatServiceIsRetriedThreeTimesAndTheOtherReasonsNeverAreRetried() {
        assertEquals(ChatUnavailableDecision.Retry(1_000L), WatchTogetherChatProtocol.decideUnavailable("try_later", 0))
        assertEquals(ChatUnavailableDecision.Retry(4_000L), WatchTogetherChatProtocol.decideUnavailable("try_later", 2))
        assertEquals(ChatUnavailableDecision.Stop("try_later"), WatchTogetherChatProtocol.decideUnavailable("try_later", 3))
        for (reason in listOf("server_off", "full", "not_allowed")) {
            assertEquals(ChatUnavailableDecision.Stop(reason), WatchTogetherChatProtocol.decideUnavailable(reason, 0))
        }
        assertEquals(ChatUnavailableDecision.Stop("try_later"), WatchTogetherChatProtocol.decideUnavailable("something new", 0))
    }

    @Test
    fun aFrameThatIsNotJsonOrHasNoTypeIsIgnored() {
        assertNull(WatchTogetherChatProtocol.parseFrame("not json"))
        assertNull(WatchTogetherChatProtocol.parseFrame("""{"x":1}"""))
        assertNull(WatchTogetherChatProtocol.parseFrame("""{"t":5}"""))
        assertNull(WatchTogetherChatProtocol.parseFrame(""))
        assertNull(WatchTogetherChatProtocol.parseFrame("a".repeat(WatchTogetherChatLimits.FRAME_BYTES * 4 + 1)))
        assertEquals("said", WatchTogetherChatProtocol.parseFrame("""{"t":"said","seat":"a"}""")?.optString("t"))
    }

    @Test
    fun aFrameOverFourKilobytesIsNeverSent() {
        assertNull(WatchTogetherChatProtocol.sayFrame("é".repeat(2_100)))
        assertNotNull(WatchTogetherChatProtocol.sayFrame("é".repeat(400)))
    }

    @Test
    fun theJoinFrameCarriesTheTicketAndThePass() {
        val frame = JSONObject(WatchTogetherChatProtocol.joinFrame("ticket-1", "pass-1")!!)
        assertEquals("join", frame.getString("t"))
        assertEquals("ticket-1", frame.getString("ticket"))
        assertEquals("pass-1", frame.getString("pass"))
    }

    @Test
    fun aReportCutsItsNoteUntilTheWholeFrameFitsInFourKilobytes() {
        val frame = WatchTogetherChatProtocol.reportFrame("m1", "illegal_content", "é".repeat(1_000))!!
        assertTrue(WatchTogetherChatProtocol.byteLength(frame) <= WatchTogetherChatLimits.FRAME_BYTES)
        val parsed = JSONObject(frame)
        assertEquals("report", parsed.getString("t"))
        assertEquals("m1", parsed.getString("messageId"))
        assertTrue(parsed.getString("note").isNotEmpty())
    }

    @Test
    fun aReportWithoutANoteHasNoNoteField() {
        assertFalse(JSONObject(WatchTogetherChatProtocol.reportFrame("m1", "child_safety", "  ")!!).has("note"))
    }

    @Test
    fun aReportWithAnUnknownReasonOrNoMessageIsRefused() {
        assertNull(WatchTogetherChatProtocol.reportFrame("m1", "rude", null))
        assertNull(WatchTogetherChatProtocol.reportFrame("", "child_safety", null))
        assertNull(WatchTogetherChatProtocol.reportFrame(null, "child_safety", null))
    }

    @Test
    fun onlyTheFourReactionsAreSent() {
        assertEquals("laugh", JSONObject(WatchTogetherChatProtocol.reactFrame("laugh")!!).getString("r"))
        assertNull(WatchTogetherChatProtocol.reactFrame("angry"))
    }

    @Test
    fun onlyWebSocketAddressesAreOpened() {
        assertTrue(WatchTogetherChatProtocol.isSocketAddress("wss://social.example/v1/rooms"))
        assertTrue(WatchTogetherChatProtocol.isSocketAddress("ws://localhost:5230/v1/rooms"))
        assertFalse(WatchTogetherChatProtocol.isSocketAddress("https://social.example/v1/rooms"))
        assertFalse(WatchTogetherChatProtocol.isSocketAddress("javascript:alert(1)"))
        assertFalse(WatchTogetherChatProtocol.isSocketAddress(null))
        assertFalse(WatchTogetherChatProtocol.isSocketAddress("wss://a b"))
    }

    @Test
    fun muteAndBlockFramesNameTheSeat() {
        val frame = JSONObject(WatchTogetherChatProtocol.whoFrame("block", "jo-seat")!!)
        assertEquals("block", frame.getString("t"))
        assertEquals("jo-seat", frame.getString("who"))
        assertNull(WatchTogetherChatProtocol.whoFrame("ban", "jo-seat"))
    }
}
