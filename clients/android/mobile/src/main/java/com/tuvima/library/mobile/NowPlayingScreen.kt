package com.tuvima.library.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import com.tuvima.library.core.SleepTimerLogic
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tuvima.library.core.AudioNow
import com.tuvima.library.core.NowPlayingLogic
import com.tuvima.library.core.PhoneBookmarks
import com.tuvima.library.core.PhonePlayerLogic
import com.tuvima.library.core.PhoneTool
import com.tuvima.library.core.ReactionLogic
import com.tuvima.library.core.RepeatCycle
import com.tuvima.library.core.SavedKey
import com.tuvima.library.core.SavedKind
import com.tuvima.library.core.SongReaction
import com.tuvima.library.core.TuvimaClient
import com.tuvima.library.core.TvChapters
import com.tuvima.library.core.TvControl
import com.tuvima.library.core.TvMediaKind
import com.tuvima.library.core.TvPanels
import com.tuvima.library.core.TvPlayerLogic
import com.tuvima.library.core.TvPlayerWords
import com.tuvima.library.core.TvRepeatMode
import com.tuvima.library.core.TvRow
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

// The phone's music and audiobook players (spec native-apps WP10c, the contract's Phone section): the collapsed 56 dp bar above the dock, and the
// full-screen Now playing view with a top line (collapse, "Playing from ...", the "..." menu), the cover, the title line (with the Favorite heart for a
// song), the timeline, the transport with a large Play, and one row of at most four tools. There is no volume control: the phone's own buttons set the
// volume. All rules come from `core` (`PhonePlayerLogic`, `NowPlayingLogic`); these composables draw them. Dark only, controls at least 44 dp,
// icon-only buttons are bare, no toasts.

private val MutedText = TuvimaTokens.textMuted
private val Accent = TuvimaTokens.accentPrimaryHover

internal val LocalInlinePlayer = compositionLocalOf { false }
internal val LocalChapterReveal = compositionLocalOf { 0 }

private enum class AudioSheet { None, Details, Queue, History, Lyrics, Chapters, Speed, SleepTimer, Bookmarks, Settings, SkipBack, SkipForward }

// ---- the collapsed bar ----

/**
 * The 56 dp bar: the cover, the title and the second line, then the contract's buttons (Play and Next track for music, Play and Skip forward for an
 * audiobook). A press on the bar opens Now playing. It also carries the words of a song or book that could not be played, as a line, never a toast.
 */
@Composable
internal fun MiniPlayer(host: AudioPlayerHost, client: TuvimaClient, onOpen: () -> Unit) {
    val now by AudioBridge.now.collectAsState()
    val problem by AudioBridge.problem.collectAsState()
    val skip by AudioBridge.skip.collectAsState()
    LaunchedEffect(now.assetId) {
        if (now.isNone) return@LaunchedEffect
        while (true) {
            host.tick()
            delay(MINI_TICK_MS)
        }
    }
    LaunchedEffect(problem) {
        if (problem != null) {
            delay(PROBLEM_SHOWN_MS)
            AudioBridge.problem.value = null
        }
    }
    Column(Modifier.fillMaxWidth()) {
        problem?.let { words ->
            Text(
                words,
                color = TuvimaTokens.textPrimary,
                style = MaterialTheme.typography.bodySmall,
                modifier = Modifier.fillMaxWidth().background(TuvimaTokens.bgSurfaceElevated).padding(horizontal = 16.dp, vertical = 8.dp),
            )
        }
        if (NowPlayingLogic.showsMiniPlayer(now)) {
            val canNext = NowPlayingLogic.hasNextSong(host.currentIndex, host.queue.size, host.repeat)
            val buttons = PhonePlayerLogic.bar(now.kind, host.isPlaying, skip, canNext)
            val fraction = if (host.durationMs > 0) (host.positionMs.toFloat() / host.durationMs).coerceIn(0f, 1f) else 0f
            Column(Modifier.fillMaxWidth().background(TuvimaTokens.bgSurfaceElevated)) {
                Row(
                    Modifier
                        .fillMaxWidth()
                        .height(PhonePlayerLogic.BAR_HEIGHT_DP.dp)
                        .clickable(onClickLabel = NowPlayingLogic.OPEN_NOW_PLAYING, onClick = onOpen),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    RemoteImage(client, now.artworkUrl, Modifier.size(PhonePlayerLogic.BAR_HEIGHT_DP.dp))
                    Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                        Text(now.title, color = TuvimaTokens.textPrimary, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        NowPlayingLogic.barLine(now, host.positionSeconds())?.let {
                            Text(it, color = MutedText, style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                    }
                    buttons.forEach { control ->
                        TransportGlyphButton(control, skip.back, skip.forward, size = 48) {
                            when (control.key) {
                                "play-pause" -> host.togglePlay()
                                "next" -> host.next(now)
                                "skip-forward" -> host.skipBy(skip.forward)
                            }
                        }
                    }
                }
                Box(Modifier.fillMaxWidth(fraction).height(2.dp).background(Accent))
            }
        }
    }
}

/** One transport button drawn as a glyph in a bare 44 dp target (more for Play). A dimmed button stays in place and does nothing. */
@Composable
private fun TransportGlyphButton(control: TvControl, skipBack: Int, skipForward: Int, size: Int, onClick: () -> Unit) {
    val isPlay = control.key == "play-pause"
    val tint = if (control.dimmed) MutedText.copy(alpha = 0.5f) else TuvimaTokens.textPrimary
    val glyph = when (control.key) {
        "play-pause" -> if (control.label == TvPlayerWords.PAUSE) "❚❚" else "▶"
        "previous" -> "⏮"
        "next" -> "⏭"
        "skip-back" -> "-${control.seconds ?: skipBack}"
        "skip-forward" -> "+${control.seconds ?: skipForward}"
        else -> control.label
    }
    Box(
        Modifier
            .size(size.dp)
            .clip(CircleShape)
            .then(if (isPlay && size > 48) Modifier.background(TuvimaTokens.accentPrimary, CircleShape) else Modifier)
            .clickable(enabled = !control.dimmed, onClickLabel = control.label, onClick = onClick)
            .semantics {
                contentDescription = control.label
                if (control.dimmed) disabled()
            },
        contentAlignment = Alignment.Center,
    ) {
        Text(glyph, color = if (isPlay && size > 48) TuvimaTokens.textOnAccent else tint, fontSize = if (isPlay) 24.sp else 17.sp)
    }
}

// ---- the full-screen Now playing ----

/**
 * Now playing for a song or an audiobook, over the whole app. Collapse (or Back) returns to the page underneath and playback carries on; nothing
 * here stops the player.
 */
@Composable
internal fun NowPlayingScreen(host: AudioPlayerHost, client: TuvimaClient, onCollapse: () -> Unit) {

    val now by AudioBridge.now.collectAsState()
    val timer by AudioBridge.sleepTimer.collectAsState()
    val shuffle by AudioBridge.shuffle.collectAsState()
    val skip by AudioBridge.skip.collectAsState()
    var sheet by remember { mutableStateOf(AudioSheet.None) }
    var menuOpen by remember { mutableStateOf(false) }
    var dragging by remember { mutableStateOf<Float?>(null) }

    if (now.isNone) {
        // Whatever was playing is gone (the media service stopped): there is nothing to show.
        LaunchedEffect(Unit) { onCollapse() }
        return
    }

    LaunchedEffect(now.assetId) {
        while (true) {
            host.tick()
            delay(NOW_TICK_MS)
        }
    }
    LaunchedEffect(now.assetId, now.workId) { host.bookmarks.load(now) }

    // Like and Dislike on a song use the profile's reactions the Engine already keeps; a press shows at once and goes back if the Engine said no.
    val scope = rememberCoroutineScope()
    var reaction by remember(now.workId) { mutableStateOf<SongReaction?>(null) }
    LaunchedEffect(now.workId) {
        val songId = now.workId?.takeIf { it.isNotBlank() && now.kind == TvMediaKind.Music } ?: return@LaunchedEffect
        reaction = try {
            client.songReaction(songId)
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            // The state could not be read now: both buttons show as not chosen, and a press still works.
            null
        }
    }
    fun pressReaction(pressed: SongReaction) {
        val songId = now.workId?.takeIf { it.isNotBlank() } ?: return
        val before = reaction
        val after = ReactionLogic.after(before, pressed)
        reaction = after
        scope.launch {
            val saved = try {
                client.setSongReaction(songId, after)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                false
            }
            if (!saved) reaction = before
        }
    }

    val positionSeconds = host.positionSeconds()
    val durationSeconds = host.durationSeconds()
    val device = host.device
    val canBookmark = host.bookmarks.workOf(now) != null
    val canPrevious = NowPlayingLogic.canPrevious(
        now.kind,
        positionSeconds,
        NowPlayingLogic.hasPreviousSong(host.currentIndex, host.queue.size, host.repeat),
        now.chapters,
    )
    val canNext = NowPlayingLogic.canNext(
        now.kind,
        positionSeconds,
        NowPlayingLogic.hasNextSong(host.currentIndex, host.queue.size, host.repeat),
        now.chapters,
    )
    val transport = PhonePlayerLogic.transport(now.kind, skip, host.isPlaying, canPrevious, canNext, shuffle, host.repeat)
    val tools = PhonePlayerLogic.tools(
        kind = now.kind,
        hasChapters = now.chapters.isNotEmpty(),
        canBookmark = canBookmark,
        speed = host.speed.toDouble(),
    )
    val menu = PhonePlayerLogic.menu(now.kind)
    val timeline = NowPlayingLogic.timeline(now, positionSeconds, durationSeconds, device.timelineWholeBook)
    val wholeTimeline = !now.isAudiobook || now.chapters.isEmpty() || device.timelineWholeBook
    val ticks = if (wholeTimeline) PhonePlayerLogic.timelineTicks(host.bookmarks.items, durationSeconds, device.showBookmarksOnTimeline) else emptyList()
    val saved = LocalSavedItems.current

    var inlinePanel by remember(now.kind) { mutableStateOf(AudioSheet.None) }
    var returnToLyrics by remember { mutableStateOf(false) }
    var reveal by remember { mutableStateOf(0) }
    var hidden by remember { mutableStateOf(false) }
    var touched by remember { mutableStateOf(false) }
    val context = LocalContext.current
    val accessibility = context.getSystemService(android.view.accessibility.AccessibilityManager::class.java)
    fun closeInline() {
        inlinePanel = if ((inlinePanel == AudioSheet.Queue || inlinePanel == AudioSheet.History) && returnToLyrics) AudioSheet.Lyrics else AudioSheet.None
        hidden = false
    }
    BackHandler {
        if (inlinePanel != AudioSheet.None) closeInline() else onCollapse()
    }
    LaunchedEffect(touched, host.isPlaying, sheet, inlinePanel, menuOpen, dragging) {
        hidden = false
        if (!touched && host.isPlaying && sheet == AudioSheet.None && !menuOpen && dragging == null) {
            delay(5000)
            if (accessibility?.isEnabled != true) hidden = true
        }
    }
    val inter = remember { FontFamily(Font(R.font.inter_player)) }
    val type = MaterialTheme.typography
    MaterialTheme(typography = type.copy(
        titleLarge = type.titleLarge.copy(fontFamily = inter),
        titleMedium = type.titleMedium.copy(fontFamily = inter),
        bodyLarge = type.bodyLarge.copy(fontFamily = inter),
        bodyMedium = type.bodyMedium.copy(fontFamily = inter),
        bodySmall = type.bodySmall.copy(fontFamily = inter),
        labelLarge = type.labelLarge.copy(fontFamily = inter),
        labelMedium = type.labelMedium.copy(fontFamily = inter),
    )) {
        Column(
            Modifier
                .fillMaxSize()
                .background(TuvimaTokens.bgRoot)
                .statusBarsPadding()
                .navigationBarsPadding()
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        while (true) {
                            val event = awaitPointerEvent(androidx.compose.ui.input.pointer.PointerEventPass.Initial)
                            touched = event.changes.any { it.pressed }
                            if (touched) hidden = false
                        }
                    }
                },
        ) {
            // The top line: collapse, "Playing from ...", and the "..." menu (only where it has a row: Playback settings for an audiobook).
            Row(Modifier.fillMaxWidth().height(56.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                BareIconButton("Collapse", onCollapse) { Text("⌄", color = TuvimaTokens.textPrimary, fontSize = 26.sp) }
                Text(
                    NowPlayingLogic.playingFrom(now.sourceName) ?: "Now playing",
                    color = MutedText,
                    style = MaterialTheme.typography.labelLarge,
                    textAlign = TextAlign.Center,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (menu.isNotEmpty()) {
                    Box {
                        BareIconButton("More actions", { menuOpen = true }) { Text("⋯", color = TuvimaTokens.textPrimary, style = MaterialTheme.typography.titleLarge) }
                        DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
                            menu.forEach { row ->
                                DropdownMenuItem(
                                    text = { Text(row.label) },
                                    onClick = {
                                        menuOpen = false
                                        if (row.key == "playback-settings") sheet = AudioSheet.Settings
                                    },
                                )
                            }
                        }
                    }
                } else {
                    Spacer(Modifier.width(TuvimaTokens.tapTarget))
                }
            }

            if (inlinePanel != AudioSheet.None) {
                Column(Modifier.weight(1f).fillMaxWidth()) {
                    CompositionLocalProvider(LocalInlinePlayer provides true, LocalChapterReveal provides reveal) {
                        AudioSheets(host, client, now, inlinePanel, timer, skip.back, skip.forward) { target ->
                            if (target == AudioSheet.None) closeInline() else inlinePanel = target
                        }
                    }
                }
            } else {
                BoxWithConstraints(Modifier.weight(1f).fillMaxWidth().padding(horizontal = 24.dp, vertical = 8.dp), contentAlignment = Alignment.Center) {
                    val side = minOf(maxWidth, maxHeight)
                    RemoteImage(client, now.artworkUrl, Modifier.size(side).clip(RoundedCornerShape(12.dp)))
                }
            }

            // The title line: the song or book and its second line, with the Favorite heart for a song.
            Row(Modifier.fillMaxWidth().padding(start = 24.dp, end = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(now.title, color = TuvimaTokens.textPrimary, style = MaterialTheme.typography.titleLarge, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    NowPlayingLogic.secondLine(now, positionSeconds)?.let {
                        Text(it, color = MutedText, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
                if (now.isAudiobook) {
                    IconButton(onClick = { sheet = AudioSheet.Details }) {
                        Icon(painterResource(R.drawable.player_details), "Book details", tint = TuvimaTokens.textPrimary)
                    }
                }
                if (now.kind == TvMediaKind.Music && !now.workId.isNullOrBlank()) {
                    for (choice in SongReaction.entries) {
                        val on = reaction == choice
                        val glyph = if (choice == SongReaction.Like) (if (on) "▲" else "△") else (if (on) "▼" else "▽")
                        BareIconButton(if (on) "${choice.label}d" else choice.label, { pressReaction(choice) }) {
                            Text(glyph, color = if (on) Accent else TuvimaTokens.textPrimary, fontSize = 20.sp)
                        }
                    }
                }
                val heartKey = if (now.kind == TvMediaKind.Music) now.workId?.takeIf(String::isNotBlank)?.let { SavedKey.of(SavedKind.Song, it) } else null
                val titles = saved?.titles
                if (heartKey != null && saved != null && titles != null) {
                    val hearted = heartKey in titles
                    BareIconButton(if (hearted) "Remove from Favorites" else "Add to Favorites", { saved.toggle(heartKey) }) {
                        Text("♥".takeIf { hearted } ?: "♡", color = if (hearted) Accent else TuvimaTokens.textPrimary, fontSize = 24.sp)
                    }
                }
            }

            if (!hidden) {
                // The timeline, with a tick for each bookmark when the person wants them shown, then the time played and the time left.
                Column(Modifier.fillMaxWidth().padding(horizontal = 12.dp)) {
                    val shown = dragging ?: timeline.fraction.toFloat()
                    Slider(
                        value = shown.coerceIn(0f, 1f),
                        onValueChange = { dragging = it },
                        onValueChangeFinished = {
                            dragging?.let { value ->
                                host.seekToSeconds(NowPlayingLogic.seekFromTimeline(now, value.toDouble(), positionSeconds, durationSeconds, device.timelineWholeBook))
                            }
                            dragging = null
                        },
                        enabled = durationSeconds != null,
                        colors = SliderDefaults.colors(thumbColor = TuvimaTokens.textPrimary, activeTrackColor = TuvimaTokens.textPrimary),
                        modifier = Modifier.fillMaxWidth().semantics {
                            contentDescription = "Seek bar"
                            stateDescription = "${timeline.elapsed} played"
                        },
                    )
                    TickRow(ticks)
                    Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text(timeline.elapsed, color = MutedText, style = MaterialTheme.typography.bodySmall)
                        if (now.isAudiobook && durationSeconds != null && host.speed > 0) {
                            val end = NowPlayingLogic.seekFromTimeline(now, 1.0, positionSeconds, durationSeconds, device.timelineWholeBook)
                            val minutes = kotlin.math.ceil((end - positionSeconds).coerceAtLeast(0.0) / host.speed / 60).toInt()
                            val left = "${minutes / 60}h ${minutes % 60}m left"
                            val scopeName = if (wholeTimeline) "Book" else "Chapter"
                            Text(
                                if (now.chapters.isEmpty()) left else "$scopeName · $left",
                                color = MutedText, style = MaterialTheme.typography.bodySmall,
                                modifier = if (now.chapters.isEmpty()) Modifier else Modifier
                                    .clickable(onClickLabel = "Switch timeline scope") {
                                        host.updateDevice { it.copy(timelineWholeBook = !it.timelineWholeBook) }
                                    }.padding(vertical = 16.dp),
                            )
                        }
                        Text(timeline.left, color = MutedText, style = MaterialTheme.typography.bodySmall)
                    }
                }

                // The transport with a large Play: five buttons for music and audiobooks.
                Row(
                    Modifier.fillMaxWidth().padding(vertical = 8.dp),
                    horizontalArrangement = Arrangement.SpaceEvenly,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    transport.forEach { control ->
                        if (control.key == "shuffle" || control.key == "repeat") {
                            ToolButton(PhoneTool(control.key, control.label, selected = control.selected), host.repeat, Modifier.size(48.dp)) {
                                if (control.key == "repeat") host.cycleRepeat() else host.setShuffle(!shuffle)
                            }
                        } else TransportGlyphButton(control, skip.back, skip.forward, size = if (control.key == "play-pause") 64 else 48) {
                            when (control.key) {
                                "play-pause" -> host.togglePlay()
                                "previous" -> host.previous(now)
                                "next" -> host.next(now)
                                "skip-back" -> host.skipBy(-skip.back)
                                "skip-forward" -> host.skipBy(skip.forward)
                            }
                        }
                    }
                }

                // One row of at most four tools. Playback speed shows the speed ("1.25×").
                Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 4.dp), horizontalArrangement = Arrangement.SpaceEvenly) {
                    tools.forEach { definition ->
                        val tool = when (definition.key) {
                            "lyrics" -> definition.copy(selected = inlinePanel == AudioSheet.Lyrics)
                            "queue" -> definition.copy(selected = inlinePanel == AudioSheet.Queue)
                            "history" -> definition.copy(selected = inlinePanel == AudioSheet.History)
                            "chapters" -> definition.copy(
                                selected = inlinePanel == AudioSheet.Chapters,
                                badge = "${TvChapters.indexAt(now.chapters, positionSeconds) + 1}/${now.chapters.size}",
                            )
                            "sleep-timer" -> definition.copy(badge = SleepTimerLogic.chipLabel(timer, System.currentTimeMillis()))
                            else -> definition
                        }
                        ToolButton(tool, host.repeat, Modifier.weight(1f)) {
                            when (tool.key) {
                                "lyrics" -> inlinePanel = if (inlinePanel == AudioSheet.Lyrics) AudioSheet.None else AudioSheet.Lyrics
                                "queue", "history" -> {
                                    val target = if (tool.key == "history") AudioSheet.History else AudioSheet.Queue
                                    if (inlinePanel == target) closeInline() else {
                                        if (inlinePanel != AudioSheet.Queue && inlinePanel != AudioSheet.History) {
                                            returnToLyrics = inlinePanel == AudioSheet.Lyrics
                                        }
                                        inlinePanel = target
                                    }
                                }
                                "chapters" -> {
                                    inlinePanel = AudioSheet.Chapters
                                    reveal++
                                }
                                "speed" -> sheet = AudioSheet.Speed
                                "sleep-timer" -> sheet = AudioSheet.SleepTimer
                                "bookmarks" -> sheet = AudioSheet.Bookmarks
                            }
                        }
                    }
                    if (!now.isAudiobook) MusicEqualizerButton()
                    if (android.os.Build.VERSION.SDK_INT >= 34) {
                        IconButton(onClick = {
                            if (!android.media.MediaRouter2.getInstance(context).showSystemOutputSwitcher()) {
                                context.startActivity(android.content.Intent(android.provider.Settings.Panel.ACTION_VOLUME))
                            }
                        }) {
                            Icon(painterResource(R.drawable.player_output), "Media output", tint = TuvimaTokens.textPrimary)
                        }
                    }
                }
                Spacer(Modifier.height(8.dp))
            }
        }
    }

    AudioSheets(host, client, now, sheet, timer, skip.back, skip.forward) { sheet = it }
}

@Composable
private fun ToolButton(tool: PhoneTool, repeat: TvRepeatMode, modifier: Modifier, onClick: () -> Unit) {
    val label = when {
        tool.key == "repeat" && repeat == TvRepeatMode.One -> "Repeat 1"
        tool.badge != null -> "${tool.label} ${tool.badge}"
        else -> tool.label
    }
    val description = if (tool.key == "repeat") RepeatCycle.label(repeat) else label
    val icon = when (tool.key) {
        "lyrics" -> R.drawable.player_lyrics
        "queue" -> R.drawable.player_queue
        "history" -> R.drawable.player_history
        "shuffle" -> R.drawable.player_shuffle
        "repeat" -> if (repeat == TvRepeatMode.One) R.drawable.player_repeat_one else R.drawable.player_repeat
        "sleep-timer" -> R.drawable.player_sleep_timer
        "bookmarks" -> R.drawable.player_bookmarks
        "chapters" -> R.drawable.player_chapters
        else -> null
    }
    val tint = if (tool.selected) Accent else TuvimaTokens.textPrimary
    IconButton(
        onClick = onClick,
        modifier = modifier.defaultMinSize(minHeight = 48.dp).semantics {
            contentDescription = description
            if (tool.key in listOf("shuffle", "repeat", "lyrics", "queue", "history", "chapters")) {
                stateDescription = if (tool.selected) "On" else "Off"
            }
        },
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            if (icon != null) Icon(painterResource(icon), null, tint = tint)
            if (icon == null || tool.badge != null) {
                Text(tool.badge ?: label, color = tint, fontSize = 12.sp, maxLines = 1)
            }
        }
    }
}

/** A small tick under the timeline for each bookmark, where [ticks] are percentages of the length. */
@Composable
private fun TickRow(ticks: List<Double>) {
    if (ticks.isEmpty()) return
    BoxWithConstraints(Modifier.fillMaxWidth().padding(horizontal = 16.dp).height(6.dp)) {
        val total = maxWidth
        ticks.forEach { percent ->
            Box(Modifier.offset(x = total * (percent / 100.0).toFloat()).width(3.dp).height(6.dp).background(Accent))
        }
    }
}

// ---- the sheets one tool opens ----

/** The one sheet that is open (only one at a time; closing one never changes playback). */
@Composable
private fun AudioSheets(
    host: AudioPlayerHost,
    client: TuvimaClient,
    now: AudioNow,
    sheet: AudioSheet,
    timer: com.tuvima.library.core.SleepTimer,
    skipBack: Int,
    skipForward: Int,
    setSheet: (AudioSheet) -> Unit,
) {
    val close = { setSheet(AudioSheet.None) }
    val device = host.device
    val skip = com.tuvima.library.core.TvSkip(skipBack, skipForward)
    when (sheet) {
        AudioSheet.None -> Unit
        AudioSheet.Details -> PlayerSheet(title = "Book details", onClose = { setSheet(AudioSheet.None) }) {
            Column(Modifier.padding(16.dp)) {
                Text(now.title, style = MaterialTheme.typography.titleLarge)
                now.author?.let { Text(it) }
                NowPlayingLogic.chapterName(now.chapters, host.positionSeconds())?.let { Text(it) }
            }
        }
        AudioSheet.Queue, AudioSheet.History -> QueueSheet(
            history = sheet == AudioSheet.History,
            selectHistory = { setSheet(if (it) AudioSheet.History else AudioSheet.Queue) },
            client = client,
            tracks = host.queue,
            currentIndex = host.currentIndex,
            sourceName = now.sourceName,
            onPlay = { host.playIndex(it) },
            onAction = { action, index -> host.queueAction(action, index) },
            onClear = { host.clearUpcoming() },
            onClose = close,
        )
        AudioSheet.Lyrics -> LyricsSheet(
            client = client,
            assetId = now.assetId,
            isDownload = now.isDownload,
            positionMs = host.positionMs,
            onSeek = { host.seekToSeconds(it) },
            onClose = close,
        )
        AudioSheet.Chapters -> PanelSheet(
            client = client,
            panel = TvPanels.chapters(now.chapters, host.positionSeconds(), host.durationSeconds(), device.timelineWholeBook),
            onClose = close,
            onBack = close,
            onRow = { key, _ ->
                // A press on a chapter starts it; the sheet stays open so the person can see where they are.
                now.chapters.getOrNull(key.removePrefix("ch:").toIntOrNull() ?: -1)?.let { host.seekToSeconds(it.startSeconds) }
            },
            onChoose = { segment, option ->
                if (segment == "timeline") host.updateDevice { it.copy(timelineWholeBook = option == "book") }
            },
        )
        AudioSheet.Speed -> SpeedSheet(
            speed = host.speed.toDouble(),
            onSet = { host.setSpeed(it) },
            onClose = close,
            onBack = null,
        )
        AudioSheet.SleepTimer -> SleepTimerSheet(
            timer = timer,
            chapters = now.chapters,
            positionSeconds = { host.positionSeconds() },
            durationSeconds = { host.durationSeconds() },
            onSet = { AudioBridge.sleepTimer.value = it },
            onClose = close,
        )
        AudioSheet.Bookmarks -> {
            // A read that could not reach the Engine earlier is tried again as the panel opens.
            LaunchedEffect(Unit) { host.bookmarks.load(now) }
            BookmarksSheet(
                client = client,
                items = host.bookmarks.items,
                loaded = host.bookmarks.loaded,
                saveFailed = host.bookmarks.saveFailed,
                positionSeconds = host.positionSeconds(),
                showOnTimeline = device.showBookmarksOnTimeline,
                coverUrl = now.artworkUrl,
                onAdd = { note -> host.bookmarks.add(now, note, host.positionSeconds(), host.durationSeconds()) },
                onSeek = { host.seekToSeconds(it) },
                onEdit = { id, name, note -> host.bookmarks.rename(id, name, note) },
                onDelete = { id -> host.bookmarks.delete(id) },
                onToggleTimeline = { on -> host.updateDevice { it.copy(showBookmarksOnTimeline = on) } },
                onClose = close,
            )
        }
        AudioSheet.Settings -> PanelSheet(
            client = client,
            // Playback information is a video panel; an audiobook's settings are its speed and skips.
            panel = TvPanels.playbackSettings(host.speed.toDouble(), skip).let { panel ->
                panel.copy(body = panel.body.filterNot { (it as? TvRow)?.key == "info" })
            },
            onClose = close,
            onBack = close,
            onRow = { key, _ ->
                when (key) {
                    "speed" -> setSheet(AudioSheet.Speed)
                    "skip-back" -> setSheet(AudioSheet.SkipBack)
                    "skip-forward" -> setSheet(AudioSheet.SkipForward)
                    "reset-preferences" -> {
                        host.setSpeed(1.0)
                        host.updateDevice {
                            it.copy(skipBack = null, skipForward = null, audiobookSpeed = null, timelineWholeBook = false, showBookmarksOnTimeline = true)
                        }
                    }
                }
            },
        )
        AudioSheet.SkipBack, AudioSheet.SkipForward -> {
            val forward = sheet == AudioSheet.SkipForward
            val choices = if (forward) PhonePlayerLogic.AUDIO_SKIP_FORWARD_CHOICES else PhonePlayerLogic.AUDIO_SKIP_BACK_CHOICES
            PanelSheet(
                client = client,
                // Audio offers fewer choices than video (10, 15, 30 back and 15, 30, 60 forward).
                panel = TvPanels.skipChoices(forward, if (forward) skipForward else skipBack).let { panel ->
                    panel.copy(body = panel.body.filter { (it as? TvRow)?.key?.removePrefix("seconds:")?.toIntOrNull() in choices })
                },
                onClose = close,
                onBack = { setSheet(AudioSheet.Settings) },
                onRow = { key, _ ->
                    key.removePrefix("seconds:").toIntOrNull()?.let { seconds ->
                        host.updateDevice { if (forward) it.copy(skipForward = seconds) else it.copy(skipBack = seconds) }
                    }
                },
            )
        }
    }
}

private const val MINI_TICK_MS = 1_000L
private const val NOW_TICK_MS = 500L
private const val PROBLEM_SHOWN_MS = 6_000L
