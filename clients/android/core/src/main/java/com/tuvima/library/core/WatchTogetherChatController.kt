package com.tuvima.library.core

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

// The app's picture of Watch Together chat for the room this person is in (spec watch-together-v5, WP8 and WP10), the counterpart of the
// Dashboard's WatchTogetherChatState. It holds what the screen needs: whether chat is available and on, whether this profile has agreed to the
// first-use card, the device sign-in code while there is no chat pass, one quiet note and which message's menu is open. The room's list comes
// from WatchTogetherChatClient, which talks to Tuvima Social directly: chat text never reaches the Library's Engine and nothing is stored. Chat
// never touches playback: every failure here is a quiet note. A person signed in locally (status "hidden") gets nothing at all.

/** The device sign-in's place in the panel (spec v5 D38). */
sealed interface ChatSignInState {
    data object None : ChatSignInState

    /** Asking Tuvima ID for a code. */
    data object Starting : ChatSignInState

    /** [code] is shown large, to be approved at Tuvima ID on any phone or computer. */
    data class Code(val code: DeviceCode) : ChatSignInState

    /** The code ran out or was refused; "Show a new code". */
    data object Expired : ChatSignInState

    /** The sign-in cannot start (Tuvima ID cannot be reached, or this app does not know where it is): "Chat is unavailable". */
    data object Unavailable : ChatSignInState
}

/** The message a person opened the options of: only ids and a name, never the words. */
data class ChatMenuTarget(val messageId: String, val seat: String, val name: String)

data class WatchTogetherChatUiState(
    /** What the Engine said about chat for this room; null until it answered (or when it could not be asked). */
    val status: WatchTogetherChatStatus? = null,
    /** The first-use card's wording and this profile's answer, read from the Engine. */
    val card: WatchTogetherChatCard? = null,
    val panelOpen: Boolean = false,
    /** The room connection has been started and stays until the person leaves or chat is turned off. */
    val started: Boolean = false,
    val signIn: ChatSignInState = ChatSignInState.None,
    /** The 6-hour chat pass ended while the person was chatting (D37): one quiet line. */
    val passEnded: Boolean = false,
    /** A quiet note about an action (the switch was refused). Room notes are in [room]. */
    val note: String? = null,
    val menu: ChatMenuTarget? = null,
    val reporting: Boolean = false,
    val room: WatchTogetherChatRoomState = WatchTogetherChatRoomState(),
) {
    /** Chat is not this person's: draw nothing about it, not a button, a card, a line or a reaction row (D36). */
    val hidden: Boolean get() = status == null || status.hidden

    val agreed: Boolean get() = card?.agreed == true

    /** The Chat button can be shown: the server can offer chat. */
    val canChat: Boolean get() = !hidden && status?.available == true

    /** Chat is on for this session. */
    val isOn: Boolean get() = canChat && status?.on == true

    /** The plan that covered chat has lapsed after the person agreed: the quiet "Chat is paused" card replaces the chat controls. */
    val showPaused: Boolean get() = !hidden && status?.reason == WatchTogetherChatReasons.NOT_IN_PLAN && agreed

    /** Chat cannot be reached right now, for a person who agreed: the quiet "Chat is unavailable" line. */
    val showUnavailable: Boolean get() = !hidden && status?.reason == WatchTogetherChatReasons.UNAVAILABLE && agreed

    val heading: String get() = room.heading?.takeIf { it.isNotBlank() } ?: status?.heading?.takeIf { it.isNotBlank() } ?: WatchTogetherChatWording.CHAT_LABEL

    val caps: WatchTogetherChatCaps get() = status?.caps ?: WatchTogetherChatCaps()

    /** The one note to show: the room's own, else the action's. */
    val shownNote: String? get() = room.note ?: note

    val unread: Boolean get() = room.unread && !panelOpen

    /** In the room and reading (a television's strip is drawn from here). */
    val joined: Boolean get() = room.phase == WatchTogetherChatPhase.Joined
}

class WatchTogetherChatController(
    private val api: WatchTogetherChatApi,
    private val pass: ChatPassHolder,
    /** Null when this app cannot start a device sign-in (it does not know where Tuvima ID is): the panel says "Chat is unavailable". */
    private val deviceSignIn: TuvimaIdDeviceSignIn?,
    private val sockets: WatchTogetherChatSocketFactory,
    private val scope: CoroutineScope,
    private val nowMs: () -> Long = System::currentTimeMillis,
    private val sleep: suspend (Long) -> Unit = { kotlinx.coroutines.delay(it) },
    /** Makes the device sign-in for the Tuvima ID address the Engine's chat status gave; used when [deviceSignIn] is null. */
    private val signInAt: ((TuvimaIdAddress) -> TuvimaIdDeviceSignIn)? = null,
) {
    private val mutable = MutableStateFlow(WatchTogetherChatUiState())
    val state: StateFlow<WatchTogetherChatUiState> = mutable.asStateFlow()

    private var sessionId: String? = null
    private var client: WatchTogetherChatClient? = null
    private var roomJob: Job? = null
    private var mirrorJob: Job? = null
    private var signInJob: Job? = null
    private var lastStatusAtMs = 0L

    /** The latest address of Tuvima ID the Engine's chat status gave (a status without one keeps the last that did). */
    private var tuvimaId: TuvimaIdAddress? = null

    private fun remember(status: WatchTogetherChatStatus?) {
        status?.tuvimaId?.let { tuvimaId = it }
    }

    // -- Following the room -------------------------------------------------------------------------------------------

    /** The room this person is in changed (or ended: null). Chat starts again from nothing for a new room. */
    suspend fun follow(newSessionId: String?) {
        if (WatchTogetherIds.same(newSessionId, sessionId)) return
        stopEverything()
        sessionId = newSessionId
        mutable.value = WatchTogetherChatUiState()
        if (newSessionId != null) refresh()
    }

    /** Asks the Engine whether chat can be offered in this room, and whether this profile has agreed to the card. */
    suspend fun refresh() {
        val id = sessionId ?: return
        lastStatusAtMs = nowMs()
        val call = api.status(id)
        if (!WatchTogetherIds.same(id, sessionId)) return
        // An answer that did not come (the Engine could not be reached, or refused) leaves chat out: playback is what matters.
        val status = (call as? WatchTogetherCall.Ok)?.value
        remember(status)
        mutable.update { it.copy(status = status) }
        if (status == null || status.hidden) {
            stopRoom()
            return
        }
        if (status.available || status.reason == WatchTogetherChatReasons.NOT_IN_PLAN || status.reason == WatchTogetherChatReasons.UNAVAILABLE) {
            // Only a person chat is offered to (or whose plan lapsed) has a card to read; nobody else is asked anything.
            val card = (api.card() as? WatchTogetherCall.Ok)?.value
            if (WatchTogetherIds.same(id, sessionId) && card != null) mutable.update { it.copy(card = card) }
        }
        if (!status.on && mutable.value.started) stopRoom()
    }

    /**
     * Call about once a second while the screen shows. It expires "Maya is typing", notices the 6-hour chat pass ending (D37), and asks the Engine
     * again about every ten seconds while in a room (someone else may have turned chat on or off).
     */
    suspend fun tick() {
        val now = nowMs()
        client?.expireTyping(now)
        val ended = pass.ended()
        if (mutable.value.passEnded != ended) mutable.update { it.copy(passEnded = ended) }
        val current = mutable.value
        if (ended && current.panelOpen && current.agreed && current.signIn == ChatSignInState.None && signInJob?.isActive != true) {
            startSignIn()
        }
        if (sessionId != null && now - lastStatusAtMs >= STATUS_EVERY_MS) refresh()
    }

    // -- The panel ----------------------------------------------------------------------------------------------------

    suspend fun openPanel() {
        mutable.update { it.copy(panelOpen = true, note = null) }
        client?.setVisible(true)
        if (mutable.value.status == null) refresh()
        if (mutable.value.agreed && mutable.value.isOn) ensureRoom()
    }

    fun closePanel() {
        mutable.update { it.copy(panelOpen = false, menu = null, reporting = false) }
        client?.setVisible(false)
    }

    /** "Chat" on the first-use card: the Engine keeps the yes for this profile, so the TV and the browser do not ask again. */
    suspend fun acceptCard() {
        when (val call = api.setCardAgreed(true)) {
            is WatchTogetherCall.Ok -> mutable.update { it.copy(card = call.value.copy(agreed = true), note = null) }
            // A yes the Engine did not record is not taken as one.
            else -> mutable.update { it.copy(note = WatchTogetherChatWording.UNAVAILABLE) }
        }
        if (mutable.value.agreed && mutable.value.isOn) ensureRoom()
    }

    /** "Not now" on the card: the panel closes and nothing is recorded. */
    fun declineCard() = closePanel()

    /** Any member turns chat on or off for the session. Off closes the room on the chat service; playback is untouched. */
    suspend fun setChat(on: Boolean) {
        val id = sessionId ?: return
        when (val call = api.setChat(id, on)) {
            is WatchTogetherCall.Ok -> {
                remember(call.value)
                mutable.update { it.copy(status = call.value, note = null) }
                if (!call.value.on) stopRoom() else if (mutable.value.agreed) ensureRoom()
            }
            is WatchTogetherCall.Refused -> {
                val note = WatchTogetherChatWording.noteForRefusal(call.code, mutable.value.caps) ?: WatchTogetherChatWording.UNAVAILABLE
                mutable.update { it.copy(note = note) }
                if (call.code == WatchTogetherChatErrors.NOT_IN_PLAN) refresh()
            }
            is WatchTogetherCall.Down -> mutable.update { it.copy(note = WatchTogetherChatWording.UNAVAILABLE) }
        }
    }

    fun clearNote() {
        client?.clearNote()
        mutable.update { it.copy(note = null) }
    }

    /** "Try again" after a busy or unreachable chat service: a new seat ticket and a new connection. */
    suspend fun retry() {
        clearNote()
        stopRoom()
        ensureRoom()
    }

    // -- The room -------------------------------------------------------------------------------------------------------

    /** Starts the room connection when chat is on, agreed and this app holds a chat pass; otherwise starts the device sign-in. */
    suspend fun ensureRoom() {
        val current = mutable.value
        if (!current.canChat || !current.isOn || !current.agreed || current.started) return
        if (pass.current() == null) {
            if (current.signIn == ChatSignInState.None || current.signIn == ChatSignInState.Expired) startSignIn()
            return
        }
        startRoom()
    }

    private fun startRoom() {
        val id = sessionId ?: return
        val room = WatchTogetherChatClient(
            seats = { api.seat(id) },
            pass = { pass.current() },
            sockets = sockets,
            nowMs = nowMs,
            sleep = sleep,
            caps = { mutable.value.caps },
        )
        client = room
        mutable.update { it.copy(started = true, signIn = ChatSignInState.None, passEnded = false) }
        room.setVisible(mutable.value.panelOpen)
        mirrorJob = scope.launch { room.state.collect { latest -> mutable.update { it.copy(room = latest) } } }
        roomJob = scope.launch {
            room.run()
            // The room stopped because this app holds no pass (it ended between two looks): offer the code, once.
            if (room.state.value.needsPass) {
                mutable.update { it.copy(started = false) }
                startSignIn()
            }
        }
    }

    private fun startSignIn() {
        if (signInJob?.isActive == true) return
        val flow = deviceSignIn ?: tuvimaId?.let { signInAt?.invoke(it) }
        if (flow == null) {
            mutable.update { it.copy(signIn = ChatSignInState.Unavailable) }
            return
        }
        mutable.update { it.copy(signIn = ChatSignInState.Starting) }
        signInJob = scope.launch {
            val start = flow.start()
            if (start !is DeviceCodeStart.Started) {
                mutable.update { it.copy(signIn = ChatSignInState.Unavailable) }
                return@launch
            }
            mutable.update { it.copy(signIn = ChatSignInState.Code(start.code)) }
            when (val result = flow.awaitApproval(start.code)) {
                is DeviceSignInResult.Approved -> {
                    pass.set(result.pass, result.expiresAtMs)
                    mutable.update { it.copy(signIn = ChatSignInState.None, passEnded = false) }
                    ensureRoom()
                }
                DeviceSignInResult.Denied, DeviceSignInResult.Expired -> mutable.update { it.copy(signIn = ChatSignInState.Expired) }
                DeviceSignInResult.Failed -> mutable.update { it.copy(signIn = ChatSignInState.Unavailable) }
            }
        }
    }

    /** "Show a new code" after the last one ran out. */
    fun newCode() {
        if (mutable.value.signIn == ChatSignInState.Expired) startSignIn()
    }

    private fun stopRoom() {
        roomJob?.cancel()
        mirrorJob?.cancel()
        roomJob = null
        mirrorJob = null
        client = null
        mutable.update { it.copy(started = false, room = WatchTogetherChatRoomState(), menu = null, reporting = false) }
    }

    private fun stopEverything() {
        signInJob?.cancel()
        signInJob = null
        stopRoom()
    }

    /** The screen is closing for good: leave the chat room (the connection is closed and nothing is kept). */
    fun close() {
        sessionId = null
        stopEverything()
        mutable.value = WatchTogetherChatUiState()
    }

    // -- What the panel does in the room --------------------------------------------------------------------------------

    /** "sent", or why not: "empty", "too_long", "slow_down", "offline". */
    fun say(text: String): String = client?.say(text) ?: "offline"

    fun react(code: String): Boolean = client?.react(code) ?: false

    fun typing() {
        client?.typing()
    }

    /** The text box reached the character limit: the quiet note says what it is (shown once, until the box is under it again). */
    fun charsLimitReached() {
        mutable.update { it.copy(note = WatchTogetherChatWording.charsNote(it.caps.chars)) }
    }

    fun openMenu(messageId: String, seat: String, name: String) =
        mutable.update { it.copy(menu = ChatMenuTarget(messageId, seat, name), reporting = false) }

    fun closeMenu() = mutable.update { it.copy(menu = null, reporting = false) }

    fun beginReport() {
        if (mutable.value.menu != null) mutable.update { it.copy(reporting = true) }
    }

    fun toggleMute(target: ChatMenuTarget) {
        val room = client ?: return
        if (target.seat in room.state.value.mutedSeats) room.unmute(target.seat) else room.mute(target.seat)
        closeMenuWith(room)
    }

    fun toggleBlock(target: ChatMenuTarget) {
        val room = client ?: return
        if (target.seat in room.state.value.blockedSeats) room.unblock(target.seat) else room.block(target.seat)
        closeMenuWith(room)
    }

    // The room's list is mirrored from the connection on another coroutine; a mute or block is shown at once rather than a moment later.
    private fun closeMenuWith(room: WatchTogetherChatClient) =
        mutable.update { it.copy(menu = null, reporting = false, room = room.state.value) }

    /** Sends the report of the open message (the optional note goes to the room only, never to the Engine). */
    fun sendReport(reason: String, note: String?) {
        val target = mutable.value.menu ?: return
        client?.report(target.messageId, reason, note)
        closeMenu()
    }

    private companion object {
        const val STATUS_EVERY_MS = 10_000L
    }
}
