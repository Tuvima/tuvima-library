package com.tuvima.library.core

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlin.math.max

/** What a screen draws: the room this person is in, the invitations waiting, and the one sentence they should read. */
data class WatchTogetherRoomState(
    /** The room this person is in, or null. */
    val session: WatchTogetherSession? = null,
    /** Invitations waiting for this person, newest first. */
    val invites: List<WatchTogetherInvite> = emptyList(),
    /** One plain sentence about what just happened (a refusal, a room that ended); cleared with [WatchTogetherRoom.clearNotice]. */
    val notice: String? = null,
    /** "Maya paused", for three seconds after it happened; null the rest of the time. */
    val actionLabel: String? = null,
    /** True while this player is more than three seconds out and the room is quietly catching it up. */
    val catchingUp: Boolean = false,
    /** True when the room stopped waiting for this person's slow connection. */
    val suggestLowerQuality: Boolean = false,
) {
    val inSession: Boolean get() = session != null
}

/**
 * The one Watch Together room this app is in, and the invitations waiting for the person (the Dashboard's WatchTogetherState, with polling in
 * place of its live channel). It holds nothing the Engine does not: the room is the Engine's, and this is the app's picture of it, refreshed
 * by [refreshInvites], [refreshSession] and the version that every report answer carries. Call it from one thread (the app's main thread);
 * [state] is what screens read. Every sentence the person reads is plain words: no codes, no toasts.
 */
class WatchTogetherRoom(
    private val api: WatchTogetherApi,
    /** The profile signed in on this device now; a room belongs to the profile that joined it. */
    private val activeProfileId: () -> String? = { null },
    private val nowMs: () -> Long = System::currentTimeMillis,
) {
    private val mutableState = MutableStateFlow(WatchTogetherRoomState())
    val state: StateFlow<WatchTogetherRoomState> = mutableState.asStateFlow()

    private var sessionProfileId: String? = null
    private var lastActionKey: String? = null
    private var actionShownUntilMs = 0L

    // -- Invitations ----------------------------------------------------------------------------------------------

    /** Reads the invitations waiting for this person (the app has no live channel, so it asks about every two seconds). */
    suspend fun refreshInvites() {
        ensureSameProfile()
        val call = api.invites()
        if (call !is WatchTogetherCall.Ok) return
        val current = mutableState.value.session
        val wanted = call.value
            .filter { invite -> current == null || !WatchTogetherIds.same(invite.sessionId, current.sessionId) }
            .sortedByDescending { it.invitedAtMs }
        if (wanted.map { it.sessionId } == mutableState.value.invites.map { it.sessionId }) return
        mutableState.update { it.copy(invites = wanted) }
    }

    /** Joins the room an invitation names. On a refusal the Engine's own sentence becomes the [WatchTogetherRoomState.notice]. */
    suspend fun join(invite: WatchTogetherInvite): WatchTogetherCall<WatchTogetherSession> {
        val call = api.join(invite.sessionId)
        when (call) {
            is WatchTogetherCall.Ok -> enter(call.value)
            is WatchTogetherCall.Refused -> {
                // A room that is gone or never invited this person is not worth offering again.
                if (call.code == WatchTogetherRefusals.NOT_FOUND || call.code == WatchTogetherRefusals.NOT_INVITED) removeInvite(invite.sessionId)
                setNotice(call.message)
            }
            is WatchTogetherCall.Down -> setNotice(WatchTogetherWording.UNREACHABLE)
        }
        return call
    }

    /** Turns an invitation down. It goes at once; a decline the Engine did not hear only leaves the invitation to expire with the room. */
    suspend fun decline(invite: WatchTogetherInvite) {
        removeInvite(invite.sessionId)
        api.decline(invite.sessionId)
    }

    /** Leaves on this side whatever the Engine answers: a room that cannot be reached drops a silent member by itself. */
    suspend fun leave() {
        val room = mutableState.value.session ?: return
        clear(null)
        api.leave(room.sessionId)
    }

    // -- In the room ----------------------------------------------------------------------------------------------

    /** Tells the room what this person did (pause, play, seek, speed) or that they chose another title. */
    suspend fun control(request: WatchTogetherControl): WatchTogetherCall<WatchTogetherSession> {
        val room = mutableState.value.session
            ?: return WatchTogetherCall.Refused(WatchTogetherRefusals.NOT_FOUND, WatchTogetherWording.NOT_IN_SESSION)
        val call = api.control(room.sessionId, request)
        when (call) {
            is WatchTogetherCall.Ok -> apply(call.value, force = true)
            is WatchTogetherCall.Refused -> afterRefusal(room.sessionId, call.code, call.message)
            is WatchTogetherCall.Down -> Unit
        }
        return call
    }

    /**
     * This player's place. Returns what the player should do to stay in step, or null when there is nothing to do or the room is gone.
     * When the answer shows the room moved on (its version is newer than ours), the room is read again so the title and the strip follow.
     */
    suspend fun report(positionSeconds: Double, isBuffering: Boolean): WatchTogetherSyncAdvice? {
        val room = mutableState.value.session ?: return null
        val call = api.report(room.sessionId, max(0.0, positionSeconds), isBuffering)
        if (call is WatchTogetherCall.Refused) afterRefusal(room.sessionId, call.code, call.message)
        if (call !is WatchTogetherCall.Ok) return null
        val advice = call.value

        mutableState.update { it.copy(catchingUp = advice.showCatchingUp, suggestLowerQuality = advice.suggestLowerQuality) }
        val current = mutableState.value.session
        if (current != null && WatchTogetherIds.same(current.sessionId, room.sessionId) && advice.version > current.version) {
            refreshSession()
        }
        return advice
    }

    /** Reads the room again (every two seconds while the player cannot report, and whenever a report shows a newer version). */
    suspend fun refreshSession() {
        val room = mutableState.value.session ?: return
        when (val call = api.session(room.sessionId)) {
            is WatchTogetherCall.Ok -> apply(call.value, force = false)
            is WatchTogetherCall.Refused -> afterRefusal(room.sessionId, call.code, call.message)
            is WatchTogetherCall.Down -> Unit
        }
    }

    /** Clears "Maya paused" once its three seconds are over. Call it on every tick of the player loop. */
    fun expireActionLabel(now: Long) {
        if (mutableState.value.actionLabel != null && now >= actionShownUntilMs) {
            mutableState.update { it.copy(actionLabel = null) }
        }
    }

    /** The person switched profile: a room belongs to the profile that joined it, so it is let go of here (the Engine drops a silent member itself). */
    fun ensureSameProfile() {
        val joined = sessionProfileId
        val now = activeProfileId()
        if (mutableState.value.session != null && joined != null && now != null && joined != now) clear(null)
    }

    /** Forgets the room and the invitations without telling the Engine (a profile switch or sign-out). */
    fun reset() {
        sessionProfileId = null
        lastActionKey = null
        actionShownUntilMs = 0L
        mutableState.value = WatchTogetherRoomState()
    }

    /** Says one plain sentence in place (it stays until the person closes it). */
    fun say(sentence: String) = setNotice(sentence)

    fun clearNotice() {
        if (mutableState.value.notice != null) mutableState.update { it.copy(notice = null) }
    }

    // -- Inside ---------------------------------------------------------------------------------------------------

    private fun enter(room: WatchTogetherSession) {
        sessionProfileId = activeProfileId()
        lastActionKey = null
        actionShownUntilMs = 0L
        mutableState.update { current ->
            current.copy(
                session = room,
                invites = current.invites.filterNot { WatchTogetherIds.same(it.sessionId, room.sessionId) },
                notice = null,
                actionLabel = null,
                catchingUp = false,
                suggestLowerQuality = false,
            )
        }
    }

    private fun apply(incoming: WatchTogetherSession, force: Boolean) {
        val current = mutableState.value.session ?: return
        if (!WatchTogetherIds.same(current.sessionId, incoming.sessionId) || (!force && incoming.version < current.version)) return
        noteAction(incoming.lastAction)
        mutableState.update { it.copy(session = incoming, actionLabel = labelNow(incoming.lastAction)) }
    }

    private fun noteAction(action: WatchTogetherLastAction?) {
        if (action == null) return
        val key = "${action.profileId}|${action.action}|${action.atText}"
        if (key == lastActionKey) return
        lastActionKey = key
        actionShownUntilMs = nowMs() + WatchTogetherWording.ACTION_SHOWN_MS
    }

    private fun labelNow(action: WatchTogetherLastAction?): String? =
        if (action == null || nowMs() >= actionShownUntilMs) null else WatchTogetherWording.actionLabel(action)

    private fun afterRefusal(sessionId: String, code: String, message: String) {
        val current = mutableState.value.session
        val gone = code == WatchTogetherRefusals.NOT_MEMBER || code == WatchTogetherRefusals.NOT_FOUND
        if (gone && current != null && WatchTogetherIds.same(current.sessionId, sessionId)) {
            // A room that no longer knows this person is over for them.
            clear(WatchTogetherWording.SESSION_ENDED)
        } else if (code == WatchTogetherRefusals.HOST_ONLY ||
            code == WatchTogetherRefusals.NO_ACCESS_TO_TITLE ||
            code == WatchTogetherRefusals.KID_NOT_ALLOWED
        ) {
            // A host-only room, a title this profile may not watch: the Engine's own sentence. Anything else (a hiccup) leaves them in it.
            setNotice(message)
        }
    }

    private fun clear(notice: String?) {
        sessionProfileId = null
        lastActionKey = null
        actionShownUntilMs = 0L
        mutableState.update {
            it.copy(session = null, notice = notice, actionLabel = null, catchingUp = false, suggestLowerQuality = false)
        }
    }

    private fun setNotice(sentence: String) = mutableState.update { it.copy(notice = sentence) }

    private fun removeInvite(sessionId: String) {
        mutableState.update { current ->
            current.copy(invites = current.invites.filterNot { WatchTogetherIds.same(it.sessionId, sessionId) })
        }
    }
}
