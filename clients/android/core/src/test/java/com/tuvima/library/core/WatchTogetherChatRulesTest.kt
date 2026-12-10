package com.tuvima.library.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** What the phone's sheet, the tablet's docked panel and the television's overlay draw (spec watch-together-v5 section 5). */
class WatchTogetherChatRulesTest {
    private fun ui(
        status: WatchTogetherChatStatus? = chatStatus(),
        agreed: Boolean = true,
        signIn: ChatSignInState = ChatSignInState.None,
        room: WatchTogetherChatRoomState = WatchTogetherChatRoomState(),
        passEnded: Boolean = false,
    ) = WatchTogetherChatUiState(status = status, card = chatCard(agreed), signIn = signIn, room = room, passEnded = passEnded)

    @Test
    fun aLocallySignedInPersonSeesNothingAboutChatOnAnyScreen() {
        val hidden = ui(status = chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.HIDDEN), passEnded = true)
        assertEquals(ChatPanelKind.Nothing, WatchTogetherChatRules.panelKind(hidden))
        assertFalse(WatchTogetherChatRules.showChatButton(hidden))
        assertFalse(WatchTogetherChatRules.showPassEnded(hidden))
        assertFalse(TvChatRules.showTool(hidden))
        assertTrue(TvChatRules.stripRows(hidden).isEmpty())
        assertEquals(null, TvChatRules.statusLine(hidden))
        val tools = listOf(TvTool("speed", "Speed"))
        assertEquals(tools, TvChatRules.tools(tools, hidden))
    }

    @Test
    fun theCardComesFirstThenTheSwitchThenTheCodeThenTheRoom() {
        assertEquals(ChatPanelKind.Card, WatchTogetherChatRules.panelKind(ui(agreed = false)))
        assertEquals(ChatPanelKind.Off, WatchTogetherChatRules.panelKind(ui(status = chatStatus(on = false, reason = WatchTogetherChatReasons.OFF))))
        assertEquals(ChatPanelKind.SignIn, WatchTogetherChatRules.panelKind(ui(signIn = ChatSignInState.Starting)))
        assertEquals(ChatPanelKind.Room, WatchTogetherChatRules.panelKind(ui()))
    }

    @Test
    fun theCardIsNotDrawnUntilTheEngineHasGivenItsWording() {
        val noCard = WatchTogetherChatUiState(status = chatStatus(), card = null)
        assertEquals(ChatPanelKind.Nothing, WatchTogetherChatRules.panelKind(noCard))
    }

    @Test
    fun aTabletDocksThePanelAndAPhoneUsesASheet() {
        assertFalse(WatchTogetherChatRules.docked(411))
        assertFalse(WatchTogetherChatRules.docked(599))
        assertTrue(WatchTogetherChatRules.docked(600))
        assertTrue(WatchTogetherChatRules.docked(1280))
    }

    @Test
    fun theQuietPassLineIsOnlyForSomeoneWhoAgreedToChat() {
        assertTrue(WatchTogetherChatRules.showPassEnded(ui(passEnded = true)))
        assertFalse(WatchTogetherChatRules.showPassEnded(ui(agreed = false, passEnded = true)))
    }

    @Test
    fun aTelevisionOffersTheChatToolOnlyWhileChatIsOnAndPutsItBeforeLeave() {
        val tools = listOf(TvTool("speed", "Speed"), TvTool(TvTogetherRules.LEAVE_TOOL_KEY, TvTogetherRules.LEAVE_TOOL_LABEL))
        val withChat = TvChatRules.tools(tools, ui())
        assertEquals(listOf("speed", TvChatRules.CHAT_TOOL_KEY, TvTogetherRules.LEAVE_TOOL_KEY), withChat.map { it.key })
        assertEquals(tools, TvChatRules.tools(tools, ui(status = chatStatus(on = false, reason = WatchTogetherChatReasons.OFF))))
        assertEquals(withChat, TvChatRules.tools(withChat, ui()))
    }

    @Test
    fun theTelevisionsStripShowsOnlyTheLatestLinesAndOnlyWhileInTheRoomAndNeverATextBox() {
        val rows = (1..6).map { WatchTogetherChatRow.Said("m$it", "s", "Jordan", "line $it", own = false) }
        val joined = ui(room = WatchTogetherChatRoomState(phase = WatchTogetherChatPhase.Joined, rows = rows))
        assertEquals(listOf("line 3", "line 4", "line 5", "line 6"), TvChatRules.stripRows(joined).map { (it as WatchTogetherChatRow.Said).text })
        assertTrue(TvChatRules.stripRows(ui(room = WatchTogetherChatRoomState(phase = WatchTogetherChatPhase.Connecting, rows = rows))).isEmpty())
        assertTrue(TvChatRules.stripRows(ui(agreed = false, room = WatchTogetherChatRoomState(phase = WatchTogetherChatPhase.Joined, rows = rows))).isEmpty())
    }

    @Test
    fun aTelevisionSaysChatIsPausedOrUnavailableQuietlyForAPersonWhoAgreed() {
        val paused = ui(status = chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.NOT_IN_PLAN))
        assertEquals("Chat is paused", TvChatRules.statusLine(paused))
        val unavailable = ui(status = chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.UNAVAILABLE))
        assertEquals("Chat is unavailable", TvChatRules.statusLine(unavailable))
        assertEquals(null, TvChatRules.statusLine(ui(agreed = false, status = chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.NOT_IN_PLAN))))
        assertEquals("Chat on your phone", WatchTogetherChatWording.CHAT_ON_PHONE)
    }
}

/** The television's chat overlay: the remote moves along a short row of buttons. */
class TvChatOverlayTest {
    private fun ui(
        status: WatchTogetherChatStatus? = chatStatus(),
        agreed: Boolean = true,
        signIn: ChatSignInState = ChatSignInState.None,
    ) = WatchTogetherChatUiState(status = status, card = chatCard(agreed), signIn = signIn)

    @Test
    fun theCardOffersChatAndNotNow() {
        assertEquals(listOf(TvChatButton.Accept, TvChatButton.Decline), TvChatRules.overlayButtons(ui(agreed = false)))
    }

    @Test
    fun theRoomOffersTheFourReactionsAndCloseButNoTextBox() {
        val buttons = TvChatRules.overlayButtons(ui())
        assertEquals(listOf("laugh", "wow", "heart", "sad"), buttons.filterIsInstance<TvChatButton.React>().map { it.code })
        assertEquals(TvChatButton.Close, buttons.last())
        assertEquals(5, buttons.size)
    }

    @Test
    fun theCodeScreenOffersANewCodeOnlyAfterTheLastOneRanOut() {
        assertEquals(listOf(TvChatButton.Close), TvChatRules.overlayButtons(ui(signIn = ChatSignInState.Starting)))
        assertEquals(listOf(TvChatButton.NewCode, TvChatButton.Close), TvChatRules.overlayButtons(ui(signIn = ChatSignInState.Expired)))
    }

    @Test
    fun aPausedOrUnavailableChatOffersOnlyClose() {
        val paused = ui(status = chatStatus(available = false, on = false, reason = WatchTogetherChatReasons.NOT_IN_PLAN))
        assertEquals(listOf(TvChatButton.Close), TvChatRules.overlayButtons(paused))
    }

    @Test
    fun theArrowsMoveAlongTheButtonsAndStopAtTheEnds() {
        assertEquals(1, TvChatRules.moveFocus(0, TvKeyAction.Right, 5))
        assertEquals(4, TvChatRules.moveFocus(4, TvKeyAction.Right, 5))
        assertEquals(0, TvChatRules.moveFocus(0, TvKeyAction.Left, 5))
        assertEquals(2, TvChatRules.moveFocus(3, TvKeyAction.Up, 5))
        assertEquals(3, TvChatRules.moveFocus(3, TvKeyAction.Select, 5))
        assertEquals(0, TvChatRules.moveFocus(3, TvKeyAction.Right, 0))
    }
}
