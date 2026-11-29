import SwiftUI
import TuvimaCore

private typealias C = TVPlayerColors

/// The Find another window: full screen over the paused video. The item's name, the window's name and one Language
/// button; the results on the left; the focused result's first lines on the right; Use this and Cancel at the foot.
/// Nothing can be typed.
struct TVFindWindow: View {
    let window: TVFindWindowState
    @ObservedObject var model: FindAnotherModel

    private var keys: TVFindKeyState { window.keys }

    /// What VoiceOver says for the focused part.
    @MainActor
    static func spoken(_ window: TVFindWindowState) -> String {
        let model = window.model
        let keys = window.keys
        if keys.languageListOpen, model.languageChoices.indices.contains(keys.languageIndex) {
            return model.languageChoices[keys.languageIndex]
        }
        switch keys.zone {
        case .language: return "Language: \(model.language)"
        case .list:
            guard model.items.indices.contains(keys.row) else { return FindAnotherWording.sheetTitle(window.kind) }
            return title(model.items[keys.row], window.kind)
        case .pane: return model.items.indices.contains(keys.row) ? title(model.items[keys.row], window.kind) : ""
        case .useThis: return FindAnotherWording.useThis
        case .cancel:
            if case .problem(let sentence) = model.phase { return "\(sentence) \(FindAnotherWording.cancel)" }
            return FindAnotherWording.cancel
        }
    }

    private static func title(_ item: TextTrackAlternative, _ kind: TextTrackKind) -> String {
        kind == .lyrics ? FindAnotherWording.lyricsTitle(item) : FindAnotherWording.subtitleTitle(item)
    }

    var body: some View {
        VStack(spacing: 28) {
            header
            Group {
                switch model.phase {
                case .loading: centered(FindAnotherWording.loadingText(window.kind))
                case .problem(let sentence): centered(sentence)
                case .rows:
                    HStack(alignment: .top, spacing: 36) {
                        list.frame(width: 880)
                        pane
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            footer
        }
        .padding(.horizontal, 96)
        .padding(.vertical, 60)
        .frame(width: 1920, height: 1080)
        .background(Color.black.opacity(0.82))
        .overlay(alignment: .topTrailing) {
            if keys.languageListOpen { languages.padding(.trailing, 96).padding(.top, 150) }
        }
        .accessibilityHidden(true)
    }

    private var header: some View {
        HStack {
            VStack(alignment: .leading, spacing: 2) {
                Text(window.itemName).font(.system(size: 40, weight: .bold)).foregroundStyle(C.text).lineLimit(1)
                Text(FindAnotherWording.sheetTitle(window.kind)).font(.system(size: 26)).foregroundStyle(C.secondary)
            }
            Spacer()
            if keys.languageAvailable {
                let focused = keys.zone == .language
                Text("Language: \(model.language) ▾")
                    .font(.system(size: 28, weight: .medium))
                    .foregroundStyle(C.text)
                    .padding(.horizontal, 30)
                    .frame(minHeight: 62)
                    .background(focused ? C.hover : .clear, in: Capsule())
                    .overlay(Capsule().stroke(focused ? .white : C.line, lineWidth: focused ? 3 : 2))
            }
        }
    }

    private var languages: some View {
        VStack(spacing: 6) {
            ForEach(Array(model.languageChoices.enumerated()), id: \.element) { index, name in
                let focused = index == keys.languageIndex
                Text(name)
                    .font(.system(size: 28))
                    .foregroundStyle(C.text)
                    .padding(.horizontal, 20)
                    .frame(maxWidth: .infinity, minHeight: 60, alignment: .leading)
                    .background(focused ? C.hover : .clear, in: RoundedRectangle(cornerRadius: 12))
                    .overlay(RoundedRectangle(cornerRadius: 12).stroke(focused ? .white : .clear, lineWidth: 3))
            }
        }
        .padding(12)
        .frame(width: 360)
        .background(C.shell, in: RoundedRectangle(cornerRadius: 18))
    }

    private var list: some View {
        let mixed = Set(model.items.map { $0.language.lowercased() }).count > 1
        return ScrollViewReader { scroll in
            ScrollView {
                VStack(spacing: 6) {
                    ForEach(Array(model.items.enumerated()), id: \.element.key) { index, item in
                        row(item, index: index, mixed: mixed).id(index)
                    }
                }
                .padding(4)
            }
            .onChange(of: keys.row) { _, row in withAnimation { scroll.scrollTo(row, anchor: .center) } }
        }
    }

    private func row(_ item: TextTrackAlternative, index: Int, mixed: Bool) -> some View {
        let lyrics = window.kind == .lyrics
        let detail = lyrics
            ? FindAnotherWording.lyricsDetail(item)
            : FindAnotherWording.subtitleDetail(item, showLanguage: mixed, languageName: FindAnotherLanguages.name(for: item.language))
        let checks = lyrics ? FindAnotherWording.lyricsChecks(item) : FindAnotherWording.subtitleChecks(item)
        let line = PlayerText.join([detail] + checks.map(\.text))
        let focused = index == keys.row
        return HStack(spacing: 20) {
            VStack(alignment: .leading, spacing: 4) {
                Text(Self.title(item, window.kind)).font(.system(size: 28, weight: .semibold)).foregroundStyle(C.text).lineLimit(2)
                if let line { Text(line).font(.system(size: 24)).foregroundStyle(C.muted).lineLimit(3) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            VStack(alignment: .trailing, spacing: 6) {
                if index == 0 { chip(FindAnotherWording.bestMatchChip) }
                if item.isCurrent { chip(FindAnotherWording.inUseChip) }
            }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 14)
        .frame(minHeight: 66)
        .background(focused ? C.hover : .clear, in: RoundedRectangle(cornerRadius: 14))
        .overlay(RoundedRectangle(cornerRadius: 14).stroke(focused && keys.zone == .list ? .white : .clear, lineWidth: 3))
    }

    private func chip(_ text: String) -> some View {
        Text(text).font(.system(size: 24)).foregroundStyle(C.text).fixedSize()
            .padding(.horizontal, 16).padding(.vertical, 2)
            .background(C.accent.opacity(0.3), in: Capsule())
    }

    /// Titled with the focused row's name: its first lines and when each appears.
    private var pane: some View {
        VStack(alignment: .leading, spacing: 16) {
            if model.items.indices.contains(keys.row) {
                let item = model.items[keys.row]
                Text(Self.title(item, window.kind)).font(.system(size: 30, weight: .bold)).foregroundStyle(C.text).lineLimit(2)
                switch FindAnotherSheetRules.pane(
                    item, kind: window.kind, selected: true, reading: model.reading.contains(item.key),
                    problem: model.readProblems[item.key]
                ) {
                case .none: EmptyView()
                case .note(let note): Text(note).font(.system(size: 26)).foregroundStyle(C.muted)
                case .lines(let lines): words(lines)
                }
            }
        }
        .padding(28)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(TuvimaTokens.bgSurface, in: RoundedRectangle(cornerRadius: 18))
        .overlay(RoundedRectangle(cornerRadius: 18).stroke(keys.zone == .pane ? .white : C.line, lineWidth: keys.zone == .pane ? 3 : 1))
    }

    private func words(_ lines: [FindAnotherLine]) -> some View {
        ScrollViewReader { scroll in
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    ForEach(Array(lines.enumerated()), id: \.offset) { index, line in
                        HStack(alignment: .top, spacing: 16) {
                            if let time = line.time { Text(time).foregroundStyle(C.muted).monospacedDigit() }
                            Text(line.text).foregroundStyle(C.secondary)
                        }
                        .font(.system(size: 26))
                        .id(index)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .onChange(of: window.paneLine) { _, line in withAnimation { scroll.scrollTo(line, anchor: .top) } }
        }
    }

    private func centered(_ text: String) -> some View {
        Text(text).font(.system(size: 30)).foregroundStyle(C.text).multilineTextAlignment(.center)
            .frame(maxWidth: 1200)
    }

    private var footer: some View {
        HStack(spacing: 24) {
            if let note = model.isApplying ? FindAnotherWording.updating : model.applyProblem {
                Text(note).font(.system(size: 26)).foregroundStyle(C.secondary)
            }
            Spacer()
            if model.phase == .rows {
                button(FindAnotherWording.useThis, focused: keys.zone == .useThis, primary: true)
                    .opacity(model.isApplying ? 0.35 : 1)
            }
            button(FindAnotherWording.cancel, focused: keys.zone == .cancel, primary: false)
        }
    }

    private func button(_ label: String, focused: Bool, primary: Bool) -> some View {
        Text(label)
            .font(.system(size: 28))
            .foregroundStyle(C.text)
            .padding(.horizontal, 54)
            .padding(.vertical, 16)
            .background(primary ? C.accent : TuvimaTokens.bgSurfaceElevated, in: Capsule())
            .overlay(Capsule().stroke(focused ? .white : .clear, lineWidth: 3))
            .overlay(Capsule().stroke(focused ? C.glow : .clear, lineWidth: 6).padding(-4))
    }
}
