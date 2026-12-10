import SwiftUI
import TuvimaCore

private typealias C = TVPlayerColors

/// A 700 wide panel at the right edge, full height: a fixed header (the tool's name and Close), a scrolling middle and a
/// fixed footer.
struct TVSidePanel: View {
    let panel: TVPanel
    let state: TVPlayerScreenState

    /// Nil unless focus is in the panel's rows.
    private var focusedKey: String? {
        state.focus.zone == .panel ? panel.focusedKey(state.panelFocus) : nil
    }

    private var sub: Int { state.panelFocus.sub }

    var body: some View {
        VStack(spacing: 0) {
            header
            Rectangle().fill(C.line).frame(height: 1)
            Group {
                if panel.id == .lyrics {
                    TVLyricsBody(lyrics: state.lyrics, current: state.lyricIndex)
                } else {
                    list
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            if !panel.footer.isEmpty {
                Rectangle().fill(C.line).frame(height: 1)
                VStack(alignment: .leading, spacing: 8) {
                    ForEach(Array(panel.footer.enumerated()), id: \.offset) { _, item in view(item) }
                }
                .padding(.horizontal, 20)
                .padding(.vertical, 18)
                .frame(maxWidth: .infinity, minHeight: 104, alignment: .leading)
            }
        }
        .frame(width: 700, height: 1080)
        .background(C.shell)
        .overlay(alignment: .leading) { Rectangle().fill(C.line).frame(width: 1) }
    }

    private var header: some View {
        let inHeader = state.focus.zone == .panel && state.panelFocus.index < 0
        return HStack(spacing: 20) {
            if panel.back { pill("‹", ringed: inHeader && sub == 0) }
            Text(panel.title).font(.system(size: 34, weight: .bold)).foregroundStyle(C.text).lineLimit(1)
            Spacer(minLength: 0)
            pill(TVPanels.close, ringed: inHeader && sub == (panel.back ? 1 : 0))
        }
        .padding(.horizontal, 36)
        .frame(height: 104)
    }

    private func pill(_ text: String, ringed: Bool) -> some View {
        Text(text)
            .font(.system(size: 26, weight: .medium))
            .foregroundStyle(C.secondary)
            .padding(.horizontal, 22)
            .frame(minHeight: 56)
            .background(ringed ? C.hover : .clear, in: Capsule())
            .overlay(Capsule().stroke(ringed ? .white : C.line, lineWidth: ringed ? 3 : 2))
    }

    private var list: some View {
        ScrollViewReader { scroll in
            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(Array(panel.body.enumerated()), id: \.offset) { offset, item in
                        view(item).id(item.focusKey ?? "line-\(offset)")
                    }
                }
                .padding(.horizontal, 28)
                .padding(.vertical, 20)
            }
            .onAppear { if let focusedKey { scroll.scrollTo(focusedKey, anchor: .center) } }
            .onChange(of: focusedKey) { _, key in
                if let key { withAnimation { scroll.scrollTo(key, anchor: .center) } }
            }
        }
    }

    @ViewBuilder
    private func view(_ item: TVItem) -> some View {
        let focused = item.focusKey != nil && item.focusKey == focusedKey
        switch item {
        case .label(let text), .note(let text):
            Text(text).font(.system(size: 24)).foregroundStyle(C.muted)
                .padding(.horizontal, 8).padding(.vertical, 6)
        case let .info(label, value):
            HStack {
                Text(label).foregroundStyle(C.muted)
                Spacer()
                Text(value).foregroundStyle(C.text)
            }
            .font(.system(size: 26))
            .padding(.horizontal, 16).padding(.vertical, 14)
        case .row(let row):
            if row.primary { primary(row, focused: focused) } else { rowView(row, focused: focused) }
        case let .segment(_, options, selected):
            HStack(spacing: 0) {
                ForEach(options, id: \.key) { option in
                    Text(option.label)
                        .font(.system(size: 26))
                        .foregroundStyle(option.key == selected ? .white : C.secondary)
                        .lineLimit(1)
                        .frame(maxWidth: .infinity, minHeight: 56)
                        .background(option.key == selected ? C.accent : .clear, in: Capsule())
                }
            }
            .overlay(Capsule().stroke(focused ? .white : C.line, lineWidth: focused ? 3 : 2))
            .padding(.bottom, 8)
        case .code(let value):
            // Read from the sofa: far larger than any other line of the panel, with wide spacing between the characters.
            Text(value)
                .font(.system(size: 72, weight: .bold, design: .monospaced))
                .foregroundStyle(C.text)
                .tracking(6)
                .lineLimit(1)
                .minimumScaleFactor(0.6)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 24)
                .accessibilityLabel(value.map(String.init).joined(separator: " "))
        case let .toggle(_, label, on):
            HStack {
                Text(label).font(.system(size: 26)).foregroundStyle(C.secondary)
                Spacer()
                Capsule().fill(on ? C.accent : TuvimaTokens.bgSurfaceElevated)
                    .frame(width: 84, height: 46)
                    .overlay(alignment: on ? .trailing : .leading) {
                        Circle().fill(.white).frame(width: 36, height: 36).padding(5)
                    }
            }
            .padding(.horizontal, 16)
            .frame(maxWidth: .infinity, minHeight: 66)
            .background(focused ? C.hover : .clear, in: RoundedRectangle(cornerRadius: 14))
            .overlay(RoundedRectangle(cornerRadius: 14).stroke(focused ? .white : .clear, lineWidth: 3))
        }
    }

    private func primary(_ row: TVRow, focused: Bool) -> some View {
        Text("＋ \(row.title)")
            .font(.system(size: 28, weight: .semibold))
            .foregroundStyle(.white)
            .frame(maxWidth: .infinity, minHeight: 72)
            .background(C.accent, in: RoundedRectangle(cornerRadius: 14))
            .overlay(RoundedRectangle(cornerRadius: 14).stroke(focused ? .white : .clear, lineWidth: 3))
            .overlay(RoundedRectangle(cornerRadius: 18).stroke(focused ? C.glow : .clear, lineWidth: 5).padding(-4))
    }

    private func rowView(_ row: TVRow, focused: Bool) -> some View {
        HStack(spacing: 20) {
            if row.showImage {
                TVArtwork(path: row.imagePath).frame(width: 150, height: 84).clipShape(RoundedRectangle(cornerRadius: 8))
            }
            VStack(alignment: .leading, spacing: 2) {
                Text(row.title).font(.system(size: 28, weight: .semibold)).foregroundStyle(C.text).lineLimit(1)
                if let detail = row.detail {
                    Text(detail).font(.system(size: 24)).foregroundStyle(C.muted).lineLimit(2)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if let chip = row.chip {
                Text(chip).font(.system(size: 24)).foregroundStyle(C.text).lineLimit(1).fixedSize()
                    .padding(.horizontal, 16).padding(.vertical, 2)
                    .background(C.accent.opacity(0.3), in: Capsule())
            }
            if row.checked {
                Image(systemName: "checkmark").font(.system(size: 30, weight: .bold)).foregroundStyle(C.accent)
            }
            if let trailing = row.trailing {
                Text(trailing).font(.system(size: 26)).foregroundStyle(C.secondary).lineLimit(1).fixedSize()
            }
            ForEach(Array(row.actions.enumerated()), id: \.offset) { index, action in
                let ringed = focused && sub == index + 1
                Text(action.label).font(.system(size: 24)).foregroundStyle(C.text).fixedSize()
                    .padding(.horizontal, 18).padding(.vertical, 8)
                    .background(C.button, in: Capsule())
                    .overlay(Capsule().stroke(ringed ? .white : .clear, lineWidth: 3))
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 14)
        .frame(maxWidth: .infinity, minHeight: 66)
        .background(focused ? C.hover : row.current ? C.hover.opacity(0.4) : .clear, in: RoundedRectangle(cornerRadius: 14))
        .overlay(RoundedRectangle(cornerRadius: 14).stroke(focused && sub == 0 ? .white : .clear, lineWidth: 3))
    }
}

/// The lines follow the song: the current synced one is bright and larger and sits a little below the top.
struct TVLyricsBody: View {
    let lyrics: TVLyricsState
    let current: Int?

    var body: some View {
        switch lyrics {
        case .loading(let note): message(note ?? Lyrics.looking)
        case .none: message(Lyrics.none)
        case .failed: message(Lyrics.notLoaded)
        case .ready(let words):
            VStack(alignment: .leading, spacing: 16) {
                Text(words.chip).font(.system(size: 24, weight: .bold)).foregroundStyle(.white)
                    .padding(.horizontal, 16).padding(.vertical, 4)
                    .background(C.accent, in: Capsule())
                ScrollViewReader { scroll in
                    ScrollView {
                        VStack(alignment: .leading, spacing: 14) {
                            ForEach(Array(words.lines.enumerated()), id: \.offset) { index, line in
                                let now = index == current
                                Text(line.text.isEmpty ? "♪" : line.text)
                                    .font(.system(size: now ? 32 : 28, weight: now ? .bold : .regular))
                                    .foregroundStyle(now ? C.text : C.muted)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .id(index)
                            }
                        }
                    }
                    .onChange(of: current) { _, index in
                        if let index { withAnimation { scroll.scrollTo(index, anchor: UnitPoint(x: 0, y: 0.25)) } }
                    }
                }
            }
            .padding(.horizontal, 36)
            .padding(.vertical, 20)
        }
    }

    private func message(_ text: String) -> some View {
        Text(text).font(.system(size: 26)).foregroundStyle(C.muted).multilineTextAlignment(.center).padding(36)
    }
}
