import SwiftUI
import TuvimaCore

/// Keeps the now-playing bar at the bottom of a page while something is playing.
struct MiniPlayerInset: ViewModifier {
    func body(content: Content) -> some View {
        content
            .safeAreaInset(edge: .bottom) { MiniPlayerBar() }
            // Pushed pages sit on the app's own background, as the shell's pages do.
            .background(TuvimaTokens.bgRoot.ignoresSafeArea())
    }
}

/// The 56 point mini player above the dock: cover, title, second line and the contract's buttons, with a thin progress
/// line. A tap opens Now playing. It draws nothing while no song or audiobook is loaded (a video has its own screen).
struct MiniPlayerBar: View {
    @EnvironmentObject private var playback: PlaybackCoordinator

    private static let height: CGFloat = 56

    var body: some View {
        if let item = playback.current, !(playback.kindIsKnown && item.kind.isVideo) {
            VStack(spacing: 0) {
                if let problem = playback.error {
                    Text(problem)
                        .font(.caption)
                        .foregroundStyle(TuvimaTokens.textPrimary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, TuvimaTokens.space4)
                        .padding(.vertical, TuvimaTokens.space2)
                }
                HStack(spacing: 0) {
                    Button { playback.openNowPlaying() } label: {
                        HStack(spacing: TuvimaTokens.space3) {
                            ArtworkImage(path: item.artworkPath)
                                .frame(width: Self.height, height: Self.height)
                            VStack(alignment: .leading, spacing: 1) {
                                Text(item.title)
                                    .font(.subheadline.weight(.semibold))
                                    .foregroundStyle(TuvimaTokens.textPrimary)
                                    .lineLimit(1)
                                if let line = secondLine(item) {
                                    Text(line)
                                        .font(.caption)
                                        .foregroundStyle(TuvimaTokens.textSecondaryColor)
                                        .lineLimit(1)
                                }
                            }
                            Spacer(minLength: 0)
                        }
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityHint("Open Now playing")
                    ForEach(PlayerControls.miniBar(
                        kind: item.kind, skip: playback.skip, playing: playback.isPlaying, canNext: playback.canNext
                    )) { control in
                        TransportButton(control: control, size: TuvimaTokens.tapTarget) { press(control) }
                    }
                }
                .frame(height: Self.height)
                MiniProgress(clock: playback.clock)
            }
            .background(TuvimaTokens.bgSurfaceElevated)
        }
    }

    private func secondLine(_ item: PlaybackQueueEntry) -> String? {
        LockScreen.line2(
            item,
            chapter: item.kind == .audiobook && playback.chapters.indices.contains(playback.chapterIndex)
                ? Chapters.name(playback.chapters, index: playback.chapterIndex) : nil
        )
    }

    private func press(_ control: PlayerControl) {
        switch control.key {
        case "play-pause": playback.togglePlay()
        case "next": playback.next()
        case "skip-forward": playback.skipForward()
        default: break
        }
    }
}

private struct MiniProgress: View {
    @ObservedObject var clock: PlayerClock

    var body: some View {
        GeometryReader { proxy in
            Rectangle()
                .fill(TuvimaTokens.accentPrimaryHover)
                .frame(width: proxy.size.width * fraction)
        }
        .frame(height: 2)
        .accessibilityHidden(true)
    }

    private var fraction: CGFloat {
        guard let duration = clock.duration, duration > 0 else { return 0 }
        return min(max(clock.position / duration, 0), 1)
    }
}
