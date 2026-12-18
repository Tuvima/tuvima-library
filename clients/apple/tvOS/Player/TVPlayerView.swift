import AVFoundation
import SwiftUI
import TuvimaCore
import UIKit

// The television player's screen, drawn 1:1 from the approved mock-up
// (engineering/design/mockups/tv-player/tv-player-panels.html). The mock is a 1920 x 1080 picture and so is the Apple TV
// screen in points, so every size here is the mock's own. Only text the mock draws below 24 is raised to the contract's
// smallest size. These views only draw: where focus is and what each key does come from the core rules.

enum TVPlayerColors {
    static let shell = TuvimaTokens.bgShell
    static let hover = TuvimaTokens.bgSurfaceHover
    static let text = TuvimaTokens.textPrimary
    static let secondary = TuvimaTokens.textSecondaryColor
    static let muted = TuvimaTokens.textMuted
    static let accent = TuvimaTokens.accentPrimary
    static let line = TuvimaTokens.textMuted.opacity(0.16)
    static let button = TuvimaTokens.bgSurfaceElevated.opacity(0.85)
    static let glow = Color.white.opacity(0.28)
}

private typealias C = TVPlayerColors

struct TVPlayerScreen: View {
    @ObservedObject var player: TVPlayerController

    var body: some View {
        ZStack {
            Color.black
            TVVideoSurface(player: player.player)
            TVPlayerOverlay(state: player.screen)
            if let window = player.find { TVFindWindow(window: window, model: window.model) }
            TVRemoteInput(spoken: spoken) { player.press($0) }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .ignoresSafeArea()
        .alert(TVPanels.edit, isPresented: renaming) {
            TextField("Name", text: name)
            Button("Save") {
                if let change = player.renaming { player.rename(change) }
            }
            Button("Cancel", role: .cancel) {}
        }
    }

    private var renaming: Binding<Bool> {
        // Cleared a turn later, so Save still reads the name whichever the system does first.
        Binding(get: { player.renaming != nil }, set: { shown in
            if !shown { Task { @MainActor in player.renaming = nil } }
        })
    }

    private var name: Binding<String> {
        Binding(get: { player.renaming?.label ?? "" }, set: { player.renaming?.label = $0 })
    }

    /// What VoiceOver says for the focused control.
    private var spoken: String {
        if let window = player.find { return TVFindWindow.spoken(window) }
        let state = player.screen
        if let status = state.status { return status }
        if let card = state.endCard, state.panel == nil {
            let button = state.endFocus == TVPlayerLogic.endCardPlayNow ? card.playNow : card.cancel
            return "\(card.heading), \(card.title), \(button)"
        }
        switch state.focus.zone {
        case .timeline:
            return ["Timeline", state.timeline.elapsed, state.timeline.left, state.finish].compactMap { $0 }.joined(separator: ", ")
        case .transport:
            guard state.transport.indices.contains(state.focus.transportIndex) else { return state.title }
            let control = state.transport[state.focus.transportIndex]
            return control.dimmed ? "\(control.label), dimmed" : control.label
        case .tools:
            return state.tools.indices.contains(state.focus.toolIndex) ? state.tools[state.focus.toolIndex].label : state.title
        case .panel:
            guard let panel = state.panel else { return state.title }
            if state.panelFocus.index < 0 { return panel.back && state.panelFocus.sub == 0 ? "Back" : TVPanels.close }
            let items = panel.focusable
            guard !items.isEmpty else { return panel.title }
            switch items[min(state.panelFocus.index, items.count - 1)] {
            case .row(let row):
                if state.panelFocus.sub > 0 && state.panelFocus.sub <= row.actions.count {
                    return row.actions[state.panelFocus.sub - 1].label
                }
                return [row.title, row.detail, row.trailing, row.checked ? "selected" : nil].compactMap { $0 }.joined(separator: ", ")
            case .toggle(_, let label, let on): return "\(label), \(on ? "on" : "off")"
            case .segment(_, let options, let selected): return options.first { $0.key == selected }?.label ?? panel.title
            default: return panel.title
            }
        }
    }
}

/// The picture.
struct TVVideoSurface: UIViewRepresentable {
    let player: AVPlayer

    final class Surface: UIView {
        override static var layerClass: AnyClass { AVPlayerLayer.self }
        var playerLayer: AVPlayerLayer? { layer as? AVPlayerLayer }
    }

    func makeUIView(context: Context) -> Surface {
        let view = Surface()
        view.isUserInteractionEnabled = false
        view.playerLayer?.videoGravity = .resizeAspect
        view.playerLayer?.player = player
        return view
    }

    func updateUIView(_ view: Surface, context: Context) { view.playerLayer?.player = player }
}

struct TVPlayerOverlay: View {
    let state: TVPlayerScreenState

    var body: some View {
        ZStack {
            if let status = state.status {
                Color.black
                Text(status).font(.system(size: 34)).foregroundStyle(C.text).multilineTextAlignment(.center).padding(96)
            } else if state.kind.isVideo {
                video
            } else {
                nowPlaying
            }
            if let strip = state.together { TVTogetherStrip(strip: strip) }
            if !state.chatStrip.isEmpty && state.panel == nil { TVChatStrip(lines: state.chatStrip) }
            if let panel = state.panel {
                TVSidePanel(panel: panel, state: state)
                    .frame(maxWidth: .infinity, alignment: .trailing)
            }
            if let card = state.endCard {
                TVEndCard(card: card, focus: state.endFocus, image: state.endCardImage)
                    .padding(.trailing, 96)
                    .padding(.bottom, 330)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
            }
        }
        .frame(width: 1920, height: 1080)
        // The one focusable view reads the screen for VoiceOver.
        .accessibilityHidden(true)
    }

    private var panelOpen: Bool { state.panel != nil }

    @ViewBuilder
    private var video: some View {
        let paused = !state.playing
        let details = TVPlayerLogic.pausedDetailsVisible(paused: paused, panelOpen: panelOpen, endCard: state.endCard != nil)
        let controls = state.overlayVisible || paused || state.endCard != nil
        if let subtitle = state.subtitle { subtitles(subtitle, raised: controls) }
        // While a panel is open the picture is dimmed a little so the panel reads.
        if panelOpen { Color.black.opacity(0.35) }
        if controls {
            LinearGradient(colors: [.clear, .black.opacity(0.88)], startPoint: .top, endPoint: .bottom)
                .frame(height: 520)
                .frame(maxHeight: .infinity, alignment: .bottom)
            if !panelOpen {
                // The rating card stays at the top left.
                if !state.rating.isEmpty { rating }
                if state.endCard == nil { titleBlock(details) }
                timeline(width: 1920, focused: state.focus.zone == .timeline && state.overlayVisible)
            }
            transport
            if state.endCard == nil { tools }
        }
    }

    private var rating: some View {
        Text(state.rating)
            .font(.system(size: 24))
            .foregroundStyle(C.secondary)
            .padding(.horizontal, 20)
            .padding(.vertical, 10)
            .background(C.shell.opacity(0.8), in: RoundedRectangle(cornerRadius: 12))
            .overlay(RoundedRectangle(cornerRadius: 12).stroke(C.line, lineWidth: 1))
            .padding(.leading, 96)
            .padding(.top, 72)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }

    private func titleBlock(_ details: Bool) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(state.title).font(.system(size: 44, weight: .bold)).foregroundStyle(C.text).lineLimit(2)
            if !state.line.isEmpty {
                Text(state.line).font(.system(size: 30)).foregroundStyle(C.secondary).lineLimit(1)
            }
            // The short description shows only while paused, for episodes and lessons.
            if details && !state.description.isEmpty {
                Text(state.description)
                    .font(.system(size: 26)).foregroundStyle(C.muted).lineLimit(3)
                    .frame(maxWidth: 820, alignment: .leading)
                    .padding(.top, 6)
            }
        }
        .frame(maxWidth: 900, alignment: .leading)
        .padding(.leading, 96)
        .padding(.bottom, details ? 380 : 360)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
    }

    private func timeline(width: CGFloat, focused: Bool) -> some View {
        HStack(spacing: 24) {
            Text(state.timeline.elapsed).monospacedDigit()
            GeometryReader { box in
                let filled = box.size.width * min(max(state.timeline.fraction, 0), 1)
                ZStack(alignment: .leading) {
                    Capsule().fill(Color.white.opacity(0.2)).frame(height: 10)
                    Capsule().fill(C.accent).frame(width: filled, height: 10)
                    // A tick for each bookmark when "Show on timeline" is on.
                    ForEach(Array(state.ticks.enumerated()), id: \.offset) { _, tick in
                        Rectangle().fill(TuvimaTokens.accentCollection).frame(width: 4, height: 22)
                            .offset(x: box.size.width * tick - 2)
                    }
                    Circle().fill(.white)
                        .frame(width: focused ? 34 : 26, height: focused ? 34 : 26)
                        .overlay(Circle().stroke(focused ? C.glow : .clear, lineWidth: 6).padding(-3))
                        .offset(x: filled - (focused ? 17 : 13))
                }
                .frame(maxHeight: .infinity)
            }
            .frame(height: 40)
            Text([state.timeline.left, state.finish].compactMap { $0 }.joined(separator: " · ")).monospacedDigit()
        }
        .font(.system(size: 26))
        .foregroundStyle(C.secondary)
        .padding(.horizontal, 96)
        .frame(width: width)
        .padding(.bottom, 296)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
    }

    private var transport: some View {
        HStack(spacing: panelOpen ? 16 : 28) {
            ForEach(Array(state.transport.enumerated()), id: \.element.id) { index, control in
                TVTransportButton(
                    control: control, repeatChoice: state.repeatChoice,
                    focused: state.focus.zone == .transport && state.focus.transportIndex == index
                )
            }
        }
        // All five buttons share one centre line, 216 above the foot of the screen.
        .frame(width: panelOpen ? 1220 : 1920, height: 148)
        .padding(.bottom, 142)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
    }

    private var tools: some View {
        HStack(spacing: panelOpen ? 16 : 24) {
            ForEach(Array(state.tools.enumerated()), id: \.element.id) { index, tool in
                let focused = state.focus.zone == .tools && state.focus.toolIndex == index
                let selected = state.selectedTool == tool.key
                HStack(spacing: 12) {
                    Image(systemName: toolIcon(tool.key))
                    Text(tool.label).lineLimit(1)
                }
                .font(.system(size: panelOpen ? 24 : 26))
                .foregroundStyle(C.text)
                .padding(.horizontal, panelOpen ? 20 : 30)
                .frame(height: 76)
                .background(selected ? C.accent.opacity(0.35) : C.button, in: Capsule())
                .overlay(Capsule().stroke(focused ? .white : selected ? C.accent : .clear, lineWidth: 3))
                .overlay(Capsule().stroke(focused ? C.glow : .clear, lineWidth: 6).padding(-4))
            }
        }
        .frame(width: panelOpen ? 1220 : 1920, height: 76)
        .padding(.bottom, 56)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
    }

    private func toolIcon(_ key: String) -> String {
        switch key {
        case "episodes", "chapters": "list.bullet"
        case "audio-subtitles": "captions.bubble"
        case "bookmarks": "bookmark"
        case "playback-settings": "gearshape"
        default: "music.note"
        }
    }

    private func subtitles(_ text: String, raised: Bool) -> some View {
        let contrast = state.subtitleStyle == SubtitleAppearance.styles[2]
        let boxed = contrast || state.subtitleBackground == "Box"
        return Text(text)
            .font(.system(size: 1080 * state.subtitleFraction, weight: .semibold))
            .foregroundStyle(.white)
            .multilineTextAlignment(.center)
            .shadow(color: state.subtitleBackground == "Shadow" || contrast ? .black : .clear, radius: 3, x: 2, y: 2)
            .padding(.horizontal, 20)
            .padding(.vertical, 6)
            .background(boxed ? Color.black.opacity(contrast ? 1 : 0.6) : .clear, in: RoundedRectangle(cornerRadius: 8))
            .frame(maxWidth: panelOpen ? 1100 : 1500)
            .frame(width: panelOpen ? 1220 : 1920)
            .padding(.bottom, raised ? 520 : 80)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
    }

    /// Music and audiobooks: the cover, the title and second line, the timeline and the same transport.
    @ViewBuilder
    private var nowPlaying: some View {
        LinearGradient(
            colors: [Color(red: 0.169, green: 0.227, blue: 0.361), Color(red: 0.078, green: 0.102, blue: 0.169),
                     Color(red: 0.027, green: 0.035, blue: 0.059)],
            startPoint: .topLeading, endPoint: .bottomTrailing
        )
        HStack(spacing: 72) {
            TVArtwork(path: state.artworkPath)
                .frame(width: panelOpen ? 460 : 560, height: panelOpen ? 460 : 560)
                .clipShape(RoundedRectangle(cornerRadius: 16))
            VStack(alignment: .leading, spacing: 8) {
                Text(state.title).font(.system(size: 56, weight: .bold)).foregroundStyle(C.text).lineLimit(3)
                if !state.line.isEmpty {
                    Text(state.line).font(.system(size: 34)).foregroundStyle(C.secondary).lineLimit(2)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(.leading, panelOpen ? 96 : 160)
        .padding(.trailing, panelOpen ? 760 : 160)
        .padding(.top, 120)
        .padding(.bottom, 340)
        timeline(width: panelOpen ? 1220 : 1920, focused: state.focus.zone == .timeline)
        transport
        tools
    }
}

struct TVTransportButton: View {
    let control: PlayerControl
    let repeatChoice: RepeatChoice
    let focused: Bool

    var body: some View {
        let big = control.key == "play-pause"
        let size: CGFloat = big ? 136 : 112
        ZStack {
            Circle().fill(big ? C.accent : control.selected ? C.accent.opacity(0.55) : C.button)
            icon
        }
        .frame(width: size, height: size)
        .overlay(Circle().stroke(focused ? .white : .clear, lineWidth: 3))
        // The glow sits outside the button, so nothing moves when focus does.
        .overlay(Circle().stroke(focused ? C.glow : .clear, lineWidth: 6).padding(-4.5))
        .opacity(control.dimmed ? 0.35 : 1)
        .foregroundStyle(C.text)
    }

    @ViewBuilder
    private var icon: some View {
        switch control.key {
        case "skip-back", "skip-forward":
            ZStack {
                Image(systemName: control.key == "skip-back" ? "gobackward" : "goforward")
                    .font(.system(size: 70, weight: .light)).opacity(0.55)
                Text("\(control.seconds ?? 0)").font(.system(size: 24, weight: .bold)).offset(y: 3)
            }
        case "previous": Image(systemName: "backward.end.fill").font(.system(size: 36))
        case "next": Image(systemName: "forward.end.fill").font(.system(size: 36))
        case "shuffle": Image(systemName: "shuffle").font(.system(size: 40))
        case "repeat": Image(systemName: repeatChoice == .one ? "repeat.1" : "repeat").font(.system(size: 40))
        default:
            Image(systemName: control.label == PlayerWords.pause ? "pause.fill" : "play.fill").font(.system(size: 52))
        }
    }
}

struct TVEndCard: View {
    let card: EndCard
    let focus: Int
    let image: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(card.heading).font(.system(size: 34, weight: .bold)).foregroundStyle(C.text)
            if let countdown = card.countdown {
                Text(countdown).font(.system(size: 26)).foregroundStyle(C.secondary)
            }
            HStack(spacing: 20) {
                TVArtwork(path: image).frame(width: 150, height: 84).clipShape(RoundedRectangle(cornerRadius: 8))
                VStack(alignment: .leading) {
                    Text(card.title).font(.system(size: 28, weight: .semibold)).foregroundStyle(C.text).lineLimit(2)
                    Text(card.kindLine).font(.system(size: 24)).foregroundStyle(C.muted)
                }
                Spacer(minLength: 0)
            }
            .padding(.vertical, 20)
            HStack(spacing: 20) {
                button(card.cancel, focused: focus != TVPlayerLogic.endCardPlayNow, primary: false)
                button(card.playNow, focused: focus == TVPlayerLogic.endCardPlayNow, primary: true)
            }
        }
        .padding(30)
        .frame(width: 700)
        .background(TuvimaTokens.bgSurface.opacity(0.96), in: RoundedRectangle(cornerRadius: 18))
        .overlay(RoundedRectangle(cornerRadius: 18).stroke(C.line, lineWidth: 1))
    }

    private func button(_ label: String, focused: Bool, primary: Bool) -> some View {
        Text(label)
            .font(.system(size: 28))
            .foregroundStyle(C.text)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 16)
            .background(primary ? C.accent : TuvimaTokens.bgSurfaceElevated, in: Capsule())
            .overlay(Capsule().stroke(focused ? .white : .clear, lineWidth: 3))
            .overlay(Capsule().stroke(focused ? C.glow : .clear, lineWidth: 6).padding(-4))
    }
}
