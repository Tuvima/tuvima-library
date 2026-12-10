package com.tuvima.library.core

import kotlinx.coroutines.CancellationException
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException

/**
 * What one Watch Together call came back with. A refusal is an expected answer (no access to the title, a Kid's profile without a parent's
 * yes, a room that is gone), carrying the Engine's code and plain sentence; [Down] means the Engine could not be reached or answered
 * something unreadable. Neither is thrown, so a polling loop never needs a try block.
 */
sealed interface WatchTogetherCall<out T> {
    data class Ok<T>(val value: T) : WatchTogetherCall<T>

    /** [code] is one of [WatchTogetherRefusals]; [message] is the Engine's own sentence, to show as it is. */
    data class Refused(val code: String, val message: String) : WatchTogetherCall<Nothing>

    data class Down(val reason: String) : WatchTogetherCall<Nothing>
}

/**
 * The seven calls Watch Together makes, as an interface so the room and the player driver can be driven (and tested) without a network.
 * [watchTogetherApi] is the real one. The app has no live channel, so it polls [invites] and [session] and reports its position.
 */
interface WatchTogetherApi {
    /** Invitations waiting for the signed-in person. */
    suspend fun invites(): WatchTogetherCall<List<WatchTogetherInvite>>

    /** The room as a member sees it (members only). */
    suspend fun session(sessionId: String): WatchTogetherCall<WatchTogetherSession>

    suspend fun join(sessionId: String): WatchTogetherCall<WatchTogetherSession>

    suspend fun decline(sessionId: String): WatchTogetherCall<Unit>

    suspend fun leave(sessionId: String): WatchTogetherCall<Unit>

    /** Play, pause, seek, speed or title change for everyone. */
    suspend fun control(sessionId: String, request: WatchTogetherControl): WatchTogetherCall<WatchTogetherSession>

    /** This player's place, every couple of seconds; the answer says what to do to stay in step. */
    suspend fun report(sessionId: String, positionSeconds: Double, isBuffering: Boolean): WatchTogetherCall<WatchTogetherSyncAdvice>
}

/** The Watch Together calls through this paired app's authenticated client. */
fun TuvimaClient.watchTogetherApi(): WatchTogetherApi = object : WatchTogetherApi {
    override suspend fun invites(): WatchTogetherCall<List<WatchTogetherInvite>> =
        watchTogetherCall { watchTogetherInvites() }

    override suspend fun session(sessionId: String): WatchTogetherCall<WatchTogetherSession> =
        watchTogetherCall { watchTogetherSession(sessionId) }

    override suspend fun join(sessionId: String): WatchTogetherCall<WatchTogetherSession> =
        watchTogetherCall { joinWatchTogether(sessionId) }

    override suspend fun decline(sessionId: String): WatchTogetherCall<Unit> =
        watchTogetherCall { declineWatchTogether(sessionId) }.noContent()

    override suspend fun leave(sessionId: String): WatchTogetherCall<Unit> =
        watchTogetherCall { leaveWatchTogether(sessionId) }.noContent()

    override suspend fun control(sessionId: String, request: WatchTogetherControl): WatchTogetherCall<WatchTogetherSession> =
        watchTogetherCall { controlWatchTogether(sessionId, request) }

    override suspend fun report(sessionId: String, positionSeconds: Double, isBuffering: Boolean): WatchTogetherCall<WatchTogetherSyncAdvice> =
        watchTogetherCall { reportWatchTogether(sessionId, positionSeconds, isBuffering) }
}

/** Runs one call and turns what it throws into the answer the room reads; cancellation passes through untouched. */
internal suspend fun <T> watchTogetherCall(block: suspend () -> T): WatchTogetherCall<T> = try {
    WatchTogetherCall.Ok(block())
} catch (error: TuvimaHttpException) {
    WatchTogetherCalls.fromHttp(error.statusCode, error.responseBody)
} catch (error: IOException) {
    WatchTogetherCall.Down(error.message ?: "No connection")
} catch (error: JSONException) {
    WatchTogetherCall.Down("The server's answer could not be read.")
} catch (error: ProfileChangedException) {
    WatchTogetherCall.Down("The profile changed.")
} catch (error: SessionRevokedException) {
    WatchTogetherCall.Down("This device was signed out.")
} catch (error: CancellationException) {
    throw error
} catch (error: IllegalStateException) {
    // The client says "This device is not paired." this way (a sign-out raced a poll); nothing for the person to read.
    WatchTogetherCall.Down("This device is not signed in.")
}

/** A status-only call (decline and leave answer 204): any 2xx is success, anything else is read like a refusal with no body. */
private fun WatchTogetherCall<Int>.noContent(): WatchTogetherCall<Unit> = when (this) {
    is WatchTogetherCall.Ok -> if (value in 200..299) WatchTogetherCall.Ok(Unit) else WatchTogetherCalls.fromHttp(value, "")
    is WatchTogetherCall.Refused -> WatchTogetherCall.Refused(code, message)
    is WatchTogetherCall.Down -> WatchTogetherCall.Down(reason)
}

object WatchTogetherCalls {
    /** Said when the Engine refuses without a sentence of its own. */
    const val UNAVAILABLE_MESSAGE = "Watch together is not available right now."

    /**
     * Not signed in, not allowed, not found, full, or a bad request: the Engine's own code and sentence (its problem answer's `code` and
     * `detail`), kept as they are. A 404 or 409 without a code of its own still says which of the two it was. Any other status is the
     * Engine being unreachable or broken, not a refusal.
     */
    fun fromHttp(status: Int, body: String): WatchTogetherCall<Nothing> {
        if (status != 400 && status != 403 && status != 404 && status != 409) {
            return WatchTogetherCall.Down("HTTP $status")
        }
        val problem = runCatching { JSONObject(body) }.getOrNull()
        val code = problem?.optionalString("code") ?: when (status) {
            404 -> WatchTogetherRefusals.NOT_FOUND
            409 -> WatchTogetherRefusals.FULL
            else -> WatchTogetherRefusals.UNAVAILABLE
        }
        val message = problem?.optionalString("detail") ?: UNAVAILABLE_MESSAGE
        return WatchTogetherCall.Refused(code, message)
    }
}
