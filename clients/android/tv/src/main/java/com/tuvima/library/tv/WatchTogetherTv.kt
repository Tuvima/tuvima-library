package com.tuvima.library.tv

import android.content.Context
import android.content.ContextWrapper
import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import com.tuvima.library.core.PhoneShellLogic
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TuvimaHttpException
import com.tuvima.library.core.TvScreenKind
import com.tuvima.library.core.TvTogetherRules
import com.tuvima.library.core.WatchTogetherCall
import com.tuvima.library.core.WatchTogetherChatController
import com.tuvima.library.core.WatchTogetherDriver
import com.tuvima.library.core.WatchTogetherIds
import com.tuvima.library.core.WatchTogetherInvite
import com.tuvima.library.core.WatchTogetherMember
import com.tuvima.library.core.WatchTogetherPlayerPort
import com.tuvima.library.core.WatchTogetherRoom
import com.tuvima.library.core.WatchTogetherRoomState
import com.tuvima.library.core.WatchTogetherWording
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import java.io.IOException

// Watch Together on Android TV (spec watch-together-v5, WP5): an invitation card over the browsing screens, Join, and a small strip over the
// video while the room plays in step. The room, the polling and the staying in step are `core` (WatchTogetherRoom, WatchTogetherDriver, shared
// with the phone); this file is only the screens and the glue to the television player. The television follows the room's changes and never
// picks another episode itself (TvTogetherRules). The remote is the only input: the card's two buttons take focus, the strip takes none, and
// leaving is a tool of the player's own tool row. Chat (read-only) is in WatchTogetherChatTv.kt. No toasts. Written without the Android SDK to hand: uncompiled.

/** What the name of a title is worth waiting for before an invitation or a join goes on without it. */
private const val TITLE_WAIT_MS = 1_500L

/** A title's name as the details page gives it, for the invitation card. */
internal data class TogetherTitle(val title: String, val subtitle: String?, val showId: String?)

/**
 * Reads the name of the title a room is watching from its page (`/details/work/{id}`). Best effort: a title the server cannot name, a slow
 * server or no connection just leaves the card's generic line ("A film or episode from this Library").
 */
internal suspend fun togetherTitle(client: TuvimaClient, workId: String?): TogetherTitle? {
    val id = WatchTogetherIds.guidOrNull(workId) ?: return null
    return try {
        val detail = withTimeoutOrNull(TITLE_WAIT_MS) { client.detailPage("work", id) } ?: return null
        TogetherTitle(detail.title, detail.subtitle, detail.showId)
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (unreachable: IOException) {
        // Best effort by design: the title's name is a nicety, the room works without it.
        null
    } catch (refused: TuvimaHttpException) {
        // The server has no page by that id for this profile; the generic line stands.
        null
    } catch (unreadable: org.json.JSONException) {
        // An answer this app cannot read gives no name either.
        null
    }
}

private tailrec fun Context.findComponentActivity(): ComponentActivity? = when (this) {
    is ComponentActivity -> this
    is ContextWrapper -> baseContext.findComponentActivity()
    else -> null
}

/**
 * The invitation card, drawn over the browsing screens. It asks the Engine for waiting invitations about every two seconds while the app is on
 * screen (the television has no live channel). Join joins the room and opens the player, which then keeps itself in step with the room; Back
 * and Not now turn the invitation down. [play] starts the player: asset id, the title's name, the details type and id, and the session id.
 */
@Composable
internal fun TvTogetherInviteHost(
    application: TuvimaTvApplication,
    client: TuvimaClient,
    screen: TvScreenKind,
    play: (assetId: String, title: String?, entityType: String, entityId: String, sessionId: String) -> Unit,
) {
    val room = remember(client) { application.together(client) }
    val state by room.state.collectAsState()
    val scope = rememberCoroutineScope()
    val activity = LocalContext.current.findComponentActivity()
    var joining by remember { mutableStateOf(false) }
    val titles = remember(room) { mutableStateMapOf<String, String>() }
    val looking = TvTogetherRules.lookForInvites(screen)
    val invite = state.invites.firstOrNull()

    LaunchedEffect(room, looking) {
        if (!looking) return@LaunchedEffect
        while (true) {
            // Only while this screen is showing: nothing is asked while the player (or another app) is on top.
            if (activity == null || activity.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) {
                if (!room.state.value.inSession) room.refreshInvites()
            }
            delay(WatchTogetherDriver.POLL_EVERY_MS)
        }
    }
    LaunchedEffect(invite?.sessionId) {
        val waiting = invite ?: return@LaunchedEffect
        if (titles[waiting.sessionId] == null) {
            togetherTitle(client, waiting.workId)?.let { titles[waiting.sessionId] = it.title }
        }
    }

    if (!looking || state.inSession) return
    if (invite != null) {
        TvTogetherInviteCard(
            invite = invite,
            title = titles[invite.sessionId],
            problem = state.notice,
            joining = joining,
            onJoin = {
                scope.launch {
                    joining = true
                    try {
                        joinAndPlay(room, client, invite, play)
                    } finally {
                        joining = false
                    }
                }
            },
            onNotNow = { scope.launch { room.decline(invite) } },
        )
    } else if (state.notice != null) {
        TvTogetherNoteCard(state.notice.orEmpty(), onClose = room::clearNotice)
    }
}

private suspend fun joinAndPlay(
    room: WatchTogetherRoom,
    client: TuvimaClient,
    invite: WatchTogetherInvite,
    play: (String, String?, String, String, String) -> Unit,
) {
    val call = room.join(invite)
    if (call !is WatchTogetherCall.Ok) return
    val joined = call.value
    val workId = WatchTogetherIds.guidOrNull(joined.workId ?: invite.workId)
    val line = togetherTitle(client, workId)
    // The player reads the title's page itself ("work" finds a film, or the show an episode belongs to) and plays in step with the room.
    play(joined.assetId, line?.title, if (workId != null) "work" else "", workId.orEmpty(), joined.sessionId)
}

/** "Maya invited you to watch together", the title, and Join / Not now. A refusal on Join ("ask a parent") is said here in place. */
@Composable
private fun TvTogetherInviteCard(
    invite: WatchTogetherInvite,
    title: String?,
    problem: String?,
    joining: Boolean,
    onJoin: () -> Unit,
    onNotNow: () -> Unit,
) {
    val joinFocus = remember { FocusRequester() }
    // Join has focus at once, so one press of Select on the remote joins; Back (a dismiss) is Not now.
    LaunchedEffect(invite.sessionId) {
        withFrameNanos { }
        joinFocus.requestFocus()
    }
    AlertDialog(
        onDismissRequest = onNotNow,
        title = { Text(WatchTogetherWording.inviteLine(invite.hostDisplayName), style = MaterialTheme.typography.headlineMedium) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(
                    title?.takeIf { it.isNotBlank() } ?: WatchTogetherWording.FALLBACK_TITLE,
                    style = MaterialTheme.typography.titleLarge,
                )
                problem?.let { Text(it, style = MaterialTheme.typography.titleMedium) }
            }
        },
        dismissButton = {
            Button(onClick = onNotNow, enabled = !joining) {
                Text(WatchTogetherWording.NOT_NOW.uppercase(), fontSize = 22.sp)
            }
        },
        confirmButton = {
            Button(onClick = onJoin, enabled = !joining, modifier = Modifier.focusRequester(joinFocus)) {
                Text(WatchTogetherWording.JOIN.uppercase(), fontSize = 22.sp)
            }
        },
    )
}

/** One plain sentence about a room that is over or a join that did not work, with Close (the Dashboard's ended banner). */
@Composable
private fun TvTogetherNoteCard(text: String, onClose: () -> Unit) {
    val closeFocus = remember { FocusRequester() }
    LaunchedEffect(text) {
        withFrameNanos { }
        closeFocus.requestFocus()
    }
    AlertDialog(
        onDismissRequest = onClose,
        text = { Text(text, style = MaterialTheme.typography.titleLarge) },
        confirmButton = {
            Button(onClick = onClose, modifier = Modifier.focusRequester(closeFocus)) {
                Text(WatchTogetherWording.CLOSE.uppercase(), fontSize = 22.sp)
            }
        },
    )
}

private val StripScrim = Color(0xCC000000)
private const val MAX_SHOWN_MEMBERS = 6

/**
 * The small "who is here" strip over the video: a "Together" badge, everyone in the room as a round letter, and under it who just paused or
 * jumped (for three seconds), a quiet "Catching up", the plain note for a connection that cannot keep up, and any one-line note (which goes by
 * itself after a few seconds, the television having no Close button to press). It takes no focus: the remote belongs to the player.
 */
@Composable
internal fun TvTogetherStrip(state: WatchTogetherRoomState, onCloseNotice: () -> Unit, modifier: Modifier = Modifier) {
    val session = state.session
    val notice = state.notice
    LaunchedEffect(notice) {
        if (notice != null) {
            delay(TvTogetherRules.NOTICE_SHOWN_MS)
            onCloseNotice()
        }
    }
    if (session == null && notice == null) return
    val chips = listOfNotNull(
        state.actionLabel,
        WatchTogetherWording.CATCHING_UP.takeIf { state.catchingUp },
        WatchTogetherWording.SLOW_CONNECTION.takeIf { state.suggestLowerQuality },
        notice,
    )
    Column(
        modifier.widthIn(max = 640.dp),
        horizontalAlignment = Alignment.End,
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (session != null) {
            Row(
                Modifier.clip(RoundedCornerShape(32.dp)).background(StripScrim).padding(horizontal = 20.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(WatchTogetherWording.TOGETHER, color = Color(0xFFD9C9FF), fontWeight = FontWeight.SemiBold, fontSize = 22.sp)
                session.members.take(MAX_SHOWN_MEMBERS).forEach { TvMemberDot(it) }
            }
        }
        chips.forEach { chip ->
            Text(
                chip,
                color = Color.White,
                fontSize = 22.sp,
                modifier = Modifier.clip(RoundedCornerShape(24.dp)).background(StripScrim).padding(horizontal = 20.dp, vertical = 8.dp),
            )
        }
    }
}

/** One person in the room as a round letter in their colour; dimmed while the room has stopped waiting for them. */
@Composable
private fun TvMemberDot(member: WatchTogetherMember) {
    val color = remember(member.avatarColor) {
        try {
            member.avatarColor?.let { Color(android.graphics.Color.parseColor(it)) } ?: Color(0xFF8852FC)
        } catch (notAColour: IllegalArgumentException) {
            // A colour this television cannot read falls back to the app's own purple.
            Color(0xFF8852FC)
        }
    }
    Box(
        Modifier.size(44.dp).alpha(if (member.isBehind) 0.5f else 1f).clip(CircleShape).background(color),
        contentAlignment = Alignment.Center,
    ) {
        Text(PhoneShellLogic.avatarInitial(member.displayName), color = Color.White, fontWeight = FontWeight.Bold, fontSize = 22.sp)
    }
}

/**
 * The player screen's link to a room it joined: it runs the core driver while the screen is showing, and leaves the room when the screen
 * closes (the television has no other place a room shows). [forJoinedRoom] returns null for a screen that was not opened by joining.
 */
internal class TvTogether private constructor(
    private val room: WatchTogetherRoom,
    player: WatchTogetherPlayerPort,
    private val screenScope: CoroutineScope,
    private val appScope: CoroutineScope,
    /** Chat for the room (spec watch-together-v5 WP10): read-only on a television. It follows this room and is closed with the screen. */
    val chat: WatchTogetherChatController,
) {
    private val driver = WatchTogetherDriver(room, player)
    private var job: Job? = null
    private var chatJobs = emptyList<Job>()

    val state: StateFlow<WatchTogetherRoomState> get() = room.state

    /** Starts looking at the player and the room (the screen is showing). */
    fun start() {
        if (job?.isActive == true) return
        job = screenScope.launch {
            driver.run(onError = { failure -> android.util.Log.w(TAG, "A Watch together look at the player failed", failure) })
        }
        if (chatJobs.none { it.isActive }) {
            // Chat follows the room this screen is in, and looks at its own clock once a second (typing, the 6-hour pass).
            chatJobs = listOf(
                screenScope.launch { room.state.map { it.session?.sessionId }.distinctUntilChanged().collect { chat.follow(it) } },
                screenScope.launch {
                    while (true) {
                        chat.tick()
                        delay(CHAT_TICK_MS)
                    }
                },
            )
        }
    }

    /** Stops looking (the screen went away); nothing is reported while stopped, and what the player did meanwhile is not the person's doing. */
    fun stop() {
        job?.cancel()
        job = null
        chatJobs.forEach { it.cancel() }
        chatJobs = emptyList()
        driver.settle()
    }

    /** The Leave tool: out of the room, and the person carries on watching on their own. */
    fun leaveRoom() {
        appScope.launch { room.leave() }
    }

    fun clearNotice() = room.clearNotice()

    /** The screen is closing for good: leave the room and forget any note about it. */
    fun close() {
        stop()
        chat.close()
        appScope.launch {
            room.leave()
            room.clearNotice()
        }
    }

    companion object {
        private const val TAG = "TvTogether"
        private const val CHAT_TICK_MS = 1_000L

        fun forJoinedRoom(
            application: TuvimaTvApplication,
            sessionId: String?,
            player: WatchTogetherPlayerPort,
            screenScope: CoroutineScope,
        ): TvTogether? {
            val id = sessionId?.takeIf { it.isNotBlank() } ?: return null
            val client = application.client ?: return null
            val room = application.together(client)
            // Only a screen opened by joining the room this app is in follows a room; a stale extra after a restart finds no room.
            if (!WatchTogetherIds.same(room.state.value.session?.sessionId, id)) return null
            return TvTogether(room, player, screenScope, application.togetherScope, application.chat(client))
        }
    }
}
