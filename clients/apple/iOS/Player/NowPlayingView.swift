import SwiftUI
import TuvimaCore

/// The panels of the music and audiobook players and of the video player. One is open at a time.
enum PlayerPanel: String, Identifiable {
    case queue, lyrics, chapters, speed, sleepTimer = "sleep-timer", bookmarks
    case settings = "playback-settings", audioSubtitles = "audio-subtitles", episodes

    var id: String { rawValue }
}

/// The full-screen Now playing of a song or an audiobook (mock sheet screen 2 and the contract's phone rows): a close
/// chevron, "Playing from ..." and the "..." menu; the cover; the title line; the timeline; the transport; and a row of
/// bare icons with small labels, ending in AirPlay. Closing it, by the chevron or a swipe down, leaves playback going.
/// There is no volume control: the phone's own buttons set the volume.
struct NowPlayingView: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var panel: PlayerPanel?
    @State private var drag: CGFloat = 0

    var body: some View {
        ZStack {
            TuvimaTokens.bgRoot.ignoresSafeArea()
            if let item = playback.current {
                content(item)
                    .frame(maxWidth: 560)
                    .padding(.horizontal, TuvimaTokens.space5)
            }
        }
        .offset(y: drag)
        .gesture(
            DragGesture(minimumDistance: 24)
                .onChanged { value in
                    if value.translation.height > abs(value.translation.width) { drag = value.translation.height }
                }
                .onEnded { value in
                    if drag > 0 && value.predictedEndTranslation.height > 220 { playback.closeScreen() }
                    withAnimation(.spring(duration: 0.25)) { drag = 0 }
                }
        )
        .accessibilityAction(.escape) { playback.closeScreen() }
        .sheet(item: $panel) { PlayerPanelSheet(panel: $0) }
        // A panel belongs to the item it was opened for.
        .onChange(of: playback.current?.kind) { _, _ in panel = nil }
    }

    private func content(_ item: PlaybackQueueEntry) -> some View {
        VStack(spacing: TuvimaTokens.space3) {
            topLine(item)
            GeometryReader { proxy in
                let side = max(0, min(proxy.size.width, proxy.size.height))
                ArtworkImage(path: item.artworkPath)
                    .frame(width: side, height: side)
                    .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .overlay { loading }
                    .accessibilityHidden(true)
            }
            titleLine(item)
            PlayerTimelineView()
            NowPlayingTransport(kind: item.kind)
            // Each second, so a running Sleep timer counts down on its tool.
            TimelineView(.periodic(from: .now, by: 1)) { _ in tools(item) }
        }
        .padding(.bottom, TuvimaTokens.space2)
    }

    private func topLine(_ item: PlaybackQueueEntry) -> some View {
        HStack(spacing: 0) {
            BareIconButton(label: "Close", systemImage: "chevron.down") { playback.closeScreen() }
            Text(PlayerWords.playingFrom(playback.queueSource) ?? PlayerWords.nowPlaying)
                .font(.footnote.weight(.semibold))
                .foregroundStyle(TuvimaTokens.textSecondaryColor)
                .lineLimit(1)
                .frame(maxWidth: .infinity)
            Menu {
                ForEach(PlayerControls.menu(kind: item.kind)) { row in
                    Button(row.label) { panel = PlayerPanel(rawValue: row.key) }
                }
            } label: {
                Image(systemName: "ellipsis")
                    .font(.system(size: 20))
                    .foregroundStyle(TuvimaTokens.textPrimary)
                    .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                    .contentShape(Rectangle())
            }
            .accessibilityLabel("More actions")
        }
    }

    @ViewBuilder
    private var loading: some View {
        switch playback.loadState {
        case .preparing:
            ProgressView().controlSize(.large)
        case .failed(let message):
            VStack(spacing: TuvimaTokens.space3) {
                Text(message).multilineTextAlignment(.center)
                Button("Try again") { playback.retry() }.buttonStyle(.borderedProminent)
            }
            .padding()
            .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
        case .idle, .ready:
            EmptyView()
        }
    }

    private func titleLine(_ item: PlaybackQueueEntry) -> some View {
        let chapter = item.kind == .audiobook && playback.chapters.indices.contains(playback.chapterIndex)
            ? Chapters.name(playback.chapters, index: playback.chapterIndex) : nil
        return HStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 2) {
                Text(item.title).font(.title3.bold()).foregroundStyle(TuvimaTokens.textPrimary).lineLimit(2)
                if let line = LockScreen.line2(item, chapter: chapter) {
                    Text(line).font(.subheadline).foregroundStyle(TuvimaTokens.textSecondaryColor).lineLimit(1)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if item.kind == .music && item.workID != nil {
                ForEach(SongReaction.allCases, id: \.self) { choice in
                    let on = playback.reaction == choice
                    let symbol = choice == .like ? "hand.thumbsup" : "hand.thumbsdown"
                    toggle(on ? "\(choice.label)d" : choice.label, symbol: on ? "\(symbol).fill" : symbol, on: on) {
                        playback.press(choice)
                    }
                }
                if let saved = playback.songSaved {
                    toggle(saved ? "Remove from Favorites" : "Add to Favorites", symbol: saved ? "heart.fill" : "heart", on: saved) {
                        playback.toggleFavorite()
                    }
                }
            }
        }
    }

    private func toggle(_ label: String, symbol: String, on: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 20))
                .foregroundStyle(on ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
    }

    private func tools(_ item: PlaybackQueueEntry) -> some View {
        let controls = PlayerControls.tools(
            kind: item.kind,
            hasChapters: !playback.chapters.isEmpty,
            canBookmark: playback.canBookmark,
            speed: playback.speed,
            sleepBadge: SleepTimerRules.badge(playback.sleepTimer, now: Date())
        )
        return HStack(alignment: .top, spacing: 0) {
            ForEach(controls) { control in
                Button { panel = PlayerPanel(rawValue: control.key) } label: { ToolLabel(control: control) }
                    .buttonStyle(.plain)
                    .accessibilityLabel(control.badge.map { "\(control.label) \($0)" } ?? control.label)
            }
            VStack(spacing: TuvimaTokens.space1) {
                AirPlayButton().frame(width: TuvimaTokens.tapTarget, height: 28)
                Text(PlayerWords.airPlay).font(.caption2).foregroundStyle(TuvimaTokens.textPrimary)
                    .accessibilityHidden(true)
            }
            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget + TuvimaTokens.space2)
        }
    }
}

/// The transport row. It follows the clock (Previous dims and chapters move with the position), so it redraws alone.
private struct NowPlayingTransport: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    let kind: PlaybackKind

    var body: some View {
        let controls = PlayerControls.transport(
            kind: kind, skip: playback.skip, playing: playback.isPlaying,
            canPrevious: playback.canPrevious, canNext: playback.canNext,
            shuffle: playback.playQueue.isShuffled, repeatChoice: playback.repeatChoice
        )
        HStack(spacing: 0) {
            ForEach(controls) { control in
                let isPlay = control.key == "play-pause"
                TransportButton(
                    control: control, repeatChoice: playback.repeatChoice,
                    size: isPlay ? 68 : TuvimaTokens.controlHeightMain, large: isPlay
                ) { press(control) }
                .frame(maxWidth: .infinity)
            }
        }
    }

    private func press(_ control: PlayerControl) {
        switch control.key {
        case "shuffle": playback.setShuffle(!playback.playQueue.isShuffled)
        case "repeat": playback.cycleRepeat()
        case "previous": playback.previous()
        case "next": playback.next()
        case "skip-back": playback.skipBack()
        case "skip-forward": playback.skipForward()
        default: playback.togglePlay()
        }
    }
}
