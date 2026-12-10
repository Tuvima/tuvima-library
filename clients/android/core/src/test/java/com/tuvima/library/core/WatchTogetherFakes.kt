package com.tuvima.library.core

/** A hand-written stand-in for the Engine's Watch Together routes: one room, scripted answers, and a record of every call. */
internal class FakeWatchTogetherEngine : WatchTogetherApi {
    var room: WatchTogetherSession? = null
    var waiting = mutableListOf<WatchTogetherInvite>()

    /** When set, [join] answers this refusal. */
    var joinRefusal: WatchTogetherCall.Refused? = null

    /** When set, [control] answers this refusal and changes nothing. */
    var controlRefusal: WatchTogetherCall.Refused? = null

    /** When true the room is gone: [session] and [report] answer a refusal like the Engine does for a room that ended. */
    var roomGone = false

    /** What the next report answers for "show Catching up" and "suggest lower quality". */
    var showCatchingUp = false
    var suggestLowerQuality = false

    /** When true every call answers that the Engine could not be reached. */
    var down = false

    val calls = mutableListOf<String>()
    val controls = mutableListOf<WatchTogetherControl>()
    val reports = mutableListOf<Pair<Double, Boolean>>()
    private var lastReportedPosition = 0.0

    private fun refusedGone() = WatchTogetherCall.Refused(WatchTogetherRefusals.NOT_FOUND, "That session is not available.")

    /** Changes the room the way another member would: the version goes up, as on the Engine. */
    fun change(edit: (WatchTogetherSession) -> WatchTogetherSession) {
        val current = room ?: return
        room = edit(current).copy(version = current.version + 1)
    }

    override suspend fun invites(): WatchTogetherCall<List<WatchTogetherInvite>> {
        calls.add("invites")
        return if (down) WatchTogetherCall.Down("down") else WatchTogetherCall.Ok(waiting.toList())
    }

    override suspend fun session(sessionId: String): WatchTogetherCall<WatchTogetherSession> {
        calls.add("session")
        if (down) return WatchTogetherCall.Down("down")
        val current = room
        return if (roomGone || current == null) refusedGone() else WatchTogetherCall.Ok(current)
    }

    override suspend fun join(sessionId: String): WatchTogetherCall<WatchTogetherSession> {
        calls.add("join")
        if (down) return WatchTogetherCall.Down("down")
        joinRefusal?.let { return it }
        val current = room ?: return refusedGone()
        return WatchTogetherCall.Ok(current)
    }

    override suspend fun decline(sessionId: String): WatchTogetherCall<Unit> {
        calls.add("decline")
        waiting.removeAll { it.sessionId == sessionId }
        return WatchTogetherCall.Ok(Unit)
    }

    override suspend fun leave(sessionId: String): WatchTogetherCall<Unit> {
        calls.add("leave")
        return WatchTogetherCall.Ok(Unit)
    }

    override suspend fun control(sessionId: String, request: WatchTogetherControl): WatchTogetherCall<WatchTogetherSession> {
        calls.add("control")
        if (down) return WatchTogetherCall.Down("down")
        controlRefusal?.let { return it }
        val current = room ?: return refusedGone()
        controls.add(request)
        change { session ->
            when (request.action) {
                WatchTogetherControlActions.PLAY -> session.copy(state = WatchTogetherPlayStates.PLAYING, positionSeconds = lastReportedPosition)
                WatchTogetherControlActions.PAUSE -> session.copy(state = WatchTogetherPlayStates.PAUSED, positionSeconds = lastReportedPosition)
                WatchTogetherControlActions.SEEK -> session.copy(positionSeconds = request.positionSeconds ?: session.positionSeconds)
                WatchTogetherControlActions.SPEED -> session.copy(rate = request.rate ?: session.rate)
                WatchTogetherControlActions.CHANGE_TITLE -> session.copy(assetId = request.assetId ?: session.assetId, workId = request.workId, positionSeconds = 0.0)
                else -> session
            }
        }
        return WatchTogetherCall.Ok(room ?: current)
    }

    override suspend fun report(sessionId: String, positionSeconds: Double, isBuffering: Boolean): WatchTogetherCall<WatchTogetherSyncAdvice> {
        calls.add("report")
        if (down) return WatchTogetherCall.Down("down")
        val current = room
        if (roomGone || current == null) return refusedGone()
        reports.add(positionSeconds to isBuffering)
        lastReportedPosition = positionSeconds
        val paused = current.state != WatchTogetherPlayStates.PLAYING
        val drift = positionSeconds - current.positionSeconds
        val action = when {
            paused -> WatchTogetherAdviceKinds.HOLD
            kotlin.math.abs(drift) > 2.5 -> WatchTogetherAdviceKinds.SEEK
            else -> WatchTogetherAdviceKinds.NONE
        }
        return WatchTogetherCall.Ok(
            WatchTogetherSyncAdvice(
                action = action,
                targetPositionSeconds = current.positionSeconds,
                speedFactor = current.rate,
                driftSeconds = drift,
                showCatchingUp = showCatchingUp,
                suggestLowerQuality = suggestLowerQuality,
                state = current.state,
                rate = current.rate,
                version = current.version,
            ),
        )
    }
}

internal fun roomSession(
    state: String = WatchTogetherPlayStates.PLAYING,
    positionSeconds: Double = 0.0,
    assetId: String = "asset-a",
    version: Long = 1L,
    rate: Double = 1.0,
    workId: String? = null,
    lastAction: WatchTogetherLastAction? = null,
) = WatchTogetherSession(
    sessionId = "session-1",
    assetId = assetId,
    workId = workId,
    state = state,
    positionSeconds = positionSeconds,
    rate = rate,
    version = version,
    hostOnlyControl = false,
    waitingForProfileId = null,
    members = listOf(WatchTogetherMember("p1", "Maya", null, isHost = true, isBuffering = false, isBehind = false)),
    lastAction = lastAction,
)

internal fun invite(sessionId: String = "session-1", invitedAtMs: Long = 1_000L, host: String = "Maya") =
    WatchTogetherInvite(sessionId, "asset-a", null, host, invitedAtMs)

/** A hand-written player: what the person sees, and a record of everything Watch together asked of it. */
internal class FakeWatchTogetherPlayer : WatchTogetherPlayerPort {
    var available = true
    var assetId = "asset-a"
    var workId: String? = null
    var playing = true
    var position = 0.0
    var rate = 1.0
    var buffering = false
    var openAccepted = true

    val opened = mutableListOf<String>()
    val seeks = mutableListOf<Double>()
    val rates = mutableListOf<Double>()
    var pauses = 0
    var plays = 0

    override fun snapshot(): WatchTogetherPlayerSnapshot? =
        if (available) WatchTogetherPlayerSnapshot(assetId, workId, playing, position, rate, buffering) else null

    override fun play() {
        plays += 1
        playing = true
    }

    override fun pause() {
        pauses += 1
        playing = false
    }

    override fun seekTo(seconds: Double) {
        seeks.add(seconds)
        position = seconds
    }

    override fun changeRate(rate: Double) {
        rates.add(rate)
        this.rate = rate
    }

    override fun openTitle(assetId: String, workId: String?): Boolean {
        opened.add(assetId)
        return openAccepted
    }
}
