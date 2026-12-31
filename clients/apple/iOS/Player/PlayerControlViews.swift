import SwiftUI
import TuvimaCore

/// The system picture for a player control.
func playerSymbol(_ control: PlayerControl, repeatChoice: RepeatChoice = .off) -> String {
    switch control.key {
    case "play-pause": control.label == PlayerWords.pause ? "pause.fill" : "play.fill"
    case "previous": "backward.end.fill"
    case "next": "forward.end.fill"
    case "skip-back": skipSymbol("gobackward", control.seconds)
    case "skip-forward": skipSymbol("goforward", control.seconds)
    case "shuffle": "shuffle"
    case "repeat": repeatChoice == .one ? "repeat.1" : "repeat"
    case "lyrics": "quote.bubble"
    case "queue": "list.bullet"
    case "history": "clock.arrow.circlepath"
    case "chapters": "list.bullet.indent"
    case "speed": "speedometer"
    case "sleep-timer": "moon.zzz"
    case "bookmarks": "bookmark"
    case "audio-subtitles": "captions.bubble"
    case "episodes": "rectangle.stack"
    default: "ellipsis"
    }
}

private func skipSymbol(_ base: String, _ seconds: Int?) -> String {
    guard let seconds, [5, 10, 15, 30, 45, 60, 75, 90].contains(seconds) else { return base }
    return "\(base).\(seconds)"
}

/// One transport button: a bare glyph in a target of at least 44 points. A dimmed button stays in place.
struct TransportButton: View {
    let control: PlayerControl
    var repeatChoice: RepeatChoice = .off
    var size: CGFloat = TuvimaTokens.controlHeightMain
    var large = false
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: playerSymbol(control, repeatChoice: repeatChoice))
                .font(.system(size: large ? size * 0.42 : size * 0.46, weight: .semibold))
                .foregroundStyle(large ? TuvimaTokens.textOnAccent
                    : control.selected ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                .frame(width: size, height: size)
                .background {
                    if large { Circle().fill(TuvimaTokens.accentPrimary) }
                }
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(control.dimmed)
        .opacity(control.dimmed ? 0.35 : 1)
        .accessibilityLabel(control.key == "repeat" ? repeatChoice.label : control.label)
        .accessibilityAddTraits(control.selected ? .isSelected : [])
    }
}

/// A bare icon with a small label under it (the bottom row of the players).
struct ToolLabel: View {
    let control: PlayerControl
    var iconOnly = false
    var position: String? = nil

    var body: some View {
        VStack(spacing: TuvimaTokens.space1) {
            Image(systemName: playerSymbol(control))
                .font(.system(size: 20))
                .frame(height: 28)
            if !iconOnly || control.badge != nil || position != nil {
                Text(position ?? control.badge ?? shortLabel)
                    .font(.caption2)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
        }
        .foregroundStyle(control.selected ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
        .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget + TuvimaTokens.space2)
        .contentShape(Rectangle())
    }

    private var shortLabel: String { control.key == "speed" ? "Speed" : control.label }
}

/// The seek bar with a tick for each bookmark, and the time played and left under it. A drag seeks when it ends.
struct PlayerTimelineView: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    @State private var dragging: Double?
    /// Called while the person drags, so the video's controls stay up.
    var touched: (() -> Void)? = nil

    var body: some View {
        let wholeBook = playback.device.timelineWholeBook == true
        let chapters = playback.current?.kind == .audiobook ? playback.chapters : []
        let timeline = Chapters.timeline(chapters, position: clock.position, duration: clock.duration, wholeBook: wholeBook)
        let ticks = BookmarkRules.ticks(
            playback.bookmarks, timeline: timeline, show: playback.device.showBookmarksOnTimeline != false
        )
        VStack(spacing: 2) {
            Slider(
                value: Binding(get: { dragging ?? timeline.fraction }, set: {
                    dragging = $0
                    touched?()
                }),
                in: 0...1
            ) { editing in
                if !editing, let value = dragging {
                    playback.seek(to: timeline.seconds(at: value))
                    dragging = nil
                }
            }
            .tint(TuvimaTokens.textPrimary)
            .disabled(clock.duration == nil)
            .accessibilityLabel("Seek bar")
            .accessibilityValue("\(timeline.elapsed) played")
            if !ticks.isEmpty {
                GeometryReader { proxy in
                    ForEach(Array(ticks.enumerated()), id: \.offset) { _, tick in
                        Rectangle()
                            .fill(TuvimaTokens.accentPrimaryHover)
                            .frame(width: 3, height: 6)
                            .offset(x: (proxy.size.width - 3) * tick)
                    }
                }
                .frame(height: 6)
                .accessibilityHidden(true)
            }
            HStack {
                Text(dragging.map { PlayerText.time(timeline.seconds(at: $0) - timeline.start) } ?? timeline.elapsed)
                Spacer()
                if playback.current?.kind == .audiobook, let end = timeline.end, playback.speed > 0 {
                    let position = dragging.map { timeline.seconds(at: $0) } ?? clock.position
                    let minutes = Int(ceil(max(0, end - position) / playback.speed / 60))
                    let left = "\(minutes / 60)h \(minutes % 60)m left"
                    if chapters.isEmpty {
                        Text(left)
                    } else {
                        Button {
                            playback.updateDevice { $0.timelineWholeBook = !wholeBook }
                            touched?()
                        } label: {
                            Text("\(wholeBook ? ChapterPanel.wholeBook : ChapterPanel.chapter) · \(left)")
                                .frame(minHeight: 44)
                        }
                        .accessibilityHint("Switch between chapter and whole book")
                    }
                    Spacer()
                }
                Text(timeline.left)
            }
            .font(.caption.monospacedDigit())
            .foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
    }
}
