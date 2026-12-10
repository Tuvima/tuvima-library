package com.tuvima.library.mobile

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tuvima.library.core.ChatMenuTarget
import com.tuvima.library.core.ChatPanelKind
import com.tuvima.library.core.ChatSignInState
import com.tuvima.library.core.WatchTogetherChatController
import com.tuvima.library.core.WatchTogetherChatPhase
import com.tuvima.library.core.WatchTogetherChatRow
import com.tuvima.library.core.WatchTogetherChatRules
import com.tuvima.library.core.WatchTogetherChatUiState
import com.tuvima.library.core.WatchTogetherChatWording
import kotlinx.coroutines.launch

// Watch Together chat on the phone and tablet (spec watch-together-v5, WP8). The panel is a sheet over the player on a phone and a panel docked at
// the side on a tablet; the state, the room connection and the rules are `core` (WatchTogetherChatController, WatchTogetherChatRules), the same
// the television uses. Chat text goes from here straight to Tuvima Social (never through the Library's Engine), lives only in the controller's
// memory and is never stored or logged. A person signed in locally gets nothing at all (the Engine's status says "hidden"). Dark only, existing
// tokens, 44 dp controls, no toasts. Written without the Android SDK to hand: uncompiled.

private val SHEET_SCRIM = Color(0x66000000)

/** The Chat button for the Together strip: only when chat is available (spec v5 D36), with a small dot for new messages. */
@Composable
internal fun WatchTogetherChatButton(state: WatchTogetherChatUiState, onClick: () -> Unit) {
    if (!WatchTogetherChatRules.showChatButton(state)) return
    TextButton(
        onClick = onClick,
        modifier = Modifier
            .defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget)
            .semantics { if (state.unread) contentDescription = "${WatchTogetherChatWording.CHAT_LABEL}, ${WatchTogetherChatWording.UNREAD_LABEL}" },
    ) {
        Text(WatchTogetherChatWording.CHAT_LABEL, color = Color.White)
        if (state.unread) {
            Spacer(Modifier.width(6.dp))
            Box(Modifier.size(8.dp).background(TuvimaTokens.accentPrimaryHover, RoundedCornerShape(TuvimaTokens.radiusRound)))
        }
    }
}

/** The quiet "Chat is paused" or "Chat is unavailable" line for the strip (for a person who had agreed), or null. */
internal fun chatStripLine(state: WatchTogetherChatUiState): String? = when {
    state.hidden -> null
    state.showPaused -> WatchTogetherChatWording.LAPSE_TITLE
    state.showUnavailable -> WatchTogetherChatWording.UNAVAILABLE
    else -> null
}

/**
 * The chat panel, drawn inside the player's box: a sheet from the bottom on a phone, docked at the end on a tablet (600 dp wide or more). It draws
 * nothing while closed or for a person chat is hidden from.
 */
@Composable
internal fun BoxScope.WatchTogetherChatPanel(chat: WatchTogetherChatController) {
    val state by chat.state.collectAsState()
    if (!state.panelOpen || state.hidden) return
    val docked = WatchTogetherChatRules.docked(LocalConfiguration.current.screenWidthDp)
    val shape = RoundedCornerShape(TuvimaTokens.radiusXl)
    if (!docked) Box(Modifier.fillMaxSize().background(SHEET_SCRIM))
    Surface(
        modifier = if (docked) {
            Modifier.align(Alignment.CenterEnd).safeDrawingPadding().padding(top = 112.dp, end = 8.dp, bottom = 8.dp).width(360.dp).fillMaxHeight()
        } else {
            Modifier.align(Alignment.BottomCenter).fillMaxWidth().heightIn(max = (LocalConfiguration.current.screenHeightDp * 0.72f).dp).imePadding()
        },
        shape = if (docked) shape else RoundedCornerShape(topStart = TuvimaTokens.radiusXl, topEnd = TuvimaTokens.radiusXl),
        color = TuvimaTokens.bgSurfaceElevated,
        tonalElevation = 6.dp,
        shadowElevation = 8.dp,
    ) {
        ChatPanelContent(chat, state)
    }
}

@Composable
private fun ChatPanelContent(chat: WatchTogetherChatController, state: WatchTogetherChatUiState) {
    val scope = rememberCoroutineScope()
    val kind = WatchTogetherChatRules.panelKind(state)
    Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                state.heading,
                color = TuvimaTokens.textPrimary,
                style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.weight(1f).semantics { liveRegion = LiveRegionMode.Polite },
            )
            if (state.joined && state.room.peopleHere > 0) {
                Text("${state.room.peopleHere}", color = TuvimaTokens.textSecondaryColor, modifier = Modifier.padding(end = 8.dp))
            }
            TextButton(
                onClick = chat::closePanel,
                modifier = Modifier.defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget),
            ) { Text(WatchTogetherChatWording.CLOSE_LABEL) }
        }
        when (kind) {
            ChatPanelKind.Nothing -> Unit
            ChatPanelKind.Card -> FirstUseCard(chat, state)
            ChatPanelKind.Paused -> {
                Text(WatchTogetherChatWording.LAPSE_TITLE, color = TuvimaTokens.textPrimary, style = MaterialTheme.typography.titleSmall)
                Text(WatchTogetherChatWording.LAPSE_BODY, color = TuvimaTokens.textSecondaryColor)
            }
            ChatPanelKind.Unavailable -> Text(WatchTogetherChatWording.UNAVAILABLE, color = TuvimaTokens.textSecondaryColor)
            ChatPanelKind.Off -> {
                ChatSwitch(chat, state, scope)
                Text(WatchTogetherChatWording.CHAT_OFF_NOTE, color = TuvimaTokens.textSecondaryColor, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
            }
            ChatPanelKind.SignIn -> {
                ChatSwitch(chat, state, scope)
                if (WatchTogetherChatRules.showPassEnded(state)) QuietLine(WatchTogetherChatWording.PASS_ENDED)
                SignInCode(chat, state)
            }
            ChatPanelKind.Room -> Room(chat, state, scope)
        }
        state.shownNote?.let { note -> NoteLine(note, canRetry = state.room.canRetry, onRetry = { scope.launch { chat.retry() } }, onClose = chat::clearNote) }
    }
}

@Composable
private fun FirstUseCard(chat: WatchTogetherChatController, state: WatchTogetherChatUiState) {
    val card = state.card ?: return
    val scope = rememberCoroutineScope()
    Text(card.title, color = TuvimaTokens.textPrimary, style = MaterialTheme.typography.titleSmall)
    card.points.forEach { point -> Text("• $point", color = TuvimaTokens.textSecondaryColor, style = MaterialTheme.typography.bodyMedium) }
    Text(WatchTogetherChatWording.OFFER_LINE, color = TuvimaTokens.textMuted, style = MaterialTheme.typography.bodySmall)
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Button(onClick = { scope.launch { chat.acceptCard() } }, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) { Text(card.accept) }
        OutlinedButton(onClick = chat::declineCard, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) { Text(card.decline) }
    }
}

@Composable
private fun ChatSwitch(chat: WatchTogetherChatController, state: WatchTogetherChatUiState, scope: kotlinx.coroutines.CoroutineScope) {
    Row(Modifier.fillMaxWidth().defaultMinSize(minHeight = TuvimaTokens.touchArea), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(WatchTogetherChatWording.CHAT_SWITCH_LABEL, color = TuvimaTokens.textPrimary)
            Text(WatchTogetherChatWording.OFFER_LINE, color = TuvimaTokens.textMuted, style = MaterialTheme.typography.bodySmall)
        }
        Switch(checked = state.isOn, onCheckedChange = { on -> scope.launch { chat.setChat(on) } })
    }
}

/** The device sign-in (spec v5 D38): a large code, approved at Tuvima ID on any phone or computer. Playback is never touched. */
@Composable
private fun SignInCode(chat: WatchTogetherChatController, state: WatchTogetherChatUiState) {
    when (val signIn = state.signIn) {
        ChatSignInState.None -> Unit
        ChatSignInState.Starting -> Text(WatchTogetherChatWording.CONNECTING, color = TuvimaTokens.textSecondaryColor)
        is ChatSignInState.Code -> Column(Modifier.semantics { liveRegion = LiveRegionMode.Polite }, verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text(WatchTogetherChatWording.SIGN_IN_LINE, color = TuvimaTokens.textSecondaryColor)
            Text(signIn.code.verificationUri, color = TuvimaTokens.textPrimary, fontWeight = FontWeight.SemiBold)
            Text(
                signIn.code.userCode,
                color = TuvimaTokens.textPrimary,
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.Bold,
                fontSize = 36.sp,
            )
            Text(WatchTogetherChatWording.SIGN_IN_WAITING, color = TuvimaTokens.textMuted, style = MaterialTheme.typography.bodySmall)
        }
        ChatSignInState.Expired -> {
            Text(WatchTogetherChatWording.SIGN_IN_EXPIRED, color = TuvimaTokens.textSecondaryColor)
            OutlinedButton(onClick = chat::newCode, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) {
                Text(WatchTogetherChatWording.SIGN_IN_NEW_CODE)
            }
        }
        ChatSignInState.Unavailable -> Text(WatchTogetherChatWording.UNAVAILABLE, color = TuvimaTokens.textSecondaryColor)
    }
}

@Composable
private fun Room(chat: WatchTogetherChatController, state: WatchTogetherChatUiState, scope: kotlinx.coroutines.CoroutineScope) {
    ChatSwitch(chat, state, scope)
    if (WatchTogetherChatRules.showPassEnded(state)) QuietLine(WatchTogetherChatWording.PASS_ENDED)
    if (state.room.phase == WatchTogetherChatPhase.Connecting) {
        Text(WatchTogetherChatWording.CONNECTING, color = TuvimaTokens.textSecondaryColor, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
    }
    MessageList(chat, state)
    state.room.typing?.let { Text(it, color = TuvimaTokens.textMuted, style = MaterialTheme.typography.bodySmall, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite }) }
    state.menu?.let { menu -> MessageMenu(chat, state, menu) }
    // The reactions sit in one row just above the text box (and so above the keyboard).
    Row(Modifier.fillMaxWidth().semantics { contentDescription = WatchTogetherChatWording.REACTIONS_LABEL }, horizontalArrangement = Arrangement.SpaceBetween) {
        WatchTogetherChatWording.REACTIONS.forEach { (code, label) ->
            TextButton(
                onClick = { chat.react(code) },
                modifier = Modifier.defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget),
            ) { Text(label) }
        }
    }
    Composer(chat, state)
}

@Composable
private fun MessageList(chat: WatchTogetherChatController, state: WatchTogetherChatUiState) {
    val rows = state.room.rows
    val listState = rememberLazyListState()
    LaunchedEffect(rows.size) {
        if (rows.isNotEmpty()) listState.animateScrollToItem(rows.lastIndex)
    }
    Box(Modifier.fillMaxWidth().heightIn(min = 96.dp, max = 280.dp).semantics { liveRegion = LiveRegionMode.Polite }) {
        if (rows.isEmpty() && state.joined) {
            Text(WatchTogetherChatWording.EMPTY, color = TuvimaTokens.textMuted, style = MaterialTheme.typography.bodySmall)
        }
        LazyColumn(state = listState, verticalArrangement = Arrangement.spacedBy(6.dp)) {
            itemsIndexed(rows) { _, row ->
                when (row) {
                    is WatchTogetherChatRow.Said -> Row(verticalAlignment = Alignment.Top) {
                        Column(Modifier.weight(1f)) {
                            Text(row.name, color = if (row.own) TuvimaTokens.accentPrimaryHover else TuvimaTokens.textSecondaryColor, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                            // Plain text exactly as sent: never HTML, and a link is only text.
                            Text(row.text, color = TuvimaTokens.textPrimary)
                        }
                        if (!row.own) {
                            TextButton(
                                onClick = { chat.openMenu(row.id, row.seat, row.name) },
                                modifier = Modifier
                                    .defaultMinSize(minWidth = TuvimaTokens.tapTarget, minHeight = TuvimaTokens.tapTarget)
                                    .semantics { contentDescription = WatchTogetherChatWording.MESSAGE_OPTIONS },
                            ) { Text("...", color = TuvimaTokens.textSecondaryColor) }
                        }
                    }
                    is WatchTogetherChatRow.Note -> Text(row.text, color = TuvimaTokens.textMuted, style = MaterialTheme.typography.bodySmall)
                }
            }
        }
    }
}

/** Mute, Block and Report for one message (the Dashboard's menu). The report's note goes to the room only, never to the Library. */
@Composable
private fun MessageMenu(chat: WatchTogetherChatController, state: WatchTogetherChatUiState, menu: ChatMenuTarget) {
    var reason by remember(menu.messageId) { mutableStateOf<String?>(null) }
    var note by remember(menu.messageId) { mutableStateOf("") }
    Column(
        Modifier.fillMaxWidth().background(TuvimaTokens.bgSurfaceRaised, RoundedCornerShape(TuvimaTokens.radiusMd)).padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Text(menu.name, color = TuvimaTokens.textPrimary, fontWeight = FontWeight.SemiBold)
        if (!state.reporting) {
            val muted = menu.seat in state.room.mutedSeats
            val blocked = menu.seat in state.room.blockedSeats
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { chat.toggleMute(menu) }, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) {
                    Text(if (muted) WatchTogetherChatWording.UNMUTE_LABEL else WatchTogetherChatWording.MUTE_LABEL)
                }
                OutlinedButton(onClick = { chat.toggleBlock(menu) }, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) {
                    Text(if (blocked) WatchTogetherChatWording.UNBLOCK_LABEL else WatchTogetherChatWording.BLOCK_LABEL)
                }
                OutlinedButton(onClick = chat::beginReport, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) {
                    Text(WatchTogetherChatWording.REPORT_LABEL)
                }
            }
            TextButton(onClick = chat::closeMenu, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.tapTarget)) { Text(WatchTogetherChatWording.CANCEL_LABEL) }
        } else {
            Text(WatchTogetherChatWording.REPORT_TITLE, color = TuvimaTokens.textSecondaryColor)
            WatchTogetherChatWording.REPORT_REASONS.forEach { (code, label) ->
                val chosen = reason == code
                val modifier = Modifier.fillMaxWidth().defaultMinSize(minHeight = TuvimaTokens.controlHeight)
                if (chosen) {
                    Button(onClick = { reason = code }, modifier = modifier) { Text(label) }
                } else {
                    OutlinedButton(onClick = { reason = code }, modifier = modifier) { Text(label) }
                }
            }
            OutlinedTextField(
                value = note,
                onValueChange = { note = it.take(1000) },
                placeholder = { Text(WatchTogetherChatWording.REPORT_NOTE_LABEL) },
                modifier = Modifier.fillMaxWidth(),
                maxLines = 3,
            )
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = { reason?.let { chat.sendReport(it, note) } },
                    enabled = reason != null,
                    modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight),
                ) { Text(WatchTogetherChatWording.REPORT_SEND) }
                TextButton(onClick = chat::closeMenu, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.tapTarget)) { Text(WatchTogetherChatWording.CANCEL_LABEL) }
            }
        }
    }
}

@Composable
private fun Composer(chat: WatchTogetherChatController, state: WatchTogetherChatUiState) {
    // What is typed stays in this box and goes only to the room: it is never kept anywhere else.
    var text by remember { mutableStateOf("") }
    val limit = state.caps.chars
    val submit = {
        if (chat.say(text) == "sent") text = ""
    }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(
            value = text,
            onValueChange = { value ->
                val cut = value.take(limit)
                if (value.length > limit) chat.charsLimitReached()
                text = cut
                if (cut.isNotBlank()) chat.typing()
            },
            placeholder = { Text(WatchTogetherChatWording.COMPOSER_LABEL) },
            singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
            keyboardActions = KeyboardActions(onSend = { submit() }),
            modifier = Modifier.weight(1f).semantics { contentDescription = WatchTogetherChatWording.COMPOSER_LABEL },
        )
        Button(onClick = { submit() }, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.controlHeight)) { Text(WatchTogetherChatWording.SEND_LABEL) }
    }
}

/** One quiet line (the pass ended): no button, no sound, nothing about playback. */
@Composable
private fun QuietLine(text: String) {
    Text(text, color = TuvimaTokens.textSecondaryColor, style = MaterialTheme.typography.bodySmall, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
}

@Composable
private fun NoteLine(text: String, canRetry: Boolean, onRetry: () -> Unit, onClose: () -> Unit) {
    Row(Modifier.fillMaxWidth().semantics { liveRegion = LiveRegionMode.Polite }, verticalAlignment = Alignment.CenterVertically) {
        Text(text, color = TuvimaTokens.textSecondaryColor, style = MaterialTheme.typography.bodySmall, modifier = Modifier.weight(1f))
        if (canRetry) {
            TextButton(onClick = onRetry, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.tapTarget)) { Text(WatchTogetherChatWording.TRY_AGAIN) }
        }
        TextButton(onClick = onClose, modifier = Modifier.defaultMinSize(minHeight = TuvimaTokens.tapTarget)) { Text(WatchTogetherChatWording.DISMISS_NOTE) }
    }
}
