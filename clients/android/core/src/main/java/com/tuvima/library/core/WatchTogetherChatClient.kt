package com.tuvima.library.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

// One app's one live connection to the chat service (contract 14.5), ported from the Dashboard's `watch-together-chat.js` (createChatClient).
// What it never does, by design: chat text never reaches the Library's Engine (this talks to Tuvima Social directly with the seat ticket the
// Engine signed and the person's chat pass); nothing is stored (the rows live in this object and go when it does); nothing is logged. A late
// joiner sees an empty room: there is no history to ask for. The socket itself is a small port so this is tested with a fake one.

/** One WebSocket. [send] returns false when the frame could not be handed over. */
interface WatchTogetherChatSocket {
    fun send(text: String): Boolean

    fun close()
}

/** What a socket tells its owner. Callbacks may come on any thread. */
interface WatchTogetherChatSocketListener {
    fun onOpen()

    fun onMessage(text: String)

    /** The socket ended or failed to open; the owner decides what happens next. */
    fun onClosed()
}

fun interface WatchTogetherChatSocketFactory {
    /** Opens [address] (a `ws://` or `wss://` address) and reports to [listener]. May throw when the address cannot be opened. */
    fun open(address: String, listener: WatchTogetherChatSocketListener): WatchTogetherChatSocket
}

enum class WatchTogetherChatPhase { Idle, Connecting, Joined, Stopped }

/** One line of the room's list: a message, a quiet note (someone came or left) or a reaction. */
sealed interface WatchTogetherChatRow {
    val seat: String

    data class Said(val id: String, override val seat: String, val name: String, val text: String, val own: Boolean) : WatchTogetherChatRow

    data class Note(val text: String, override val seat: String = "") : WatchTogetherChatRow
}

/** What a screen draws of the room connection. Message text lives here and nowhere else, and only while the screen holds it. */
data class WatchTogetherChatRoomState(
    val phase: WatchTogetherChatPhase = WatchTogetherChatPhase.Idle,
    /** The server's own name, from the room. */
    val heading: String? = null,
    val peopleHere: Int = 0,
    /** The list, oldest first, without anyone this person muted or blocked. */
    val rows: List<WatchTogetherChatRow> = emptyList(),
    /** "Maya is typing", until [typingUntilMs] (call [WatchTogetherChatClient.expireTyping] on a tick). */
    val typing: String? = null,
    val typingUntilMs: Long = 0L,
    /** One quiet sentence (a limit reached, "Chat is unavailable"), or null. */
    val note: String? = null,
    /** "Try again" makes sense (the chat service was busy or unreachable). */
    val canRetry: Boolean = false,
    /** A message came while the panel was not showing. */
    val unread: Boolean = false,
    /** The connection stopped because this app holds no chat pass (the caller shows the device sign-in). */
    val needsPass: Boolean = false,
    val ownSeat: String? = null,
    val mutedSeats: Set<String> = emptySet(),
    val blockedSeats: Set<String> = emptySet(),
)

/**
 * The room connection. [run] connects (asking [seats] for a fresh ticket every time, and [pass] for the chat pass), joins, keeps the list and
 * retries a busy chat service up to three times; it returns when the room ended and throws only [CancellationException] (cancel it to leave:
 * the socket is closed and a `leave` frame sent). The other methods are what the screen calls; they are safe from any thread.
 */
class WatchTogetherChatClient(
    private val seats: suspend () -> WatchTogetherCall<WatchTogetherChatSeat>,
    private val pass: suspend () -> String?,
    private val sockets: WatchTogetherChatSocketFactory,
    private val nowMs: () -> Long = System::currentTimeMillis,
    /** Waits between retries; replaced in tests so they do not wait. */
    private val sleep: suspend (Long) -> Unit = { delay(it) },
    private val caps: () -> WatchTogetherChatCaps = { WatchTogetherChatCaps() },
) {
    private val lock = Any()
    private val mutable = MutableStateFlow(WatchTogetherChatRoomState())
    val state: StateFlow<WatchTogetherChatRoomState> = mutable.asStateFlow()

    private val allRows = ArrayList<WatchTogetherChatRow>()
    private val names = HashMap<String, String>()
    private val muted = HashSet<String>()
    private val blocked = HashSet<String>()
    private var lastSayAtMs: Long? = null
    private var lastTypingAtMs: Long? = null
    private var lastReactAtMs: Long? = null
    private var visible = true
    private var unreadTold = false
    private var ownSeat: String? = null
    private var attempt = 0

    @Volatile
    private var socket: WatchTogetherChatSocket? = null

    private sealed interface Event {
        data object Opened : Event

        data class Message(val text: String) : Event

        data object Closed : Event
    }

    private sealed interface Outcome {
        /** The connection is over for good (the state already says why). */
        data object Ended : Outcome

        data class Retry(val reason: String) : Outcome
    }

    // -- The connection -----------------------------------------------------------------------------------------------

    suspend fun run() {
        try {
            while (true) {
                setPhase(WatchTogetherChatPhase.Connecting) { it.copy(note = null, canRetry = false, needsPass = false) }
                val outcome = connectOnce()
                if (outcome is Outcome.Ended) return
                val reason = (outcome as Outcome.Retry).reason
                when (val decision = WatchTogetherChatProtocol.decideUnavailable(reason, attempt)) {
                    is ChatUnavailableDecision.Stop -> {
                        stop(WatchTogetherChatWording.noteForUnavailable(decision.kind, currentCaps()), canRetry = decision.kind !in NO_RETRY)
                        return
                    }
                    is ChatUnavailableDecision.Retry -> {
                        attempt++
                        sleep(decision.delayMs)
                    }
                }
            }
        } finally {
            synchronized(lock) {
                socket = null
                allRows.clear()
                names.clear()
                muted.clear()
                blocked.clear()
                ownSeat = null
                unreadTold = false
                mutable.update { old ->
                    WatchTogetherChatRoomState(
                        phase = WatchTogetherChatPhase.Stopped, note = old.note,
                        canRetry = old.canRetry, needsPass = old.needsPass,
                    )
                }
            }
        }
    }

    private suspend fun connectOnce(): Outcome {
        val held = pass()
        if (held == null) {
            // This app holds no chat pass: nothing is asked of the Engine; the screen offers the device sign-in.
            stop(note = null, canRetry = false, needsPass = true)
            return Outcome.Ended
        }
        val seat = when (val call = seats()) {
            is WatchTogetherCall.Ok -> call.value
            // The Engine could not be reached, or Tuvima Social is busy: worth asking again.
            is WatchTogetherCall.Down -> return Outcome.Retry("try_later")
            is WatchTogetherCall.Refused -> {
                if (call.code == WatchTogetherChatErrors.UNAVAILABLE) return Outcome.Retry("try_later")
                // The Engine refused: it has said why (chat off, no plan, not for this person); a quiet note, never an error code.
                stop(WatchTogetherChatWording.noteForRefusal(call.code, currentCaps()), canRetry = false)
                return Outcome.Ended
            }
        }
        if (!WatchTogetherChatProtocol.isSocketAddress(seat.address)) {
            stop(WatchTogetherChatWording.UNAVAILABLE, canRetry = true)
            return Outcome.Ended
        }
        synchronized(lock) { ownSeat = seat.seat.takeIf { it.isNotEmpty() } }

        val events = Channel<Event>(Channel.UNLIMITED)
        val listener = object : WatchTogetherChatSocketListener {
            override fun onOpen() {
                events.trySend(Event.Opened)
            }

            override fun onMessage(text: String) {
                events.trySend(Event.Message(text))
            }

            override fun onClosed() {
                events.trySend(Event.Closed)
            }
        }
        val opened = try {
            sockets.open(seat.address, listener)
        } catch (refused: IllegalArgumentException) {
            // The address was refused by the platform (malformed): the same as a connection that cannot be made.
            return Outcome.Retry("try_later")
        } catch (refused: java.io.IOException) {
            return Outcome.Retry("try_later")
        }
        socket = opened
        try {
            for (event in events) {
                when (event) {
                    Event.Opened -> {
                        val join = WatchTogetherChatProtocol.joinFrame(seat.ticket, held)
                        if (join != null) opened.send(join)
                    }
                    is Event.Message -> {
                        val frame = WatchTogetherChatProtocol.parseFrame(event.text) ?: continue
                        handle(frame)?.let { return it }
                    }
                    Event.Closed -> return Outcome.Retry("try_later")
                }
            }
            return Outcome.Retry("try_later")
        } finally {
            // Leaving (the run was cancelled) while in the room tells the room; a connection that already ended simply refuses the frame.
            if (mutable.value.phase == WatchTogetherChatPhase.Joined) opened.send(WatchTogetherChatProtocol.leaveFrame())
            if (socket === opened) socket = null
            closeQuietly(opened)
            events.close()
        }
    }

    /** One frame from the room. Returns an outcome when the connection is over (or must be retried), null to carry on. */
    private fun handle(frame: JSONObject): Outcome? {
        when (frame.optString("t")) {
            "joined" -> synchronized(lock) {
                attempt = 0
                frame.optionalString("seat")?.let { ownSeat = it }
                names.clear()
                frame.optJSONArray("here")?.objects { it }?.forEach { person ->
                    person.optionalString("seat")?.let { names[it] = person.optString("name") }
                }
                val heading = frame.optJSONObject("space")?.optionalString("name")
                mutable.update {
                    it.copy(
                        phase = WatchTogetherChatPhase.Joined,
                        heading = heading ?: it.heading,
                        peopleHere = names.size,
                        note = null,
                        canRetry = false,
                        ownSeat = ownSeat,
                    )
                }
            }
            "said" -> synchronized(lock) {
                val seat = frame.optionalString("seat") ?: return null
                if (hiddenSeat(seat)) return null
                add(
                    WatchTogetherChatRow.Said(
                        id = frame.optString("id"),
                        seat = seat,
                        name = frame.optString("name"),
                        text = frame.optString("text"),
                        own = seat == ownSeat,
                    ),
                )
                if (!visible && !unreadTold) {
                    unreadTold = true
                    mutable.update { it.copy(unread = true) }
                }
            }
            "reacted" -> synchronized(lock) {
                val seat = frame.optionalString("seat") ?: return null
                if (hiddenSeat(seat)) return null
                val word = WatchTogetherChatWording.reactionLabel(frame.optionalString("r")) ?: return null
                val who = names[seat].orEmpty()
                add(WatchTogetherChatRow.Note("$who ${WatchTogetherChatWording.REACTED_PREFIX} $word".trim().replace(Regex("\\s+"), " ")))
            }
            "typing" -> synchronized(lock) {
                val seat = frame.optionalString("seat") ?: return null
                if (seat == ownSeat || hiddenSeat(seat)) return null
                val until = nowMs() + WatchTogetherChatLimits.TYPING_SHOWN_MS
                mutable.update { it.copy(typing = "${names[seat].orEmpty()} ${WatchTogetherChatWording.TYPING_SUFFIX}".trim(), typingUntilMs = until) }
            }
            "here" -> synchronized(lock) {
                val seat = frame.optionalString("seat") ?: return null
                val name = frame.optString("name")
                names[seat] = name
                if (seat != ownSeat && !hiddenSeat(seat)) add(WatchTogetherChatRow.Note("$name ${WatchTogetherChatWording.JOINED_SUFFIX}".trim(), seat))
                mutable.update { it.copy(peopleHere = names.size) }
            }
            "left" -> synchronized(lock) {
                val seat = frame.optionalString("seat") ?: return null
                val name = names.remove(seat).orEmpty()
                if (seat != ownSeat && !hiddenSeat(seat) && name.isNotEmpty()) {
                    add(WatchTogetherChatRow.Note("$name ${WatchTogetherChatWording.LEFT_SUFFIX}".trim(), seat))
                }
                mutable.update { it.copy(peopleHere = names.size) }
            }
            "removed" -> {
                stop(WatchTogetherChatWording.REMOVED, canRetry = false)
                return Outcome.Ended
            }
            "closed" -> {
                stop(WatchTogetherChatWording.CLOSED, canRetry = false)
                return Outcome.Ended
            }
            "unavailable" -> return Outcome.Retry(frame.optionalString("reason") ?: "try_later")
            "error" -> WatchTogetherChatWording.noteForError(frame.optionalString("code"), currentCaps())?.let { note ->
                mutable.update { it.copy(note = note) }
            }
        }
        return null
    }

    // -- What the screen does -----------------------------------------------------------------------------------------

    /** "sent", or why not: "empty", "too_long", "slow_down", "offline". */
    fun say(text: String): String {
        synchronized(lock) {
            when (val check = WatchTogetherChatProtocol.checkSay(text, lastSayAtMs, nowMs())) {
                is ChatSayCheck.Refused -> {
                    if (check.reason == "too_long") mutable.update { it.copy(note = WatchTogetherChatWording.charsNote(currentCaps().chars)) }
                    return check.reason
                }
                is ChatSayCheck.Ok -> {
                    val frame = WatchTogetherChatProtocol.sayFrame(check.text)
                    if (frame == null || !sendNow(frame)) return "offline"
                    lastSayAtMs = nowMs()
                    return "sent"
                }
            }
        }
    }

    fun react(code: String): Boolean = synchronized(lock) {
        val frame = WatchTogetherChatProtocol.reactFrame(code) ?: return false
        if (!passes(lastReactAtMs, WatchTogetherChatLimits.REACT_INTERVAL_MS)) return false
        lastReactAtMs = nowMs()
        sendNow(frame)
    }

    /** Called as the person types; sent at most every three seconds. */
    fun typing(): Boolean = synchronized(lock) {
        if (!passes(lastTypingAtMs, WatchTogetherChatLimits.TYPING_INTERVAL_MS)) return false
        lastTypingAtMs = nowMs()
        sendNow(WatchTogetherChatProtocol.typingFrame())
    }

    fun mute(seat: String): Boolean = hide(seat, mute = true, on = true)

    fun unmute(seat: String): Boolean = hide(seat, mute = true, on = false)

    fun block(seat: String): Boolean = hide(seat, mute = false, on = true)

    fun unblock(seat: String): Boolean = hide(seat, mute = false, on = false)

    /** The panel is showing (true) or not (false); showing clears the "new messages" mark. */
    fun setVisible(value: Boolean) = synchronized(lock) {
        visible = value
        if (value) {
            unreadTold = false
            if (mutable.value.unread) mutable.update { it.copy(unread = false) }
        }
    }

    fun clearNote() {
        if (mutable.value.note != null) mutable.update { it.copy(note = null) }
    }

    /** Clears "Maya is typing" once its few seconds are over. Call it on a tick. */
    fun expireTyping(now: Long) {
        val current = mutable.value
        if (current.typing != null && now >= current.typingUntilMs) mutable.update { it.copy(typing = null, typingUntilMs = 0L) }
    }

    // -- Inside ---------------------------------------------------------------------------------------------------------

    private fun hide(seat: String, mute: Boolean, on: Boolean): Boolean = synchronized(lock) {
        val set = if (mute) muted else blocked
        if (on) set.add(seat) else set.remove(seat)
        publishRows()
        val kind = when {
            mute && on -> "mute"
            mute -> "unmute"
            on -> "block"
            else -> "unblock"
        }
        val frame = WatchTogetherChatProtocol.whoFrame(kind, seat) ?: return false
        sendNow(frame)
    }

    private fun hiddenSeat(seat: String) = seat in muted || seat in blocked

    private fun add(row: WatchTogetherChatRow) {
        allRows.add(row)
        while (allRows.size > WatchTogetherChatLimits.MAX_ROWS) allRows.removeAt(0)
        publishRows()
    }

    private fun publishRows() {
        val shown = allRows.filter { !hiddenSeat(it.seat) }
        mutable.update { it.copy(rows = shown, mutedSeats = muted.toSet(), blockedSeats = blocked.toSet()) }
    }

    private fun passes(lastAtMs: Long?, intervalMs: Long) = lastAtMs == null || nowMs() - lastAtMs >= intervalMs

    private fun sendNow(frame: String): Boolean {
        val open = socket
        if (open == null || mutable.value.phase != WatchTogetherChatPhase.Joined) return false
        return open.send(frame)
    }

    private fun setPhase(phase: WatchTogetherChatPhase, edit: (WatchTogetherChatRoomState) -> WatchTogetherChatRoomState = { it }) {
        mutable.update { edit(it).copy(phase = phase) }
    }

    private fun stop(note: String?, canRetry: Boolean, needsPass: Boolean = false) {
        mutable.update { it.copy(phase = WatchTogetherChatPhase.Stopped, note = note, canRetry = canRetry, needsPass = needsPass, typing = null) }
    }

    private fun currentCaps() = caps()

    private fun closeQuietly(old: WatchTogetherChatSocket) {
        try {
            old.close()
        } catch (alreadyClosed: RuntimeException) {
            // The socket was already closed; there is nothing left to release.
        }
    }

    private companion object {
        /** The stopped reasons that asking again cannot change. */
        val NO_RETRY = setOf("server_off", "full", "not_allowed")
    }
}
