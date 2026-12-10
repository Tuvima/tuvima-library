package com.tuvima.library.tv

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tuvima.library.core.ChatPanelKind
import com.tuvima.library.core.ChatSignInState
import com.tuvima.library.core.TvChatButton
import com.tuvima.library.core.TvChatRules
import com.tuvima.library.core.WatchTogetherChatPhase
import com.tuvima.library.core.WatchTogetherChatRow
import com.tuvima.library.core.WatchTogetherChatRules
import com.tuvima.library.core.WatchTogetherChatUiState
import com.tuvima.library.core.WatchTogetherChatWording
import com.tuvima.library.core.WatchTogetherWording

// Watch Together chat on Android TV (spec watch-together-v5, WP10): the television reads and reacts, it never writes. A read-only strip of the latest
// lines over the picture, and an overlay (opened by the player's "Chat" tool) with the first-use card, the sign-in code, or the four reactions and
// "Chat on your phone". Everything shown follows the Engine's chat status: a television that was not paired with Tuvima ID is told "hidden", and then
// nothing about chat is drawn at all (TvChatRules). The state, the room connection and the rules are `core`, shared with the phone. The remote is the
// only input and the player's own key handler drives the overlay by index (see PlaybackActivity). Text is large enough for the sofa; the code is
// larger still. No toasts. Written without the Android SDK to hand: uncompiled.

private val Scrim = Color(0xCC000000)
private val PanelColor = Color(0xF21A1B21)
private val Accent = Color(0xFF8852FC)

/** The read-only strip: the latest few lines at the bottom left, or one quiet "Chat is paused" / "Chat is unavailable" line. It takes no focus. */
@Composable
internal fun BoxScope.TvChatStrip(ui: WatchTogetherChatUiState) {
    val rows = TvChatRules.stripRows(ui)
    val line = TvChatRules.statusLine(ui)
    if (rows.isEmpty() && line == null) return
    Column(
        Modifier.align(Alignment.BottomStart).padding(start = 64.dp, bottom = 200.dp).widthIn(max = 720.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        line?.let { StripLine(it) }
        rows.forEach { row ->
            when (row) {
                is WatchTogetherChatRow.Said -> StripLine("${row.name}  ${row.text}")
                is WatchTogetherChatRow.Note -> StripLine(row.text)
            }
        }
    }
}

@Composable
private fun StripLine(text: String) {
    Text(
        text,
        color = Color.White,
        fontSize = 22.sp,
        maxLines = 2,
        modifier = Modifier.clip(RoundedCornerShape(16.dp)).background(Scrim).padding(horizontal = 20.dp, vertical = 8.dp),
    )
}

/** The overlay the Chat tool opens. [focus] is the index of the focused button in [TvChatRules.overlayButtons]. */
@Composable
internal fun BoxScope.TvChatOverlay(ui: WatchTogetherChatUiState, focus: Int) {
    if (ui.hidden) return
    val buttons = TvChatRules.overlayButtons(ui)
    Column(
        Modifier
            .align(Alignment.BottomCenter)
            .padding(bottom = 96.dp)
            .widthIn(max = 1000.dp)
            .clip(RoundedCornerShape(24.dp))
            .background(PanelColor)
            .padding(32.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text(ui.heading, color = Color.White, style = MaterialTheme.typography.headlineMedium)
        when (WatchTogetherChatRules.panelKind(ui)) {
            ChatPanelKind.Nothing -> Unit
            ChatPanelKind.Card -> ui.card?.let { card ->
                Text(card.title, color = Color.White, style = MaterialTheme.typography.titleLarge)
                card.points.forEach { Text("• $it", color = Color(0xFFD5DBE8), fontSize = 24.sp) }
                Text(WatchTogetherChatWording.OFFER_LINE, color = Color(0xFF94A3B8), fontSize = 20.sp)
            }
            ChatPanelKind.Paused -> {
                Text(WatchTogetherChatWording.LAPSE_TITLE, color = Color.White, style = MaterialTheme.typography.titleLarge)
                Text(WatchTogetherChatWording.LAPSE_BODY, color = Color(0xFFD5DBE8), fontSize = 24.sp)
            }
            ChatPanelKind.Unavailable -> Text(WatchTogetherChatWording.UNAVAILABLE, color = Color.White, fontSize = 28.sp)
            ChatPanelKind.Off -> Text(WatchTogetherChatWording.CHAT_OFF_NOTE, color = Color.White, fontSize = 28.sp)
            ChatPanelKind.SignIn -> SignIn(ui)
            ChatPanelKind.Room -> {
                if (WatchTogetherChatRules.showPassEnded(ui)) Text(WatchTogetherChatWording.PASS_ENDED, color = Color(0xFFD5DBE8), fontSize = 24.sp)
                if (ui.room.phase == WatchTogetherChatPhase.Connecting) Text(WatchTogetherChatWording.CONNECTING, color = Color(0xFFD5DBE8), fontSize = 24.sp)
                // A television never writes: the way to write is the phone.
                Text(WatchTogetherChatWording.CHAT_ON_PHONE, color = Color(0xFF94A3B8), fontSize = 24.sp)
            }
        }
        ui.shownNote?.let { Text(it, color = Color(0xFFD5DBE8), fontSize = 22.sp) }
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
            buttons.forEachIndexed { index, button -> OverlayButton(labelOf(ui, button), index == focus) }
        }
    }
}

/** The code, large enough to read from the sofa: approved at Tuvima ID on any phone or computer (spec v5 D38). */
@Composable
private fun SignIn(ui: WatchTogetherChatUiState) {
    if (WatchTogetherChatRules.showPassEnded(ui)) Text(WatchTogetherChatWording.PASS_ENDED, color = Color(0xFFD5DBE8), fontSize = 24.sp)
    when (val signIn = ui.signIn) {
        ChatSignInState.None -> Unit
        ChatSignInState.Starting -> Text(WatchTogetherChatWording.CONNECTING, color = Color(0xFFD5DBE8), fontSize = 24.sp)
        is ChatSignInState.Code -> {
            Text(WatchTogetherChatWording.SIGN_IN_LINE, color = Color(0xFFD5DBE8), fontSize = 26.sp)
            Text(signIn.code.verificationUri, color = Color.White, fontSize = 32.sp, fontWeight = FontWeight.SemiBold)
            Text(signIn.code.userCode, color = Color.White, fontSize = 88.sp, fontWeight = FontWeight.Bold, fontFamily = FontFamily.Monospace)
            Text(WatchTogetherChatWording.SIGN_IN_WAITING, color = Color(0xFF94A3B8), fontSize = 22.sp)
        }
        ChatSignInState.Expired -> Text(WatchTogetherChatWording.SIGN_IN_EXPIRED, color = Color.White, fontSize = 28.sp)
        ChatSignInState.Unavailable -> Text(WatchTogetherChatWording.UNAVAILABLE, color = Color.White, fontSize = 28.sp)
    }
}

private fun labelOf(ui: WatchTogetherChatUiState, button: TvChatButton): String = when (button) {
    TvChatButton.Accept -> ui.card?.accept.orEmpty()
    TvChatButton.Decline -> ui.card?.decline.orEmpty()
    TvChatButton.NewCode -> WatchTogetherChatWording.SIGN_IN_NEW_CODE
    TvChatButton.Close -> WatchTogetherWording.CLOSE
    is TvChatButton.React -> button.label
}

@Composable
private fun OverlayButton(label: String, focused: Boolean) {
    Box(
        Modifier
            .clip(RoundedCornerShape(12.dp))
            .background(if (focused) Accent else Color(0xFF2F3039))
            .border(if (focused) 3.dp else 0.dp, Color.White, RoundedCornerShape(12.dp))
            .padding(horizontal = 28.dp, vertical = 14.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, color = Color.White, fontSize = 26.sp, fontWeight = if (focused) FontWeight.Bold else FontWeight.Normal)
    }
}
