package com.tuvima.library.core

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The room connection against a hand-written Tuvima Social socket and a hand-written Engine. */
class WatchTogetherChatClientTest {
    private var clock = 10_000L
    private val sockets = FakeChatSockets()
    private val sleeps = mutableListOf<Long>()
    private var seats = 0
    private var seatAnswer: () -> WatchTogetherCall<WatchTogetherChatSeat> = { WatchTogetherCall.Ok(chatSeat()) }
    private var held: String? = "pass-1"

    private fun newClient() = WatchTogetherChatClient(
        seats = {
            seats += 1
            seatAnswer()
        },
        pass = { held },
        sockets = sockets,
        nowMs = { clock },
        sleep = { sleeps.add(it) },
    )

    /** Starts the connection, opens the socket and lets the room say it joined. */
    private suspend fun joined(client: WatchTogetherChatClient): FakeChatSocket {
        val socket = connected(client)
        socket.says(joinedFrame())
        until("the room to be joined") { client.state.value.phase == WatchTogetherChatPhase.Joined }
        return socket
    }

    private suspend fun connected(client: WatchTogetherChatClient): FakeChatSocket {
        until("a socket") { sockets.opened.isNotEmpty() }
        val socket = sockets.last
        socket.opens()
        until("the join frame") { socket.sent.isNotEmpty() }
        return socket
    }

    @Test
    fun theFirstFrameCarriesTheSeatTicketAndTheChatPassAndTheRoomShowsTheServersNameAndWhoIsHere() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        val join = socket.sent.first()
        assertEquals("join", join.getString("t"))
        assertEquals("ticket-1", join.getString("ticket"))
        assertEquals("pass-1", join.getString("pass"))
        assertEquals("wss://social.example/v1/rooms", socket.address)
        assertEquals("Faruqi Library", client.state.value.heading)
        assertEquals(2, client.state.value.peopleHere)
        assertEquals("me-seat", client.state.value.ownSeat)
        job.cancelAndJoin()
    }

    @Test
    fun aLateJoinerSeesAnEmptyRoom() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        joined(client)
        assertTrue(client.state.value.rows.isEmpty())
        job.cancelAndJoin()
    }

    @Test
    fun aMessageIsListedWithTheNameAndOwnMessagesAreMarked() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says(saidFrame("jo-seat", "Jordan", "hello"))
        socket.says(saidFrame("me-seat", "Maya", "hi"))
        until("two rows") { client.state.value.rows.size == 2 }
        val (first, second) = client.state.value.rows
        assertEquals(WatchTogetherChatRow.Said("m-hello", "jo-seat", "Jordan", "hello", own = false), first)
        assertTrue((second as WatchTogetherChatRow.Said).own)
        job.cancelAndJoin()
    }

    @Test
    fun aMessageIsPlainTextExactlyAsSent() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says(saidFrame("jo-seat", "Jordan", "<b>see https://example.com</b>"))
        until("a row") { client.state.value.rows.isNotEmpty() }
        assertEquals("<b>see https://example.com</b>", (client.state.value.rows.single() as WatchTogetherChatRow.Said).text)
        job.cancelAndJoin()
    }

    @Test
    fun saySendsTheTrimmedTextAndAnotherWithinASecondIsHeldBack() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        assertEquals("sent", client.say("  hello  "))
        assertEquals("hello", socket.sent.last().getString("text"))
        clock += 500
        assertEquals("slow_down", client.say("again"))
        clock += 600
        assertEquals("sent", client.say("again"))
        job.cancelAndJoin()
    }

    @Test
    fun aMessageTooLongSaysTheLimitAsAQuietNoteAndIsNotSent() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        assertEquals("too_long", client.say("a".repeat(501)))
        assertEquals("A message can be up to 500 characters.", client.state.value.note)
        assertEquals(listOf("join"), socket.sentTypes())
        job.cancelAndJoin()
    }

    @Test
    fun sayingBeforeTheRoomIsJoinedSendsNothing() = runBlocking {
        val client = newClient()
        assertEquals("offline", client.say("hello"))
    }

    @Test
    fun aReactionIsNamedAfterThePersonAndFasterThanFiveASecondIsDropped() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says("""{"t":"reacted","seat":"jo-seat","r":"laugh","at":"t"}""")
        until("a reaction row") { client.state.value.rows.isNotEmpty() }
        assertEquals("Jordan reacted: Laugh", (client.state.value.rows.single() as WatchTogetherChatRow.Note).text)
        assertTrue(client.react("heart"))
        clock += 100
        assertFalse(client.react("wow"))
        clock += 200
        assertTrue(client.react("wow"))
        assertEquals(listOf("join", "react", "react"), socket.sentTypes())
        job.cancelAndJoin()
    }

    @Test
    fun anUnknownReactionIsNeverSent() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        assertFalse(client.react("angry"))
        assertEquals(listOf("join"), socket.sentTypes())
        job.cancelAndJoin()
    }

    @Test
    fun muteHidesEarlierAndLaterMessagesFromThatSeatForThisPersonOnlyAndUnmuteBringsBackOnlyWhatWasAlreadyThere() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says(saidFrame("jo-seat", "Jordan", "one"))
        until("a row") { client.state.value.rows.size == 1 }
        client.mute("jo-seat")
        assertTrue(client.state.value.rows.isEmpty())
        socket.says(saidFrame("jo-seat", "Jordan", "two"))
        socket.says(saidFrame("ki-seat", "Kim", "three"))
        until("Kim's row") { client.state.value.rows.size == 1 }
        assertEquals("Kim", (client.state.value.rows.single() as WatchTogetherChatRow.Said).name)
        client.unmute("jo-seat")
        // What was said while muted is not kept (as in the browser): there is no history to bring back.
        assertEquals(listOf("one", "three"), client.state.value.rows.map { (it as WatchTogetherChatRow.Said).text })
        assertEquals(listOf("join", "mute", "unmute"), socket.sentTypes())
        assertEquals("jo-seat", socket.sent[1].getString("who"))
        job.cancelAndJoin()
    }

    @Test
    fun blockKeepsASeatHiddenEvenAfterAMuteIsLifted() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says(saidFrame("jo-seat", "Jordan", "one"))
        until("a row") { client.state.value.rows.size == 1 }
        client.block("jo-seat")
        client.mute("jo-seat")
        client.unmute("jo-seat")
        assertTrue(client.state.value.rows.isEmpty())
        client.unblock("jo-seat")
        assertEquals(1, client.state.value.rows.size)
        assertTrue("block" in socket.sentTypes())
        assertTrue("unblock" in socket.sentTypes())
        job.cancelAndJoin()
    }

    @Test
    fun someoneComingOrGoingIsAQuietNoteAndOwnComingIsNot() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says("""{"t":"here","seat":"ki-seat","name":"Kim","joined":"t"}""")
        until("a note") { client.state.value.rows.isNotEmpty() }
        assertEquals("Kim joined", (client.state.value.rows.single() as WatchTogetherChatRow.Note).text)
        assertEquals(3, client.state.value.peopleHere)
        socket.says("""{"t":"left","seat":"ki-seat"}""")
        until("a second note") { client.state.value.rows.size == 2 }
        assertEquals("Kim left", (client.state.value.rows.last() as WatchTogetherChatRow.Note).text)
        assertEquals(2, client.state.value.peopleHere)
        job.cancelAndJoin()
    }

    @Test
    fun someoneTypingShowsForFourSecondsAndNeverForOneself() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says("""{"t":"typing","seat":"me-seat"}""")
        socket.says("""{"t":"typing","seat":"jo-seat"}""")
        until("typing") { client.state.value.typing != null }
        assertEquals("Jordan is typing", client.state.value.typing)
        client.expireTyping(clock + 3_999)
        assertEquals("Jordan is typing", client.state.value.typing)
        client.expireTyping(clock + 4_000)
        assertNull(client.state.value.typing)
        job.cancelAndJoin()
    }

    @Test
    fun typingIsToldToTheRoomAtMostEveryThreeSeconds() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        assertTrue(client.typing())
        clock += 2_000
        assertFalse(client.typing())
        clock += 1_000
        assertTrue(client.typing())
        assertEquals(listOf("join", "typing", "typing"), socket.sentTypes())
        job.cancelAndJoin()
    }

    @Test
    fun aMessageWhileThePanelIsNotShowingMarksNewMessagesUntilItIsShownAgain() = runBlocking {
        val client = newClient()
        client.setVisible(false)
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says(saidFrame("jo-seat", "Jordan", "psst"))
        until("unread") { client.state.value.unread }
        client.setVisible(true)
        assertFalse(client.state.value.unread)
        job.cancelAndJoin()
    }

    @Test
    fun aBusyChatServiceGetsANewTicketAndIsRetriedThreeTimesThenSaysChatIsUnavailable() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        repeat(4) { round ->
            until("socket ${round + 1}") { sockets.opened.size == round + 1 }
            sockets.last.opens()
            sockets.last.says("""{"t":"unavailable","reason":"try_later"}""")
        }
        job.join()
        assertEquals(4, seats)
        assertEquals(listOf(1_000L, 2_000L, 4_000L), sleeps)
        assertEquals(WatchTogetherChatPhase.Stopped, client.state.value.phase)
        assertEquals("Chat is unavailable", client.state.value.note)
        assertTrue(client.state.value.canRetry)
    }

    @Test
    fun notAllowedFullAndServerOffAreQuietNotesAndNeverRetried() = runBlocking {
        val expected = mapOf(
            "not_allowed" to "Chat is not open to you in this room.",
            "full" to "A chat room has 25 seats, and all of them are taken.",
            "server_off" to "Chat is not switched on for this server right now.",
        )
        for ((reason, sentence) in expected) {
            sockets.opened.clear()
            sleeps.clear()
            val client = newClient()
            val job = launch(Dispatchers.Default) { client.run() }
            connected(client).says("""{"t":"unavailable","reason":"$reason"}""")
            job.join()
            assertEquals(sentence, client.state.value.note)
            assertFalse(client.state.value.canRetry)
            assertTrue(sleeps.isEmpty())
            assertEquals(1, sockets.opened.size)
        }
    }

    @Test
    fun aConnectionThatDropsIsRetriedWithANewTicket() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val first = joined(client)
        first.drops()
        until("a second socket") { sockets.opened.size == 2 }
        assertEquals(2, seats)
        assertEquals(listOf(1_000L), sleeps)
        assertTrue(first.closed)
        job.cancelAndJoin()
    }

    @Test
    fun beingRemovedOrTheRoomClosingEndsQuietlyWithoutRetry() = runBlocking {
        for ((frame, sentence) in listOf(
            """{"t":"removed"}""" to "You were removed from chat.",
            """{"t":"closed"}""" to "The chat room has closed.",
        )) {
            sockets.opened.clear()
            val client = newClient()
            val job = launch(Dispatchers.Default) { client.run() }
            joined(client).says(frame)
            job.join()
            assertEquals(sentence, client.state.value.note)
            assertEquals(WatchTogetherChatPhase.Stopped, client.state.value.phase)
            assertFalse(client.state.value.canRetry)
        }
    }

    @Test
    fun withoutAChatPassTheEngineIsNotAskedForASeatAndTheStateSaysWhy() = runBlocking {
        held = null
        val client = newClient()
        client.run()
        assertEquals(0, seats)
        assertTrue(sockets.opened.isEmpty())
        assertTrue(client.state.value.needsPass)
        assertEquals(WatchTogetherChatPhase.Stopped, client.state.value.phase)
        assertNull(client.state.value.note)
    }

    @Test
    fun anEngineRefusalBecausePlanOrSignInIsHiddenSaysNothingAtAll() = runBlocking {
        for (code in listOf(WatchTogetherChatErrors.HIDDEN, WatchTogetherChatErrors.NOT_IN_PLAN)) {
            seatAnswer = { WatchTogetherCall.Refused(code, "x") }
            val client = newClient()
            client.run()
            assertNull(client.state.value.note)
            assertEquals(WatchTogetherChatPhase.Stopped, client.state.value.phase)
        }
    }

    @Test
    fun chatBeingOffForTheSessionIsSaidInPlainWords() = runBlocking {
        seatAnswer = { WatchTogetherCall.Refused(WatchTogetherChatErrors.CHAT_OFF, "x") }
        val client = newClient()
        client.run()
        assertEquals("Chat is off for this session.", client.state.value.note)
    }

    @Test
    fun anEngineThatCannotBeReachedIsRetriedLikeABusyChatService() = runBlocking {
        seatAnswer = { WatchTogetherCall.Down("down") }
        val client = newClient()
        client.run()
        assertEquals(4, seats)
        assertEquals("Chat is unavailable", client.state.value.note)
    }

    @Test
    fun anAddressThatIsNotAWebSocketIsNeverOpened() = runBlocking {
        seatAnswer = { WatchTogetherCall.Ok(chatSeat(address = "https://social.example/v1/rooms")) }
        val client = newClient()
        client.run()
        assertTrue(sockets.opened.isEmpty())
        assertEquals("Chat is unavailable", client.state.value.note)
    }

    @Test
    fun reportingSendsTheMessageAndReasonAndTheRoomConfirmsWithAQuietLine() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        assertTrue(client.report("m-1", "threat_of_violence", "he said so"))
        val frame = socket.sent.last()
        assertEquals("report", frame.getString("t"))
        assertEquals("m-1", frame.getString("messageId"))
        assertEquals("he said so", frame.getString("note"))
        socket.says("""{"t":"ok","for":"report"}""")
        until("the confirmation") { client.state.value.note == "Report sent." }
        job.cancelAndJoin()
    }

    @Test
    fun theRoomsErrorFramesAreQuietAndMostSayNothing() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says("""{"t":"error","code":"slow_down"}""")
        socket.says("""{"t":"error","code":"report_limit"}""")
        until("the report limit note") { client.state.value.note == "Too many reports for now. Try again later." }
        job.cancelAndJoin()
    }

    @Test
    fun leavingTellsTheRoomAndClosesTheSocketAndKeepsNothing() = runBlocking {
        val client = newClient()
        val job = launch(Dispatchers.Default) { client.run() }
        val socket = joined(client)
        socket.says(saidFrame("jo-seat", "Jordan", "hello"))
        until("a row") { client.state.value.rows.isNotEmpty() }
        job.cancelAndJoin()
        assertEquals("leave", socket.sent.last().getString("t"))
        assertTrue(socket.closed)
    }
}
