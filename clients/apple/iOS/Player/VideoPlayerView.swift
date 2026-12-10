import SwiftUI
import TuvimaCore
import UIKit

/// The phone's video player: a top line (close, the title and its one line, AirPlay, the "..." menu), the five
/// transport buttons, one row of tools and the timeline; subtitles drawn over the picture; the paused details, the
/// Skip button and the end card. It may rotate to landscape. Closing it stops the video.
struct VideoPlayerView: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @State private var controlsShown = true
    @State private var touches = 0
    @State private var panel: PlayerPanel?

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()
            VideoSurface(support: playback.pictureInPicture)
                .ignoresSafeArea()
                .accessibilityHidden(true)
            SubtitleOverlay(raised: controlsShown).ignoresSafeArea()
            tapAreas
            switch playback.loadState {
            case .preparing, .idle: preparing
            case .failed(let message): failed(message)
            case .ready: ready
            }
            // The chat panel: docked at the side on an iPad, a sheet on an iPhone. Nothing is drawn unless the Engine says chat can be offered.
            if let chat = playback.together?.chat { WatchTogetherChatLayer(chat: chat) }
        }
        .foregroundStyle(.white)
        .allowsVideoRotation(true)
        .statusBarHidden(!controlsShown)
        .persistentSystemOverlays(controlsShown ? .automatic : .hidden)
        .sheet(item: $panel) { PlayerPanelSheet(panel: $0) }
        .accessibilityAction(.escape) { playback.closeScreen() }
        // The controls hide after 3 seconds of play, but never under VoiceOver or while a panel is open.
        .task(id: "\(controlsShown)-\(playback.isPlaying)-\(touches)-\(panel?.id ?? "")") {
            guard controlsShown, playback.isPlaying, panel == nil, !voiceOver else { return }
            try? await Task.sleep(for: .seconds(3))
            if !Task.isCancelled { controlsShown = false }
        }
        .onChange(of: playback.isPlaying, initial: true) { _, playing in
            UIApplication.shared.isIdleTimerDisabled = playing
        }
        .onDisappear { UIApplication.shared.isIdleTimerDisabled = false }
    }

    /// One tap shows or hides the controls; a double tap on a half skips back or forward.
    private var tapAreas: some View {
        HStack(spacing: 0) {
            tapArea { playback.skipBack() }
            tapArea { playback.skipForward() }
        }
        .ignoresSafeArea()
        .accessibilityElement()
        .accessibilityLabel(controlsShown ? "Hide controls" : "Show controls")
        .accessibilityAction { controlsShown.toggle() }
    }

    private func tapArea(_ doubleTap: @escaping () -> Void) -> some View {
        Color.clear
            .contentShape(Rectangle())
            .onTapGesture(count: 2) {
                doubleTap()
                touches += 1
            }
            .onTapGesture { controlsShown.toggle() }
    }

    private var preparing: some View {
        VStack(spacing: TuvimaTokens.space4) {
            Text(playback.title ?? "").font(.title3.bold()).multilineTextAlignment(.center)
            ProgressView().tint(.white)
            Text(PlayerWords.preparingVideo)
            Button("Cancel") { playback.closeScreen() }
                .buttonStyle(.bordered)
                .controlSize(.large)
        }
        .padding()
    }

    private func failed(_ message: String) -> some View {
        VStack(spacing: TuvimaTokens.space5) {
            Text(message).font(.headline).multilineTextAlignment(.center)
            HStack(spacing: TuvimaTokens.space3) {
                Button("Retry") { playback.retry() }.buttonStyle(.borderedProminent)
                Button("Close") { playback.closeScreen() }.buttonStyle(.bordered)
            }
            .controlSize(.large)
        }
        .padding()
    }

    @ViewBuilder
    private var ready: some View {
        VStack(spacing: 0) {
            if controlsShown { VideoTopBar(duration: clock.duration, panel: $panel) }
            if let link = playback.together {
                WatchTogetherStripHost(room: link.room, chat: link.chat, onLeave: { Task { await link.leave() } })
            }
            Spacer(minLength: 0)
            HStack(alignment: .bottom) {
                // The paused details sit at the bottom left; they hide while a panel or the end card is up.
                if !playback.isPlaying && panel == nil && !showsEndCard { PausedDetails() }
                Spacer(minLength: 0)
                VStack(alignment: .trailing, spacing: TuvimaTokens.space3) {
                    if showsEndCard {
                        EndCardView()
                    } else if let offer = SkipSegments.offer(
                        position: clock.position, segments: playback.manifest?.segments ?? [], duration: clock.duration
                    ) {
                        Button(offer.label) { playback.seek(to: offer.targetSeconds) }
                            .buttonStyle(.borderedProminent)
                            .controlSize(.large)
                    }
                }
            }
            .padding(.horizontal, TuvimaTokens.space4)
            .padding(.bottom, TuvimaTokens.space2)
            if controlsShown { bottomBar }
        }
        .overlay {
            if controlsShown, let item = playback.current { transport(item) }
        }
    }

    private var showsEndCard: Bool {
        playback.endCardOffer != .none && !playback.endCardClosed && playback.nextVideo != nil
    }

    private func transport(_ item: PlaybackQueueEntry) -> some View {
        HStack(spacing: TuvimaTokens.space3) {
            ForEach(PlayerControls.transport(
                kind: item.kind, skip: playback.skip, playing: playback.isPlaying,
                canPrevious: playback.canPrevious, canNext: playback.canNext
            )) { control in
                let isPlay = control.key == "play-pause"
                TransportButton(control: control, size: isPlay ? 72 : 52) {
                    switch control.key {
                    case "previous": playback.previous()
                    case "next": playback.next()
                    case "skip-back": playback.skipBack()
                    case "skip-forward": playback.skipForward()
                    default: playback.togglePlay()
                    }
                    touches += 1
                }
                .background(Circle().fill(.black.opacity(0.55)))
            }
        }
    }

    private var bottomBar: some View {
        VStack(spacing: TuvimaTokens.space1) {
            HStack(alignment: .top, spacing: 0) {
                ForEach(PlayerControls.tools(
                    kind: playback.current?.kind ?? .film,
                    hasEpisodes: !playback.show.seasons.isEmpty,
                    canBookmark: playback.canBookmark
                )) { control in
                    Button {
                        panel = PlayerPanel(rawValue: control.key)
                        touches += 1
                    } label: {
                        ToolLabel(control: control)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(control.label)
                }
            }
            PlayerTimelineView(touched: { touches += 1 })
        }
        .frame(maxWidth: 720)
        .padding(.horizontal, TuvimaTokens.space4)
        .padding(.bottom, TuvimaTokens.space1)
        .frame(maxWidth: .infinity)
        .background(Color.black.opacity(0.7).ignoresSafeArea(edges: .bottom))
    }
}

/// Close, the title and its one line, AirPlay and the "..." menu. A view of its own, so the menu is not rebuilt as
/// the clock moves.
private struct VideoTopBar: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    let duration: Double?
    @Binding var panel: PlayerPanel?

    var body: some View {
        HStack(spacing: 0) {
            Button { playback.closeScreen() } label: { glyph("xmark") }
                .buttonStyle(.plain)
                .accessibilityLabel("Close video")
            VStack(alignment: .leading, spacing: 2) {
                if let item = playback.current {
                    Text(item.showTitle ?? item.title).font(.headline).lineLimit(1)
                    let line = PlayerText.videoDetailLine(item, title: item.title, duration: duration)
                    if !line.isEmpty { Text(line).font(.caption).opacity(0.75).lineLimit(1) }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.leading, TuvimaTokens.space2)
            AirPlayButton(video: true)
                .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
            Menu {
                ForEach(PlayerControls.menu(
                    kind: playback.current?.kind ?? .film, canPictureInPicture: PictureInPictureSupport.isSupported
                )) { row in
                    Button(row.label) {
                        if row.key == "picture-in-picture" {
                            playback.pictureInPicture.start()
                        } else {
                            panel = PlayerPanel(rawValue: row.key)
                        }
                    }
                }
            } label: {
                glyph("ellipsis")
            }
            .accessibilityLabel("More options")
        }
        .padding(.horizontal, TuvimaTokens.space2)
        // 70% black behind white text keeps at least 4.5:1 contrast over any picture.
        .background(Color.black.opacity(0.7).ignoresSafeArea(edges: .top))
    }

    private func glyph(_ symbol: String) -> some View {
        Image(systemName: symbol)
            .font(.system(size: 20))
            .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
            .contentShape(Rectangle())
    }
}

/// The Engine's subtitle file drawn over the picture in the person's chosen look.
private struct SubtitleOverlay: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    let raised: Bool

    var body: some View {
        GeometryReader { proxy in
            if let words = clock.subtitleText {
                let style = SubtitleAppearance.style(playback.preferences, playback.device)
                let background = SubtitleAppearance.background(playback.preferences, playback.device)
                // The picture keeps its shape, so its height on screen follows the narrower side in portrait.
                let pictureHeight = min(proxy.size.height, proxy.size.width * 9 / 16)
                let size = max(14, pictureHeight * SubtitleAppearance.sizeFraction(
                    style: style, profileSize: playback.preferences?.subtitleSize
                ))
                let contrast = style == "High contrast"
                Text(words)
                    .font(.system(size: size, weight: .medium))
                    .multilineTextAlignment(.center)
                    .foregroundStyle(.white)
                    .shadow(color: .black, radius: background == "Box" || contrast ? 0 : background == "Shadow" ? 4 : 1,
                            x: 0, y: background == "Shadow" ? 2 : 0)
                    .padding(.horizontal, TuvimaTokens.space2)
                    .background(contrast ? Color.black : background == "Box" ? Color.black.opacity(0.6) : Color.clear)
                    .padding(.horizontal, TuvimaTokens.space4)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
                    .padding(.bottom, raised ? 150 : 32)
            }
        }
        .allowsHitTesting(false)
    }
}

private struct PausedDetails: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock

    var body: some View {
        if let item = playback.current {
            let line = PlayerText.videoDetailLine(item, title: item.title, duration: clock.duration)
            let description = item.kind == .film ? "" : playback.show.find(item.assetID)?.description ?? ""
            VStack(alignment: .leading, spacing: 4) {
                Text(item.showTitle ?? item.title).font(.headline).lineLimit(2)
                if !line.isEmpty { Text(line).font(.subheadline).opacity(0.85).lineLimit(1) }
                if !description.isEmpty { Text(description).font(.caption).opacity(0.75).lineLimit(3) }
            }
            .padding(TuvimaTokens.space3)
            .frame(maxWidth: 360, alignment: .leading)
            .background(
                LinearGradient(colors: [.black.opacity(0.8), .clear], startPoint: .leading, endPoint: .trailing),
                in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl)
            )
            .allowsHitTesting(false)
        }
    }
}

/// "Up next", with autoplay on the countdown, the next item's still and title, and Cancel and Play now.
private struct EndCardView: View {
    @EnvironmentObject private var playback: PlaybackCoordinator

    var body: some View {
        if let next = playback.nextVideo, let item = playback.current {
            let card = NextEpisodeRules.card(
                nextTitle: PlayerText.join([
                    PlayerText.episodeCode(season: next.seasonNumber, episode: next.episodeNumber), next.title,
                ]) ?? next.title,
                kind: item.kind,
                secondsLeft: playback.endCardSecondsLeft
            )
            VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
                Text(card.heading).font(.caption.bold())
                if let countdown = card.countdown { Text(countdown).font(.caption).opacity(0.85) }
                HStack(spacing: TuvimaTokens.space3) {
                    ArtworkImage(path: ClientRoutes.serverPicturePath(next.artworkPath))
                        .frame(width: 96, height: 54)
                        .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusSm))
                    VStack(alignment: .leading, spacing: 2) {
                        Text(card.title).font(.subheadline.bold()).lineLimit(2)
                        Text(card.kindLine).font(.caption).opacity(0.75)
                    }
                }
                HStack(spacing: TuvimaTokens.space2) {
                    Button(card.cancel) { playback.cancelEndCard() }.buttonStyle(.bordered)
                    Button(card.playNow) { playback.goToNextItem(afterEnd: true) }.buttonStyle(.borderedProminent)
                }
                .controlSize(.large)
            }
            .padding(TuvimaTokens.space4)
            .frame(maxWidth: 320, alignment: .leading)
            .background(.black.opacity(0.8), in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
            .accessibilityElement(children: .contain)
        }
    }
}
