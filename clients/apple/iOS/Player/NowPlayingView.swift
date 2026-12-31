import SwiftUI
import MediaPlayer
import TuvimaCore

/// The panels of the music and audiobook players and of the video player. One is open at a time.
enum PlayerPanel: String, Identifiable {
    case queue, lyrics, chapters, speed, sleepTimer = "sleep-timer", bookmarks
    case settings = "playback-settings", audioSubtitles = "audio-subtitles", episodes

    var id: String { rawValue }
}

/// The full-screen Now playing of a song or an audiobook (mock sheet screen 2 and the contract's phone rows): a close
/// chevron, "Playing from ..." and the "..." menu; the cover; the title line; the timeline; the transport; and a row of
/// accessible icons, ending in AirPlay. Closing it, by the chevron or a swipe down, leaves playback going.
/// The system volume view observes the active audio route.
struct NowPlayingView: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var panel: PlayerPanel?
    @State private var inlinePanel: PlayerPanel?
    @State private var showHistory = false
    private var selectedTool: String? { inlinePanel == .queue && showHistory ? "history" : inlinePanel?.rawValue }
    @State private var showingDetails = false
    @State private var returnToLyrics = false
    @State private var chapterReveal = 0
    @State private var controlsHidden = false
    @GestureState private var touching = false
    @State private var interaction = 0
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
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
                    if inlinePanel == nil && value.translation.height > abs(value.translation.width) { drag = value.translation.height }
                }
                .onEnded { value in
                    if drag > 0 && value.predictedEndTranslation.height > 220 { playback.closeScreen() }
                    withAnimation(.spring(duration: 0.25)) { drag = 0 }
                }
        )
        .simultaneousGesture(DragGesture(minimumDistance: 0)
            .updating($touching) { _, state, _ in state = true }
            .onEnded { _ in wake() })
        .accessibilityAction(.escape) { closePanelOrPlayer() }
        .task(id: interaction) {
            guard playback.isPlaying, panel == nil, !showingDetails, !touching, !voiceOver else { return }
            do { try await Task.sleep(for: .seconds(5)) } catch { return }
            controlsHidden = true
        }
        .onChange(of: playback.isPlaying) { _, _ in wake() }
        .onChange(of: touching) { _, _ in wake() }
        .onChange(of: voiceOver) { _, _ in wake() }
        .onChange(of: showingDetails) { _, _ in wake() }
        .onChange(of: panel) { _, _ in wake() }
        .sheet(item: $panel) { PlayerPanelSheet(panel: $0) }
        // A panel belongs to the item it was opened for.
        .onChange(of: playback.current?.kind) { _, _ in
            showingDetails = false
            panel = nil
            inlinePanel = nil
            returnToLyrics = false
            wake()
        }
    }

    private func wake() {
        controlsHidden = false
        interaction += 1
    }

    private func closePanelOrPlayer() {
        if inlinePanel == nil { playback.closeScreen() }
        else { inlinePanel = inlinePanel == .queue && returnToLyrics ? .lyrics : nil }
        wake()
    }

    private func select(_ key: String) {
        wake()
        switch key {
        case "queue", "history":
            if selectedTool == key { closePanelOrPlayer() }
            else {
                if inlinePanel != .queue { returnToLyrics = inlinePanel == .lyrics }
                showHistory = key == "history"
                inlinePanel = .queue
            }
        case "lyrics": inlinePanel = inlinePanel == .lyrics ? nil : .lyrics
        case "chapters":
            inlinePanel = .chapters
            chapterReveal += 1
        default: panel = PlayerPanel(rawValue: key)
        }
    }

    private func content(_ item: PlaybackQueueEntry) -> some View {
        VStack(spacing: TuvimaTokens.space3) {
            topLine(item)
            if inlinePanel != nil { titleLine(item) }
            switch inlinePanel {
            case .lyrics: LyricsPanel()
            case .queue: QueuePanel(selection: $showHistory)
            case .chapters: ChaptersPanel(reveal: chapterReveal)
            default:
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
            }
            if !controlsHidden {
                PlayerTimelineView(touched: wake)
                NowPlayingTransport(kind: item.kind)
                if item.kind == .music {
                    HStack {
                        Image(systemName: "speaker.fill").accessibilityHidden(true)
                        SystemVolume().frame(height: 32)
                        Menu {
                            ForEach(["Off", "Warm", "Bright", "Vocals"], id: \.self) { choice in
                                Button(choice == playback.equalizer ? "✓ " + choice : choice) {
                                    playback.selectEqualizer(choice)
                                }
                            }
                            if playback.equalizerUnavailable { Text("Unavailable for this stream") }
                        } label: {
                            Text(playback.equalizerUnavailable ? "EQ !" : "EQ").frame(minWidth: 44, minHeight: 44)
                        }
                        .accessibilityLabel("Equalizer")
                        Image(systemName: "speaker.wave.3.fill").accessibilityHidden(true)
                    }
                    .font(.caption)
                    .foregroundStyle(TuvimaTokens.textSecondaryColor)
                }
                TimelineView(.periodic(from: .now, by: 1)) { _ in tools(item) }
            }
        }
        .padding(.bottom, TuvimaTokens.space2)
    }

    private func topLine(_ item: PlaybackQueueEntry) -> some View {
        HStack(spacing: 0) {
            BareIconButton(label: "Close", systemImage: "chevron.down") { closePanelOrPlayer() }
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
                Text(item.title).font(.custom("InterVariable", size: 20, relativeTo: .title3).bold()).foregroundStyle(TuvimaTokens.textPrimary).lineLimit(2)
                if let line = LockScreen.line2(item, chapter: chapter) {
                    Text(line).font(.custom("InterVariable", size: 15, relativeTo: .subheadline)).foregroundStyle(TuvimaTokens.textSecondaryColor).lineLimit(1)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if item.kind == .audiobook {
                BareIconButton(label: "Book details", systemImage: "info.circle") { showingDetails = true }
                    .sheet(isPresented: $showingDetails) {
                        NavigationStack {
                            List {
                                Text(item.title).font(.headline)
                                if let author = item.author { Text(author) }
                                if let chapter { Text(chapter) }
                                if let duration = item.durationSeconds { Text(PlayerText.time(duration)) }
                            }
                            .navigationTitle("Book details")
                            .toolbar { Button("Done") { showingDetails = false } }
                        }
                        .presentationDetents([.medium, .large])
                    }
            }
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
                Button { select(control.key) } label: {
                    ToolLabel(control: control, iconOnly: true, position: control.key == "chapters"
                        ? "\(playback.chapterIndex + 1)/\(playback.chapters.count)" : nil)
                        .background(selectedTool == control.key ? TuvimaTokens.bgSurfaceHover : Color.clear, in: Capsule())
                }
                    .buttonStyle(.plain)
                    .accessibilityLabel(control.badge.map { "\(control.label) \($0)" } ?? control.label)
            }
            AirPlayButton()
                .frame(maxWidth: .infinity, minHeight: 48)
                .accessibilityLabel(PlayerWords.airPlay)
        }
    }
}

private struct SystemVolume: UIViewRepresentable {
    func makeUIView(context: Context) -> MPVolumeView {
        let volume = MPVolumeView()
        volume.showsRouteButton = false
        return volume
    }

    func updateUIView(_ view: MPVolumeView, context: Context) {}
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
