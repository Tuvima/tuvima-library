package com.tuvima.library.core

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The app's chat for one room, against a hand-written Engine, Tuvima ID and Tuvima Social. */
class WatchTogetherChatControllerTest {
    private val engine = FakeChatEngine()
    private val sockets = FakeChatSockets()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var clock = 1_000_000L
    private val pass = ChatPassHolder { clock }

    /** What Tuvima ID does with a code: the test says when and how the person answers. */
    private var approval = CompletableDeferred<DeviceSignInResult>()
    private var signInStarts = 0
    private var idReachable = true

    private val idHttp = object : TuvimaIdHttp {
        override suspend fun get(url: String) = TuvimaIdReply(
            200,
            """{"device_authorization_endpoint":"https://id.example/connect/device","token_endpoint":"https://id.example/connect/token"}""",
        )

        override suspend fun postForm(url: String, fields: Map<String, String>): TuvimaIdReply {
            if (url.endsWith("/device")) {
                signInStarts += 1
                return if (idReachable) {
                    TuvimaIdReply(200, """{"device_code":"d","user_code":"KQ7M-4TXD","verification_uri":"https://id.example/link","expires_in":600,"interval":1}""")
                } else {
                    TuvimaIdReply(503, "")
                }
            }
            return when (val answer = approval.await()) {
                is DeviceSignInResult.Approved -> TuvimaIdReply(200, """{"access_token":"${answer.pass}","expires_in":21600}""")
                else -> TuvimaIdReply(400, """{"error":"access_denied"}""")
            }
        }
    }

    private fun controller(withSignIn: Boolean = true) = WatchTogetherChatController(
        api = engine,
        pass = pass,
        deviceSignIn = if (withSignIn) TuvimaIdDeviceSignIn(idHttp, TuvimaIdAddress("https://id.example/", "tuvima-library"), { clock }, { }) else null,
        sockets = sockets,
        scope = scope,
        nowMs = { clock },
        sleep = { },
    )

    /** A chat that only learns where Tuvima ID is from the Engine's chat status (the way the apps build it). */
    private fun statusAddressController() = WatchTogetherChatController(
        api = engine,
        pass = pass,
        deviceSignIn = null,
        sockets = sockets,
        scope = scope,
        nowMs = { clock },
        sleep = { },
        signInAt = { TuvimaIdDeviceSignIn(idHttp, it, { clock }, { }) },
    )

    @After
    fun tearDown() = scope.cancel()

    @Test
    fun aLocalSignInIsHiddenAndGetsNothingNotEvenTheCard() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.HIDDEN))
        val chat = controller()
        chat.follow("session-1")
        val ui = chat.state.value
        assertTrue(ui.hidden)
        assertFalse(WatchTogetherChatRules.showChatButton(ui))
        assertEquals(ChatPanelKind.Nothing, WatchTogetherChatRules.panelKind(ui))
        assertNull(ui.shownNote)
        assertEquals(listOf("status"), engine.calls)
    }

    @Test
    fun anEngineThatCannotBeAskedLeavesChatOutAndPlaybackAlone() = runBlocking {
        engine.status = WatchTogetherCall.Down("down")
        val chat = controller()
        chat.follow("session-1")
        assertTrue(chat.state.value.hidden)
        assertEquals(ChatPanelKind.Nothing, WatchTogetherChatRules.panelKind(chat.state.value))
    }

    @Test
    fun theChatButtonShowsWhenChatIsAvailableEvenIfOffForTheSession() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(on = false, reason = WatchTogetherChatReasons.OFF))
        val chat = controller()
        chat.follow("session-1")
        assertTrue(WatchTogetherChatRules.showChatButton(chat.state.value))
        assertFalse(chat.state.value.isOn)
    }

    @Test
    fun theFirstTimeAProfileOpensChatItSeesTheCardFromTheEngineAndNothingConnects() = runBlocking {
        engine.card = chatCard(agreed = false)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        assertEquals(ChatPanelKind.Card, WatchTogetherChatRules.panelKind(chat.state.value))
        assertEquals("Before you chat", chat.state.value.card?.title)
        assertFalse("seat" in engine.calls)
        assertTrue(sockets.opened.isEmpty())
    }

    @Test
    fun notNowClosesThePanelAndRecordsNothing() = runBlocking {
        engine.card = chatCard(agreed = false)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        chat.declineCard()
        assertFalse(chat.state.value.panelOpen)
        assertTrue(engine.calls.none { it.startsWith("agree") })
        assertFalse(chat.state.value.agreed)
    }

    @Test
    fun chatOnTheCardIsKeptOnTheEngineSoOtherDevicesDoNotAskAgain() = runBlocking {
        engine.card = chatCard(agreed = false)
        pass.set("pass-1", clock + 21_600_000L)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        chat.acceptCard()
        assertTrue(chat.state.value.agreed)
        assertEquals(1, engine.calls.count { it == "agree:true" })
        until("a socket") { sockets.opened.isNotEmpty() }
        // Another device of the same profile reads the same answer and shows no card.
        val other = controller()
        other.follow("session-1")
        assertTrue(other.state.value.agreed)
    }

    @Test
    fun aYesTheEngineDidNotRecordIsNotTakenAsAYes() = runBlocking {
        engine.card = chatCard(agreed = false)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        engine.cardDown = true
        chat.acceptCard()
        assertFalse(chat.state.value.agreed)
        assertEquals("Chat is unavailable", chat.state.value.shownNote)
    }

    @Test
    fun anAgreedPersonWithAChatPassJoinsTheRoomWhenTheyOpenChat() = runBlocking {
        pass.set("pass-1", clock + 21_600_000L)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("a socket") { sockets.opened.isNotEmpty() }
        sockets.last.opens()
        until("the join") { sockets.last.sent.isNotEmpty() }
        sockets.last.says(joinedFrame())
        until("joined") { chat.state.value.joined }
        assertEquals("Faruqi Library", chat.state.value.heading)
        assertEquals(ChatPanelKind.Room, WatchTogetherChatRules.panelKind(chat.state.value))
        assertEquals("sent", chat.say("hello"))
        assertEquals("hello", sockets.last.sent.last().getString("text"))
    }

    @Test
    fun withoutAChatPassTheDeviceSignInCodeIsShownAndApprovalJoinsTheRoom() = runBlocking {
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("the code") { chat.state.value.signIn is ChatSignInState.Code }
        assertEquals(ChatPanelKind.SignIn, WatchTogetherChatRules.panelKind(chat.state.value))
        assertEquals("KQ7M-4TXD", (chat.state.value.signIn as ChatSignInState.Code).code.userCode)
        assertTrue(sockets.opened.isEmpty())
        approval.complete(DeviceSignInResult.Approved("the-pass", 0))
        until("a socket") { sockets.opened.isNotEmpty() }
        sockets.last.opens()
        until("the join") { sockets.last.sent.isNotEmpty() }
        assertEquals("the-pass", sockets.last.sent.first().getString("pass"))
        assertEquals(ChatSignInState.None, chat.state.value.signIn)
        assertEquals("the-pass", pass.current())
    }

    @Test
    fun aCodeThatIsRefusedOffersANewOneAndNeverTouchesPlayback() = runBlocking {
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("the code") { chat.state.value.signIn is ChatSignInState.Code }
        approval.complete(DeviceSignInResult.Denied)
        until("expired") { chat.state.value.signIn == ChatSignInState.Expired }
        approval = CompletableDeferred()
        chat.newCode()
        until("a new code") { chat.state.value.signIn is ChatSignInState.Code }
        assertEquals(2, signInStarts)
    }

    @Test
    fun anAppThatCannotReachTuvimaIdSaysChatIsUnavailableInsteadOfACode() = runBlocking {
        idReachable = false
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("unavailable") { chat.state.value.signIn == ChatSignInState.Unavailable }
        val noAddress = controller(withSignIn = false)
        noAddress.follow("session-1")
        noAddress.openPanel()
        assertEquals(ChatSignInState.Unavailable, noAddress.state.value.signIn)
    }

    @Test
    fun theTuvimaIdAddressFromTheChatStatusStartsTheDeviceSignIn() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(tuvimaIdAddress = "https://id.example/", tuvimaIdClientId = "tuvima-library"))
        val chat = statusAddressController()
        chat.follow("session-1")
        chat.openPanel()
        until("the code") { chat.state.value.signIn is ChatSignInState.Code }
        assertEquals("KQ7M-4TXD", (chat.state.value.signIn as ChatSignInState.Code).code.userCode)
    }

    @Test
    fun aStatusWithoutTheAddressKeepsChatUnavailableInsteadOfACode() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(tuvimaIdAddress = "https://id.example/", tuvimaIdClientId = null))
        val chat = statusAddressController()
        chat.follow("session-1")
        chat.openPanel()
        assertEquals(ChatSignInState.Unavailable, chat.state.value.signIn)
        assertEquals(0, signInStarts)
    }

    @Test
    fun theLatestAddressIsKeptWhenALaterStatusLeavesItOut() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(tuvimaIdAddress = "https://id.example/", tuvimaIdClientId = "tuvima-library"))
        val chat = statusAddressController()
        chat.follow("session-1")
        engine.status = WatchTogetherCall.Ok(chatStatus())
        chat.refresh()
        chat.openPanel()
        until("the code") { chat.state.value.signIn is ChatSignInState.Code }
    }

    @Test
    fun whenTheSixHourPassEndsTheQuietLineAppearsAndTheRoomIsLeftAlone() = runBlocking {
        pass.set("pass-1", clock + 1_000L)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("a socket") { sockets.opened.isNotEmpty() }
        sockets.last.opens()
        until("the join") { sockets.last.sent.isNotEmpty() }
        sockets.last.says(joinedFrame())
        until("joined") { chat.state.value.joined }
        chat.tick()
        assertFalse(chat.state.value.passEnded)
        clock += 2_000L
        chat.tick()
        assertTrue(chat.state.value.passEnded)
        assertTrue(WatchTogetherChatRules.showPassEnded(chat.state.value))
        // The connection and the film are untouched; the person is offered the code to sign in again.
        assertTrue(chat.state.value.joined)
        until("the code") { chat.state.value.signIn is ChatSignInState.Code }
    }

    @Test
    fun noQuietLineIsShownToAPersonWhoNeverHeldAPass() = runBlocking {
        val chat = controller()
        chat.follow("session-1")
        chat.tick()
        assertFalse(chat.state.value.passEnded)
        assertFalse(WatchTogetherChatRules.showPassEnded(chat.state.value))
    }

    @Test
    fun aLapsedPlanIsAQuietChatIsPausedForAPersonWhoAgreedAndNothingForAnyoneElse() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.NOT_IN_PLAN))
        val agreed = controller()
        agreed.follow("session-1")
        assertEquals(ChatPanelKind.Paused, WatchTogetherChatRules.panelKind(agreed.state.value))
        assertFalse(WatchTogetherChatRules.showChatButton(agreed.state.value))

        engine.card = chatCard(agreed = false)
        val newcomer = controller()
        newcomer.follow("session-1")
        assertEquals(ChatPanelKind.Nothing, WatchTogetherChatRules.panelKind(newcomer.state.value))
    }

    @Test
    fun chatBeingUnreachableIsAQuietLineForAPersonWhoAgreed() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.UNAVAILABLE))
        val chat = controller()
        chat.follow("session-1")
        assertEquals(ChatPanelKind.Unavailable, WatchTogetherChatRules.panelKind(chat.state.value))
    }

    @Test
    fun turningChatOffClosesTheRoomAndKeepsNoMessages() = runBlocking {
        pass.set("pass-1", clock + 21_600_000L)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("a socket") { sockets.opened.isNotEmpty() }
        sockets.last.opens()
        until("the join") { sockets.last.sent.isNotEmpty() }
        sockets.last.says(joinedFrame())
        sockets.last.says(saidFrame("jo-seat", "Jordan", "hello"))
        until("a row") { chat.state.value.room.rows.isNotEmpty() }
        chat.setChat(false)
        assertFalse(chat.state.value.started)
        assertTrue(chat.state.value.room.rows.isEmpty())
        until("the socket closed") { sockets.last.closed }
        assertEquals(ChatPanelKind.Off, WatchTogetherChatRules.panelKind(chat.state.value))
    }

    @Test
    fun theSwitchSaysWhyWhenTheEngineRefusesIt() = runBlocking {
        engine.status = WatchTogetherCall.Ok(chatStatus(on = false, reason = WatchTogetherChatReasons.OFF))
        val chat = controller()
        chat.follow("session-1")
        val refusing = object : WatchTogetherChatApi by engine {
            override suspend fun setChat(sessionId: String, on: Boolean) =
                WatchTogetherCall.Refused(WatchTogetherChatErrors.ROOM_LIMIT, "x")
        }
        val other = WatchTogetherChatController(refusing, pass, null, sockets, scope, { clock }, { })
        other.follow("session-1")
        other.setChat(true)
        assertEquals("This server can have 3 chat rooms open at once, and they are all in use.", other.state.value.shownNote)
    }

    @Test
    fun leavingTheSessionLeavesTheChatRoomToo() = runBlocking {
        pass.set("pass-1", clock + 21_600_000L)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("a socket") { sockets.opened.isNotEmpty() }
        sockets.last.opens()
        until("the join") { sockets.last.sent.isNotEmpty() }
        sockets.last.says(joinedFrame())
        until("joined") { chat.state.value.joined }
        chat.follow(null)
        until("left") { sockets.last.closed }
        assertTrue(sockets.last.sentTypes().contains("leave"))
        assertTrue(chat.state.value.hidden)
    }

    @Test
    fun theMenuMutesBlocksAndReportsOneMessageThroughTheRoomOnly() = runBlocking {
        pass.set("pass-1", clock + 21_600_000L)
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        until("a socket") { sockets.opened.isNotEmpty() }
        sockets.last.opens()
        until("the join") { sockets.last.sent.isNotEmpty() }
        sockets.last.says(joinedFrame())
        sockets.last.says(saidFrame("jo-seat", "Jordan", "hello", id = "m1"))
        until("a row") { chat.state.value.room.rows.isNotEmpty() }

        chat.openMenu("m1", "jo-seat", "Jordan")
        chat.toggleMute(chat.state.value.menu!!)
        assertNull(chat.state.value.menu)
        assertTrue("jo-seat" in chat.state.value.room.mutedSeats)
        assertTrue(chat.state.value.room.rows.isEmpty())
        chat.openMenu("m1", "jo-seat", "Jordan")
        chat.toggleMute(chat.state.value.menu!!)
        assertTrue("jo-seat" !in chat.state.value.room.mutedSeats)

        chat.openMenu("m1", "jo-seat", "Jordan")
        chat.beginReport()
        assertTrue(chat.state.value.reporting)
        chat.sendReport("illegal_content", "note")
        assertNull(chat.state.value.menu)
        val report = sockets.last.sent.last()
        assertEquals("report", report.getString("t"))
        assertEquals("m1", report.getString("messageId"))
        // Nothing about the message went to the Engine.
        assertTrue(engine.calls.none { it.contains("report") || it.contains("hello") })
        assertNotNull(report)
    }

    @Test
    fun aNewRoomStartsChatFromNothing() = runBlocking {
        val chat = controller()
        chat.follow("session-1")
        chat.openPanel()
        chat.follow("session-2")
        assertFalse(chat.state.value.panelOpen)
        assertEquals(2, engine.calls.count { it == "status" })
    }
}
