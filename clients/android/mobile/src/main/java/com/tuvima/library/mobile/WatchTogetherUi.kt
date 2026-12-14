package com.tuvima.library.mobile

import android.content.Context
import android.content.ContextWrapper
import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import com.tuvima.library.core.PhoneShellLogic
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TuvimaHttpException
import com.tuvima.library.core.WatchTogetherCall
import com.tuvima.library.core.WatchTogetherChatController
import com.tuvima.library.core.WatchTogetherChatUiState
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

// Watch Together on the phone and tablet (spec watch-together-v5, WP4): an invitation card over the app, Join, and a small strip over the video
// while the room plays in step. The room, the polling and the staying in step are `core` (WatchTogetherRoom, WatchTogetherDriver); this file
// is only the screens and the glue to the video player. Dark only, existing tokens, 44 dp controls, no toasts. Chat is in WatchTogetherChatUi.kt.

/** What the name of a title is worth waiting for before an invitation or a join goes on without it. */
private const val TITLE_WAIT_MS = 1_500L

/** A title's name as the details page gives it, for the invitation card and the video screen's header. */
internal data class TogetherTitle(val title: String, val subtitle: String?, val showId: String?)

/**
 * Reads the name of the title a room is watching from its page (`/details/work/{id}`). Best effort: a title the server cannot name, a slow
 * server or no connection just leaves the card's generic line ("A film or episode from this Library") and the player's own header.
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
 * The invitation card and the note under it, drawn over the whole app (as the Dashboard draws its invite banner). It asks the Engine for waiting
 * invitations about every two seconds while the app is on screen (the phone has no live channel), and Join joins the room and opens the
 * video player, which then keeps itself in step with the room.
 */
@Composable
internal fun WatchTogetherInviteHost(
    application: TuvimaMobileApplication,
    client: TuvimaClient,
    play: (PlayRequest) -> Unit,
    modifier: Modifier = Modifier,
) {
    val room = remember(client) { application.together(client) }
    val state by room.state.collectAsState()
    val scope = rememberCoroutineScope()
    val activity = LocalContext.current.findComponentActivity()
    var joining by remember { mutableStateOf(false) }
    val titles = remember(room) { mutableStateMapOf<String, String>() }
    val invite = state.invites.firstOrNull()

    LaunchedEffect(room) {
        while (true) {
            // Only while this screen is showing: nothing is asked while the app is in the background.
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

    if (invite != null && !state.inSession) {
        WatchTogetherInviteCard(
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
            modifier = modifier,
        )
    } else if (!state.inSession && state.notice != null) {
        WatchTogetherNoteCard(state.notice.orEmpty(), onClose = room::clearNotice, modifier = modifier)
    }
}

private suspend fun joinAndPlay(room: WatchTogetherRoom, client: TuvimaClient, invite: WatchTogetherInvite, play: (PlayRequest) -> Unit) {
    val call = room.join(invite)
    if (call !is WatchTogetherCall.Ok) return
    val joined = call.value
    val workId = joined.workId ?: invite.workId
    val line = togetherTitle(client, workId)
    // Join opens the title and the player drops the person in step with the others; a show's episodes get the show's own next-episode features.
    play(
        PlayRequest(
            assetId = joined.assetId,
            entityType = if (line?.showId != null) "episode" else "movie",
            title = line?.title,
            subtitle = line?.subtitle,
            showId = line?.showId,
            workId = workId,
            togetherSessionId = joined.sessionId,
        ),
    )
}

/** "Maya invited you to watch together", the title, and Join / Not now. A refusal on Join ("ask a parent") is said here in place. */
@Composable
internal fun WatchTogetherInviteCard(
    invite: WatchTogetherInvite,
    title: String?,
    problem: String?,
    joining: Boolean,
    onJoin: () -> Unit,
    onNotNow: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Surface(
        modifier = modifier
            .statusBarsPadding()
            .padding(top = 60.dp, start = 12.dp, end = 12.dp)
            .fillMaxWidth()
            .semantics { liveRegion = LiveRegionMode.Polite },
        shape = RoundedCornerShape(TuvimaTokens.radiusXl),
        color = TuvimaTokens.bgSurfaceElevated,
        tonalElevation = 6.dp,
        shadowElevation = 8.dp,
    ) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(
                WatchTogetherWording.inviteLine(invite.hostDisplayName),
                color = TuvimaTokens.textPrimary,
                style = MaterialTheme.typography.titleMedium,
            )
            Text(
                title?.takeIf { it.isNotBlank() } ?: WatchTogetherWording.FALLBACK_TITLE,
                color = TuvimaTokens.textSecondaryColor,
                style = MaterialTheme.typography.bodyMedium,
            )
            problem?.let { Text(it, color = TuvimaTokens.textPrimary, style = MaterialTheme.typography.bodySmall) }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = onJoin,
                    enabled = !joining,
                    modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight),
                ) { Text(WatchTogetherWording.JOIN) }
                OutlinedButton(
                    onClick = onNotNow,
                    enabled = !joining,
                    modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight),
                ) { Text(WatchTogetherWording.NOT_NOW) }
            }
        }
    }
}

/** One plain sentence about a room that is over or a join that did not work, with Close (the Dashboard's ended banner). */
@Composable
internal fun WatchTogetherNoteCard(text: String, onClose: () -> Unit, modifier: Modifier = Modifier) {
    Surface(
        modifier = modifier
            .statusBarsPadding()
            .padding(top = 60.dp, start = 12.dp, end = 12.dp)
            .fillMaxWidth()
            .semantics { liveRegion = LiveRegionMode.Polite },
        shape = RoundedCornerShape(TuvimaTokens.radiusXl),
        color = TuvimaTokens.bgSurfaceElevated,
        tonalElevation = 6.dp,
        shadowElevation = 8.dp,
    ) {
        Row(Modifier.padding(start = 16.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(text, color = TuvimaTokens.textPrimary, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
            TextButton(
                onClick = onClose,
                modifier = Modifier.defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget),
            ) { Text(WatchTogetherWording.CLOSE) }
        }
    }
}

/**
 * The small "who is here" strip over the video: a "Together" badge, everyone in the room as a round letter, Leave, and under it who just
 * paused or jumped (for three seconds), a quiet "Catching up", the plain note for a connection that cannot keep up, and any one-line note.
 * Nothing shows once the person has left and read the note. The normal controls stay as they are: anyone may pause or skip.
 */
@Composable
internal fun WatchTogetherStrip(
    state: WatchTogetherRoomState,
    onLeave: () -> Unit,
    onCloseNotice: () -> Unit,
    modifier: Modifier = Modifier,
    /** Chat for this room (spec watch-together-v5 WP8); null or hidden draws nothing about chat. */
    chat: WatchTogetherChatUiState? = null,
    onChat: () -> Unit = {},
) {
    val session = state.session
    val notice = state.notice
    if (session == null && notice == null) return
    val chips = listOfNotNull(
        state.actionLabel,
        WatchTogetherWording.CATCHING_UP.takeIf { state.catchingUp },
        WatchTogetherWording.SLOW_CONNECTION.takeIf { state.suggestLowerQuality },
        chat?.let(::chatStripLine),
    )
    Column(
        modifier.widthIn(max = 320.dp).semantics { liveRegion = LiveRegionMode.Polite },
        horizontalAlignment = Alignment.End,
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        if (session != null) {
            Row(
                Modifier.clip(RoundedCornerShape(TuvimaTokens.radiusRound)).background(STRIP_SCRIM).padding(start = 12.dp, end = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    WatchTogetherWording.TOGETHER,
                    color = TuvimaTokens.accentPrimaryHover,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 13.sp,
                )
                session.members.take(MAX_SHOWN_MEMBERS).forEach { MemberDot(it) }
                if (chat != null) WatchTogetherChatButton(chat, onChat)
                TextButton(
                    onClick = onLeave,
                    modifier = Modifier.defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget),
                ) { Text(WatchTogetherWording.LEAVE, color = Color.White) }
            }
        }
        chips.forEach { chip -> StripNote(chip) }
        if (notice != null) {
            Row(
                Modifier.clip(RoundedCornerShape(TuvimaTokens.radiusXl)).background(STRIP_SCRIM).padding(start = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(notice, color = Color.White, fontSize = 13.sp, modifier = Modifier.weight(1f, fill = false))
                TextButton(
                    onClick = onCloseNotice,
                    modifier = Modifier.defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget),
                ) { Text(WatchTogetherWording.CLOSE, color = Color.White) }
            }
        }
    }
}

private val STRIP_SCRIM = Color(0xCC000000)
private const val MAX_SHOWN_MEMBERS = 6

@Composable
private fun StripNote(text: String) {
    Text(
        text,
        color = Color.White,
        fontSize = 13.sp,
        modifier = Modifier.clip(RoundedCornerShape(TuvimaTokens.radiusXl)).background(STRIP_SCRIM).padding(horizontal = 12.dp, vertical = 6.dp),
    )
}

/** One person in the room as a round letter in their colour; dimmed while the room has stopped waiting for them. */
@Composable
private fun MemberDot(member: WatchTogetherMember) {
    val color = remember(member.avatarColor) {
        try {
            member.avatarColor?.let { Color(android.graphics.Color.parseColor(it)) } ?: TuvimaTokens.accentPrimary
        } catch (notAColour: IllegalArgumentException) {
            // A colour this phone cannot read falls back to the app's own purple.
            TuvimaTokens.accentPrimary
        }
    }
    Box(
        Modifier
            .size(28.dp)
            .alpha(if (member.isBehind) 0.5f else 1f)
            .clip(CircleShape)
            .background(color)
            .semantics { contentDescription = if (member.isHost) "${member.displayName}, host" else member.displayName },
        contentAlignment = Alignment.Center,
    ) {
        Text(PhoneShellLogic.avatarInitial(member.displayName), color = Color.White, fontWeight = FontWeight.Bold, fontSize = 13.sp)
    }
}

/**
 * The video screen's link to a room it joined: it runs the core driver while the screen is showing, and leaves the room when the screen
 * closes (the phone has no other place a room shows). [forJoinedRoom] returns null for a screen that was not opened by joining.
 */
internal class VideoTogether private constructor(
    private val room: WatchTogetherRoom,
    player: WatchTogetherPlayerPort,
    private val screenScope: CoroutineScope,
    private val appScope: CoroutineScope,
    /** Chat for the room (spec watch-together-v5 WP8). It follows this room and is closed with the screen. */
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

    /** Stops looking (the screen went away, or the person left); nothing is reported while stopped. */
    fun stop() {
        job?.cancel()
        job = null
        chatJobs.forEach { it.cancel() }
        chatJobs = emptyList()
        driver.settle()
    }

    /** The Leave button: out of the room, and the person carries on watching on their own. */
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
        private const val TAG = "VideoTogether"
        private const val CHAT_TICK_MS = 1_000L

        fun forJoinedRoom(
            application: TuvimaMobileApplication,
            sessionId: String?,
            player: WatchTogetherPlayerPort,
            screenScope: CoroutineScope,
        ): VideoTogether? {
            val id = sessionId?.takeIf { it.isNotBlank() } ?: return null
            val client = application.client ?: return null
            val room = application.together(client)
            // Only a screen opened by joining the room this app is in follows a room; a stale extra after a restart finds no room.
            if (!WatchTogetherIds.same(room.state.value.session?.sessionId, id)) return null
            return VideoTogether(room, player, screenScope, application.togetherScope, application.chat(client))
        }
    }
}
