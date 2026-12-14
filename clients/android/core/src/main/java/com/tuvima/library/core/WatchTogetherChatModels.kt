package com.tuvima.library.core

import org.json.JSONObject

// Watch Together chat on the native apps (spec watch-together-v5, WP8 and WP10): the wire shapes of the Engine's chat routes
// (MediaEngine.Contracts.WatchTogether.WatchTogetherChatContracts), read with the Engine's own camelCase names. Chat text never goes through
// the Engine: the app takes a seat ticket here and talks to Tuvima Social directly (contract 14.5; see WatchTogetherChatClient). Nothing here
// carries a person's private Tuvima ID, and nothing here is stored.

/** Why chat is not usable by the caller right now (the status' `reason`). Null when it is on and usable. */
object WatchTogetherChatReasons {
    /** The server's plan has no chat (or the server is not linked to Tuvima ID): "Chat is paused" for a person who had agreed. */
    const val NOT_IN_PLAN = "not_in_plan"

    /** Chat is not reachable: "Chat is unavailable". Playback is unaffected. */
    const val UNAVAILABLE = "unavailable"

    /** The caller is not signed in with Tuvima ID (spec v5 D36): draw nothing about chat, not a button, a card or a sentence. */
    const val HIDDEN = "hidden"

    /** Chat is available but nobody has turned it on for this session. */
    const val OFF = "off"
}

/** The `code` of a refused chat action. */
object WatchTogetherChatErrors {
    const val NOT_IN_PLAN = "chat_not_in_plan"
    const val UNAVAILABLE = "chat_unavailable"
    const val ROOM_LIMIT = "chat_room_limit"
    const val HIDDEN = "chat_hidden"
    const val CHAT_OFF = "chat_off"
}

/** The fixed caps Tuvima Social holds every server to (contract 14.6), shown as quiet notes only when one is reached. */
data class WatchTogetherChatCaps(val people: Int = 25, val chars: Int = 500, val rooms: Int = 3)

data class WatchTogetherChatStatus(
    val sessionId: String,
    /** The server can offer chat: its plan has it, it is linked, and a Tuvima Social address is set. */
    val available: Boolean,
    /** Chat is on for this session. */
    val on: Boolean,
    /** One of [WatchTogetherChatReasons] when the caller cannot chat right now; null when they can. */
    val reason: String?,
    /** The room heading: the server's name as the owner set it on Tuvima ID. */
    val heading: String?,
    val caps: WatchTogetherChatCaps,
    /** Where Tuvima ID is, so the app can show its own sign-in code (spec watch-together-v5 D38). Null when the Engine does not say. */
    val tuvimaIdAddress: String? = null,
    /** Which app the sign-in code is for. Null when the Engine does not say. */
    val tuvimaIdClientId: String? = null,
) {
    /** The address and app together; null unless the Engine gave both. */
    val tuvimaId: TuvimaIdAddress?
        get() = if (tuvimaIdAddress != null && tuvimaIdClientId != null) TuvimaIdAddress(tuvimaIdAddress, tuvimaIdClientId) else null

    /** Draw nothing about chat at all. */
    val hidden: Boolean get() = reason == WatchTogetherChatReasons.HIDDEN
}

/** What the app needs to take a seat: the ticket (valid 2 minutes, works once), the room's WebSocket address, the heading and its own seat name. */
data class WatchTogetherChatSeat(
    val ticket: String,
    val address: String,
    val heading: String,
    val seat: String,
    val caps: WatchTogetherChatCaps,
)

/** The first-use card ("Before you chat") and whether this profile has agreed (spec v5 D34); one wording kept on the Engine for every app. */
data class WatchTogetherChatCard(
    val title: String,
    val points: List<String>,
    val accept: String,
    val decline: String,
    val agreed: Boolean,
)

internal fun parseWatchTogetherChatCaps(json: JSONObject?): WatchTogetherChatCaps {
    val defaults = WatchTogetherChatCaps()
    if (json == null) return defaults
    return WatchTogetherChatCaps(
        people = json.optInt("people", defaults.people).takeIf { it > 0 } ?: defaults.people,
        chars = json.optInt("chars", defaults.chars).takeIf { it > 0 } ?: defaults.chars,
        rooms = json.optInt("rooms", defaults.rooms).takeIf { it > 0 } ?: defaults.rooms,
    )
}

internal fun parseWatchTogetherChatStatus(json: JSONObject): WatchTogetherChatStatus = WatchTogetherChatStatus(
    sessionId = json.optString("sessionId"),
    available = json.optBoolean("available"),
    on = json.optBoolean("on"),
    reason = json.optionalString("reason"),
    heading = json.optionalString("heading"),
    caps = parseWatchTogetherChatCaps(json.optJSONObject("caps")),
    tuvimaIdAddress = json.optionalString("tuvimaIdAddress"),
    tuvimaIdClientId = json.optionalString("tuvimaIdClientId"),
)

internal fun parseWatchTogetherChatSeat(json: JSONObject): WatchTogetherChatSeat = WatchTogetherChatSeat(
    ticket = json.getString("ticket"),
    address = json.getString("address"),
    heading = json.optString("heading"),
    seat = json.optString("seat"),
    caps = parseWatchTogetherChatCaps(json.optJSONObject("caps")),
)

internal fun parseWatchTogetherChatCard(json: JSONObject): WatchTogetherChatCard = WatchTogetherChatCard(
    title = json.optString("title"),
    points = json.optJSONArray("points")?.strings().orEmpty(),
    accept = json.optString("accept"),
    decline = json.optString("decline"),
    agreed = json.optBoolean("agreed"),
)

/** The body of `POST /sessions/{id}/chat`. */
internal fun watchTogetherChatSwitchBody(on: Boolean): JSONObject = JSONObject().put("on", on)

/** The body of `PUT /chat/card`. */
internal fun watchTogetherChatCardBody(agreed: Boolean): JSONObject = JSONObject().put("agreed", agreed)
