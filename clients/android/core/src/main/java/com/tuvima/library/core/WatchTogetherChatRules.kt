package com.tuvima.library.core

// What the chat screens draw, decided from the controller's state (spec watch-together-v5 section 5): the phone's sheet, the tablet's docked
// panel and the television's overlay all ask the same question, so it is answered once, here, with no screen types, and unit-tested.

/** What the chat panel shows. */
enum class ChatPanelKind {
    /** Nothing about chat is drawn: not a button, a card, a line or a reaction row (a local sign-in, or the Engine has not answered). */
    Nothing,

    /** The first-use card "Before you chat" (Chat / Not now). */
    Card,

    /** "Chat is paused": the plan that covers chat has ended, for a person who had agreed. */
    Paused,

    /** "Chat is unavailable", for a person who had agreed. */
    Unavailable,

    /** Agreed, chat available but off for this session: the switch and "Chat is off for this session." */
    Off,

    /** On, but this app holds no chat pass: the device sign-in code (D38). */
    SignIn,

    /** In the room (or joining it). */
    Room,
}

object WatchTogetherChatRules {
    fun panelKind(ui: WatchTogetherChatUiState): ChatPanelKind = when {
        ui.hidden -> ChatPanelKind.Nothing
        ui.showPaused -> ChatPanelKind.Paused
        ui.showUnavailable -> ChatPanelKind.Unavailable
        !ui.canChat -> ChatPanelKind.Nothing
        // The card's wording comes from the Engine; until it has answered there is nothing to show and nothing to agree to.
        !ui.agreed -> if (ui.card != null) ChatPanelKind.Card else ChatPanelKind.Nothing
        !ui.isOn -> ChatPanelKind.Off
        ui.signIn != ChatSignInState.None -> ChatPanelKind.SignIn
        else -> ChatPanelKind.Room
    }

    /** The Chat button on the phone's and tablet's strip: only when chat is not hidden and the server can offer it (spec v5 D36). */
    fun showChatButton(ui: WatchTogetherChatUiState): Boolean = ui.canChat

    /** The quiet "Sign in again to keep chatting" line (D37): a person who is in chat and whose pass ended. Playback is never touched. */
    fun showPassEnded(ui: WatchTogetherChatUiState): Boolean = !ui.hidden && ui.passEnded && ui.agreed

    /** Wide screens (tablets) dock the panel at the side; a phone shows a sheet over the player (spec v5 section 5). */
    fun docked(screenWidthDp: Int): Boolean = screenWidthDp >= TABLET_MIN_DP

    /** The Dashboard's breakpoint for a tablet (design tokens `deviceMediumMin`). */
    const val TABLET_MIN_DP = 600
}

/**
 * Chat on Android TV (spec v5 WP10, D25): the television reads and reacts, it never writes ("Chat on your phone"). Everything about it is
 * decided by the Engine's chat status: a television that was not paired with Tuvima ID gets `hidden` and so gets nothing at all.
 */
object TvChatRules {
    /** The key of the tool-row entry that opens the chat overlay. */
    const val CHAT_TOOL_KEY = "together-chat"

    const val CHAT_TOOL_LABEL = "Chat"

    /** How many of the latest messages the strip over the picture shows. */
    const val STRIP_ROWS = 4

    /** The Chat tool is offered only while chat is on for the room and not hidden. */
    fun showTool(ui: WatchTogetherChatUiState): Boolean = !ui.hidden && ui.isOn

    /** The tool row with "Chat" put before "Leave Watch together" (which stays last). */
    fun tools(tools: List<TvTool>, ui: WatchTogetherChatUiState): List<TvTool> {
        if (!showTool(ui) || tools.any { it.key == CHAT_TOOL_KEY }) return tools
        val leave = tools.indexOfFirst { it.key == TvTogetherRules.LEAVE_TOOL_KEY }
        val entry = TvTool(CHAT_TOOL_KEY, CHAT_TOOL_LABEL)
        return if (leave < 0) tools + entry else tools.take(leave) + entry + tools.drop(leave)
    }

    /** The read-only strip over the picture: the latest few lines, only while in the room and agreed. Never a text box. */
    fun stripRows(ui: WatchTogetherChatUiState): List<WatchTogetherChatRow> =
        if (!ui.hidden && ui.agreed && ui.joined) ui.room.rows.takeLast(STRIP_ROWS) else emptyList()

    /** The quiet "Chat is paused" or "Chat is unavailable" line on the strip, for a person who had agreed. */
    fun statusLine(ui: WatchTogetherChatUiState): String? = when {
        ui.hidden -> null
        ui.showPaused -> WatchTogetherChatWording.LAPSE_TITLE
        ui.showUnavailable -> WatchTogetherChatWording.UNAVAILABLE
        else -> null
    }

    // -- The overlay the Chat tool opens (the television's remote is the only input; focus is by index, not by touch) --------------------

    /** The buttons the overlay offers for what it shows now, in the order the remote moves through them. Close is always last. */
    fun overlayButtons(ui: WatchTogetherChatUiState): List<TvChatButton> = when (WatchTogetherChatRules.panelKind(ui)) {
        ChatPanelKind.Card -> listOf(TvChatButton.Accept, TvChatButton.Decline)
        ChatPanelKind.SignIn -> if (ui.signIn == ChatSignInState.Expired) listOf(TvChatButton.NewCode, TvChatButton.Close) else listOf(TvChatButton.Close)
        ChatPanelKind.Room -> WatchTogetherChatWording.REACTIONS.map { TvChatButton.React(it.first, it.second) } + TvChatButton.Close
        ChatPanelKind.Paused, ChatPanelKind.Unavailable, ChatPanelKind.Off, ChatPanelKind.Nothing -> listOf(TvChatButton.Close)
    }

    /** The remote's arrows move along the buttons and stop at the ends; every other key leaves the focus where it is. */
    fun moveFocus(index: Int, action: TvKeyAction, count: Int): Int {
        if (count <= 0) return 0
        val step = when (action) {
            TvKeyAction.Left, TvKeyAction.Up -> -1
            TvKeyAction.Right, TvKeyAction.Down -> 1
            else -> 0
        }
        return (index + step).coerceIn(0, count - 1)
    }
}

/** A button of the television's chat overlay. */
sealed interface TvChatButton {
    /** "Chat" on the first-use card. */
    data object Accept : TvChatButton

    /** "Not now" on the first-use card. */
    data object Decline : TvChatButton

    /** "Show a new code" after the last one ran out. */
    data object NewCode : TvChatButton

    data object Close : TvChatButton

    /** One of the four reactions (the television reacts but never writes). */
    data class React(val code: String, val label: String) : TvChatButton
}
