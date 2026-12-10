package com.tuvima.library.core

import org.json.JSONObject
import kotlin.math.max

// Watch Together on the native apps (spec watch-together-v5, WP4): the wire shapes of the Engine's /api/v1/watch-together routes
// (MediaEngine.Contracts.WatchTogether), read with the Engine's own camelCase names. Ids stay strings, as everywhere else in this module.
// Pure Kotlin apart from org.json, so Android TV can reuse all of it. Nothing here guesses at a missing field: an absent value becomes
// null, an empty list or the Engine's own default.

/** What a room can be doing (the Engine's `state`). */
object WatchTogetherPlayStates {
    const val PLAYING = "playing"
    const val PAUSED = "paused"

    /** The room is held for at most 10 seconds for one member whose picture is still loading. */
    const val WAITING = "waiting"
}

/** What a member asks the room to do. Every member may, unless the room is host-only. */
object WatchTogetherControlActions {
    const val PLAY = "play"
    const val PAUSE = "pause"
    const val SEEK = "seek"
    const val SPEED = "speed"

    /** The chosen episode (or the next title) changed for everyone. */
    const val CHANGE_TITLE = "changeTitle"
}

/** What a player is told to do to stay in step with the room (the Engine's report answer). */
object WatchTogetherAdviceKinds {
    const val NONE = "none"
    const val NUDGE = "nudge"
    const val SEEK = "seek"
    const val HOLD = "hold"
}

/** Why a join or command was refused (the `code` of the Engine's problem answer). */
object WatchTogetherRefusals {
    const val NOT_SIGNED_IN = "not-signed-in"
    const val NO_ACCESS_TO_TITLE = "no-access-to-title"
    const val KID_NOT_ALLOWED = "kid-not-allowed"
    const val INVITES_OFF = "invites-off"
    const val NOT_INVITED = "not-invited"
    const val NOT_MEMBER = "not-member"
    const val NOT_FOUND = "not-found"
    const val HOST_ONLY = "host-only"
    const val FULL = "full"
    const val NOT_SET_UP_FOR_AWAY = "not-set-up-for-away"
    const val UNAVAILABLE = "unavailable"
}

data class WatchTogetherMember(
    val profileId: String,
    val displayName: String,
    val avatarColor: String?,
    val isHost: Boolean,
    /** The member's picture is still loading (the room may be waiting for them). */
    val isBuffering: Boolean,
    /** The room stopped waiting for this member; they should catch up. */
    val isBehind: Boolean,
)

/** Who did the last thing and what, so a screen can show "Alex paused" for three seconds. [atText] is the Engine's time, kept as text to tell one action from the next. */
data class WatchTogetherLastAction(
    val profileId: String,
    val displayName: String,
    val action: String,
    val atText: String,
)

/**
 * The room as every member sees it. The Engine is the clock: the room's position now is [positionSeconds] plus the time since the Engine's
 * `serverTimeUtc` times [rate] while [state] is playing; the report answer does that sum, so the app never needs the Engine's clock.
 */
data class WatchTogetherSession(
    val sessionId: String,
    /** The file everyone is playing (the chosen episode for a show). */
    val assetId: String,
    /** The title's page id as the person who chose it knew it; null when the chooser sent none. */
    val workId: String?,
    val state: String,
    val positionSeconds: Double,
    val rate: Double,
    /** Goes up on every change; a reading older than what the app holds is ignored. */
    val version: Long,
    val hostOnlyControl: Boolean,
    val waitingForProfileId: String?,
    val members: List<WatchTogetherMember>,
    val lastAction: WatchTogetherLastAction?,
)

/** An invitation waiting for the signed-in person. */
data class WatchTogetherInvite(
    val sessionId: String,
    val assetId: String,
    val workId: String?,
    val hostDisplayName: String,
    val invitedAtMs: Long,
)

/** The Engine's answer to a position report: what to do to stay within about 1.5 seconds of the room. */
data class WatchTogetherSyncAdvice(
    /** One of [WatchTogetherAdviceKinds]. */
    val action: String,
    val targetPositionSeconds: Double,
    /** The speed to play at: the room's speed, nudged while catching up. */
    val speedFactor: Double,
    val driftSeconds: Double,
    /** True only when the player is more than 3 seconds out. */
    val showCatchingUp: Boolean,
    /** The room stopped waiting for this player. */
    val suggestLowerQuality: Boolean,
    val state: String,
    val rate: Double,
    val version: Long,
)

/** What this person asked the room to do (the body of `POST /sessions/{id}/control`). */
data class WatchTogetherControl(
    val action: String,
    val positionSeconds: Double? = null,
    val rate: Double? = null,
    val assetId: String? = null,
    val workId: String? = null,
) {
    fun toJson(): JSONObject {
        val body = JSONObject().put("action", action)
        positionSeconds?.takeIf { it.isFinite() }?.let { body.put("positionSeconds", max(0.0, it)) }
        rate?.takeIf { it.isFinite() && it > 0.0 }?.let { body.put("rate", it) }
        assetId?.takeIf { it.isNotBlank() }?.let { body.put("assetId", it) }
        // The Engine reads a page id as a Guid; anything else would make it refuse the whole request.
        WatchTogetherIds.guidOrNull(workId)?.let { body.put("workId", it) }
        return body
    }
}

object WatchTogetherIds {
    private const val EMPTY = "00000000-0000-0000-0000-000000000000"
    private val guid = Regex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")

    /** Ids are Guids the Engine wrote in lower case; players and routes may hold them in another case. */
    fun same(first: String?, second: String?): Boolean = first != null && second != null && first.equals(second, ignoreCase = true)

    /** [value] when it is a real (non-empty) Guid, otherwise null. */
    fun guidOrNull(value: String?): String? {
        val text = value?.trim()?.takeIf { it.isNotEmpty() } ?: return null
        return text.takeIf { guid.matches(it) && !it.equals(EMPTY, ignoreCase = true) }
    }
}

// ---- Readers ----

internal fun parseWatchTogetherMember(json: JSONObject): WatchTogetherMember = WatchTogetherMember(
    profileId = json.optString("profileId"),
    displayName = json.optString("displayName"),
    avatarColor = json.optionalString("avatarColor"),
    isHost = json.optBoolean("isHost"),
    isBuffering = json.optBoolean("isBuffering"),
    isBehind = json.optBoolean("isBehind"),
)

internal fun parseWatchTogetherLastAction(json: JSONObject): WatchTogetherLastAction = WatchTogetherLastAction(
    profileId = json.optString("profileId"),
    displayName = json.optString("displayName"),
    action = json.optString("action"),
    atText = json.optString("atUtc"),
)

internal fun parseWatchTogetherSession(json: JSONObject): WatchTogetherSession = WatchTogetherSession(
    sessionId = json.getString("sessionId"),
    assetId = json.getString("assetId"),
    workId = WatchTogetherIds.guidOrNull(json.optionalString("workId")),
    state = json.optString("state", WatchTogetherPlayStates.PAUSED),
    positionSeconds = json.optDouble("positionSeconds", 0.0),
    rate = json.optDouble("rate", 1.0).takeIf { it > 0.0 } ?: 1.0,
    version = json.optLong("version"),
    hostOnlyControl = json.optBoolean("hostOnlyControl"),
    waitingForProfileId = WatchTogetherIds.guidOrNull(json.optionalString("waitingForProfileId")),
    members = json.optJSONArray("members")?.objects(::parseWatchTogetherMember).orEmpty(),
    lastAction = json.optJSONObject("lastAction")?.let(::parseWatchTogetherLastAction),
)

internal fun parseWatchTogetherInvite(json: JSONObject): WatchTogetherInvite = WatchTogetherInvite(
    sessionId = json.getString("sessionId"),
    assetId = json.getString("assetId"),
    workId = WatchTogetherIds.guidOrNull(json.optionalString("workId")),
    hostDisplayName = json.optString("hostDisplayName"),
    invitedAtMs = OfflineLogic.parseIsoMillis(json.optionalString("invitedAtUtc")) ?: 0L,
)

/** The answer of `GET /invites`: `{ "invites": [...] }`. */
internal fun parseWatchTogetherInvites(json: JSONObject): List<WatchTogetherInvite> =
    json.optJSONArray("invites")?.objects(::parseWatchTogetherInvite).orEmpty()

internal fun parseWatchTogetherAdvice(json: JSONObject): WatchTogetherSyncAdvice = WatchTogetherSyncAdvice(
    action = json.optString("action", WatchTogetherAdviceKinds.NONE),
    targetPositionSeconds = json.optDouble("targetPositionSeconds", 0.0),
    speedFactor = json.optDouble("speedFactor", 1.0).takeIf { it > 0.0 } ?: 1.0,
    driftSeconds = json.optDouble("driftSeconds", 0.0),
    showCatchingUp = json.optBoolean("showCatchingUp"),
    suggestLowerQuality = json.optBoolean("suggestLowerQuality"),
    state = json.optString("state", WatchTogetherPlayStates.PAUSED),
    rate = json.optDouble("rate", 1.0).takeIf { it > 0.0 } ?: 1.0,
    version = json.optLong("version"),
)

/** The body of `POST /sessions/{id}/report`. */
internal fun watchTogetherReportBody(positionSeconds: Double, isBuffering: Boolean): JSONObject =
    JSONObject()
        .put("positionSeconds", if (positionSeconds.isFinite()) max(0.0, positionSeconds) else 0.0)
        .put("isBuffering", isBuffering)
