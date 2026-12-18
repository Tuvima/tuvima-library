package com.tuvima.library.core

import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeout
import org.json.JSONObject

/** A hand-written socket: the room's side is scripted by the test, and every frame the app sent is kept. */
internal class FakeChatSocket(val address: String, private val listener: WatchTogetherChatSocketListener) : WatchTogetherChatSocket {
    val sent = CopyOnWriteArrayList<JSONObject>()
    var closed = false

    override fun send(text: String): Boolean {
        if (closed) return false
        sent.add(JSONObject(text))
        return true
    }

    override fun close() {
        closed = true
    }

    /** The room accepted the connection. */
    fun opens() = listener.onOpen()

    /** The room says [frame] (a JSON object as text). */
    fun says(frame: String) = listener.onMessage(frame)

    /** The connection dropped. */
    fun drops() = listener.onClosed()

    fun sentTypes(): List<String> = sent.map { it.optString("t") }
}

internal class FakeChatSockets : WatchTogetherChatSocketFactory {
    val opened = CopyOnWriteArrayList<FakeChatSocket>()
    var refuseAddress = false

    override fun open(address: String, listener: WatchTogetherChatSocketListener): WatchTogetherChatSocket {
        if (refuseAddress) throw IllegalArgumentException("refused")
        return FakeChatSocket(address, listener).also { opened.add(it) }
    }

    val last: FakeChatSocket get() = opened.last()
}

internal fun joinedFrame(seat: String = "me-seat", space: String = "Faruqi Library", here: String = """[{"seat":"me-seat","name":"Maya","joined":"t"},{"seat":"jo-seat","name":"Jordan","joined":"t"}]""") =
    """{"t":"joined","seat":"$seat","room":"r1","space":{"name":"$space"},"here":$here,"caps":{"people":25,"chars":500}}"""

internal fun saidFrame(seat: String, name: String, text: String, id: String = "m-$text") =
    """{"t":"said","id":"$id","seat":"$seat","name":"$name","text":"$text","at":"t"}"""

internal fun chatSeat(ticket: String = "ticket-1", address: String = "wss://social.example/v1/rooms", seat: String = "me-seat") =
    WatchTogetherChatSeat(ticket, address, "Faruqi Library", seat, WatchTogetherChatCaps())

internal fun chatStatus(
    available: Boolean = true,
    on: Boolean = true,
    reason: String? = null,
    heading: String? = "Faruqi Library",
    tuvimaIdAddress: String? = null,
    tuvimaIdClientId: String? = null,
) = WatchTogetherChatStatus("session-1", available, on, reason, heading, WatchTogetherChatCaps(), tuvimaIdAddress, tuvimaIdClientId)

internal fun chatCard(agreed: Boolean = false) =
    WatchTogetherChatCard("Before you chat", listOf("One", "Two"), "Chat", "Not now", agreed)

/** A hand-written stand-in for the Engine's chat routes, with a record of every call. */
internal class FakeChatEngine : WatchTogetherChatApi {
    var status: WatchTogetherCall<WatchTogetherChatStatus> = WatchTogetherCall.Ok(chatStatus())
    var seatAnswer: () -> WatchTogetherCall<WatchTogetherChatSeat> = { WatchTogetherCall.Ok(chatSeat()) }
    var card = chatCard(agreed = true)
    var cardDown = false
    val calls = CopyOnWriteArrayList<String>()

    override suspend fun status(sessionId: String): WatchTogetherCall<WatchTogetherChatStatus> {
        calls.add("status")
        return status
    }

    override suspend fun setChat(sessionId: String, on: Boolean): WatchTogetherCall<WatchTogetherChatStatus> {
        calls.add("setChat:$on")
        val current = (status as? WatchTogetherCall.Ok)?.value ?: chatStatus()
        val updated = current.copy(on = on, reason = if (on) null else WatchTogetherChatReasons.OFF)
        status = WatchTogetherCall.Ok(updated)
        return status
    }

    override suspend fun seat(sessionId: String): WatchTogetherCall<WatchTogetherChatSeat> {
        calls.add("seat")
        return seatAnswer()
    }

    override suspend fun card(): WatchTogetherCall<WatchTogetherChatCard> {
        calls.add("card")
        return if (cardDown) WatchTogetherCall.Down("down") else WatchTogetherCall.Ok(card)
    }

    override suspend fun setCardAgreed(agreed: Boolean): WatchTogetherCall<WatchTogetherChatCard> {
        calls.add("agree:$agreed")
        if (cardDown) return WatchTogetherCall.Down("down")
        card = card.copy(agreed = agreed)
        return WatchTogetherCall.Ok(card)
    }
}

/** Waits (in real time, briefly) until [condition] holds, so a test can follow work that runs on another thread. */
internal suspend fun until(what: String, condition: () -> Boolean) {
    try {
        withTimeout(5_000) {
            while (!condition()) delay(5)
        }
    } catch (late: kotlinx.coroutines.TimeoutCancellationException) {
        throw AssertionError("Gave up waiting for: $what")
    }
}
