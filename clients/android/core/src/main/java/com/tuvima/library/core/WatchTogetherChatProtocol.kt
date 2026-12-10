package com.tuvima.library.core

import org.json.JSONException
import org.json.JSONObject

// The pure rules of the Tuvima Social room connection (contract 14.5 and 14.6), ported from the Dashboard's `watch-together-chat.js` so the
// phone, the tablet and the television behave as the browser does. No sockets and no screens: this is what is unit-tested.

object WatchTogetherChatLimits {
    const val SAY_CHARS = 500
    const val REPORT_NOTE_CHARS = 1000
    const val FRAME_BYTES = 4096
    const val SAY_INTERVAL_MS = 1_000L
    const val REACT_INTERVAL_MS = 200L
    const val TYPING_INTERVAL_MS = 3_000L
    const val TYPING_SHOWN_MS = 4_000L
    const val MAX_RETRIES = 3
    const val RETRY_BASE_MS = 1_000L
    const val RETRY_MAX_MS = 8_000L

    /** How many rows of the room's list are kept; older ones fall away (nothing is stored, so a closed screen drops them all). */
    const val MAX_ROWS = 200
}

val WATCH_TOGETHER_CHAT_REACTION_CODES: List<String> = WatchTogetherChatWording.REACTIONS.map { it.first }
val WATCH_TOGETHER_CHAT_REPORT_CODES: List<String> = WatchTogetherChatWording.REPORT_REASONS.map { it.first }

/** What a say frame's text check found. */
sealed interface ChatSayCheck {
    data class Ok(val text: String) : ChatSayCheck

    /** One of "empty", "too_long" or "slow_down". */
    data class Refused(val reason: String) : ChatSayCheck
}

/** What to do with an `unavailable` answer. */
sealed interface ChatUnavailableDecision {
    data class Retry(val delayMs: Long) : ChatUnavailableDecision

    /** [kind] is one of `try_later`, `server_off`, `full`, `not_allowed`. */
    data class Stop(val kind: String) : ChatUnavailableDecision
}

object WatchTogetherChatProtocol {
    /** One incoming text frame as an object with a string `t`, or null when it is not a frame this client understands. */
    fun parseFrame(data: String?): JSONObject? {
        if (data.isNullOrEmpty() || data.length > WatchTogetherChatLimits.FRAME_BYTES * 4) return null
        return try {
            val frame = JSONObject(data)
            if (frame.opt("t") is String) frame else null
        } catch (notJson: JSONException) {
            // Not JSON: nothing in it can be used, and the connection carries on.
            null
        }
    }

    fun byteLength(text: String): Int = text.toByteArray(Charsets.UTF_8).size

    /** The text of one outgoing frame; null when it would not fit in the 4 KB the room accepts. */
    fun encodeFrame(frame: JSONObject): String? {
        val text = frame.toString()
        return if (byteLength(text) <= WatchTogetherChatLimits.FRAME_BYTES) text else null
    }

    /** A say frame's text: trimmed, never empty, never over 500 characters, never faster than one a second. */
    fun checkSay(text: String?, lastSentAtMs: Long?, nowMs: Long): ChatSayCheck {
        val trimmed = text?.trim().orEmpty()
        if (trimmed.isEmpty()) return ChatSayCheck.Refused("empty")
        if (trimmed.length > WatchTogetherChatLimits.SAY_CHARS) return ChatSayCheck.Refused("too_long")
        if (lastSentAtMs != null && nowMs - lastSentAtMs < WatchTogetherChatLimits.SAY_INTERVAL_MS) return ChatSayCheck.Refused("slow_down")
        return ChatSayCheck.Ok(trimmed)
    }

    /** How long to wait before retry number [attempt] (0 is the first retry): 1 s, 2 s, 4 s, never more than 8 s. */
    fun retryDelayMs(attempt: Int): Long {
        val doubled = WatchTogetherChatLimits.RETRY_BASE_MS shl attempt.coerceIn(0, 10)
        return minOf(WatchTogetherChatLimits.RETRY_MAX_MS, doubled)
    }

    /**
     * What to do with an `unavailable` answer. `try_later` fetches a new ticket and retries (at most three times); the others are quiet notes and
     * are never retried: `server_off`, `full` and `not_allowed` do not change by asking again.
     */
    fun decideUnavailable(reason: String?, attempt: Int): ChatUnavailableDecision {
        if (reason == "try_later") {
            return if (attempt < WatchTogetherChatLimits.MAX_RETRIES) {
                ChatUnavailableDecision.Retry(retryDelayMs(attempt))
            } else {
                ChatUnavailableDecision.Stop("try_later")
            }
        }
        return ChatUnavailableDecision.Stop(if (reason == "server_off" || reason == "full" || reason == "not_allowed") reason else "try_later")
    }

    /** The join frame, the first thing sent on a new connection (within 10 seconds). Null when it would not fit. */
    fun joinFrame(ticket: String, pass: String): String? =
        encodeFrame(JSONObject().put("t", "join").put("ticket", ticket).put("pass", pass))

    fun sayFrame(text: String): String? = encodeFrame(JSONObject().put("t", "say").put("text", text))

    fun reactFrame(code: String): String? =
        if (code in WATCH_TOGETHER_CHAT_REACTION_CODES) encodeFrame(JSONObject().put("t", "react").put("r", code)) else null

    fun typingFrame(): String = JSONObject().put("t", "typing").toString()

    fun leaveFrame(): String = JSONObject().put("t", "leave").toString()

    /** `mute`, `unmute`, `block` or `unblock` of one seat. */
    fun whoFrame(kind: String, seat: String): String? =
        if (kind in WHO_FRAMES) encodeFrame(JSONObject().put("t", kind).put("who", seat)) else null

    /** The report frame, with the optional note cut until the whole frame fits in 4 KB; null for a reason or message the room would refuse. */
    fun reportFrame(messageId: String?, reason: String?, note: String?): String? {
        if (messageId.isNullOrEmpty() || reason !in WATCH_TOGETHER_CHAT_REPORT_CODES) return null
        var text = note?.trim().orEmpty().take(WatchTogetherChatLimits.REPORT_NOTE_CHARS)
        while (true) {
            val frame = JSONObject().put("t", "report").put("messageId", messageId).put("reason", reason)
            if (text.isNotEmpty()) frame.put("note", text)
            encodeFrame(frame)?.let { return it }
            if (text.isEmpty()) return null
            text = text.take((text.length * 0.8).toInt())
        }
    }

    /** Only a web-socket address is ever opened. */
    fun isSocketAddress(address: String?): Boolean = address != null && SOCKET_ADDRESS.matches(address)

    private val WHO_FRAMES = setOf("mute", "unmute", "block", "unblock")
    private val SOCKET_ADDRESS = Regex("^wss?://\\S+$", RegexOption.IGNORE_CASE)
}
