import SwiftUI
import TuvimaCore

/// What an entry row opens: one Find another window and the item it is about.
struct FindAnotherRequest: Identifiable {
    let id = UUID()
    let assetID: UUID
    /// The item's name in the header (subtitles).
    let itemName: String?
    let model: FindAnotherModel
}

/// The Find another bottom sheet (contract "Find another"; the Android phone app's `FindAnotherSheet.kt`): a header with
/// the Language button, one row per result with its checks and words, and Cancel and Use this pinned at the bottom. It
/// only draws: what a tap does lives in `FindAnotherModel`.
struct FindAnotherSheetView: View {
    let itemName: String?
    @ObservedObject var model: FindAnotherModel
    @Environment(\.dismiss) private var dismiss
    @State private var languagesOpen = false

    var body: some View {
        VStack(spacing: 0) {
            header
            content.frame(maxWidth: .infinity, maxHeight: .infinity)
            footer
        }
        .foregroundStyle(TuvimaTokens.textPrimary)
        .presentationDetents([.large])
        .presentationDragIndicator(.visible)
        .presentationBackground(TuvimaTokens.bgSurface)
        .interactiveDismissDisabled(model.isApplying)
        .task { await model.search() }
        .onChange(of: model.isDone) { _, done in if done { dismiss() } }
        .onDisappear { model.close() }
    }

    private var header: some View {
        HStack(spacing: TuvimaTokens.space3) {
            VStack(alignment: .leading, spacing: 2) {
                if let itemName, !itemName.isEmpty {
                    Text(itemName).font(.caption).foregroundStyle(TuvimaTokens.textMuted).lineLimit(1)
                }
                Text(FindAnotherWording.sheetTitle(model.kind)).font(.title2.bold()).accessibilityAddTraits(.isHeader)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if model.offersLanguage {
                Button(languagesOpen ? FindAnotherWording.backToList : "Language: \(model.language)") {
                    languagesOpen.toggle()
                }
                .buttonStyle(.bordered)
                .frame(minHeight: TuvimaTokens.tapTarget)
                .disabled(model.isApplying)
            }
        }
        .padding(.horizontal, TuvimaTokens.space4)
        .padding(.top, TuvimaTokens.space5)
        .padding(.bottom, TuvimaTokens.space2)
    }

    @ViewBuilder
    private var content: some View {
        if languagesOpen {
            List {
                ForEach(model.languageChoices, id: \.self) { name in
                    CheckRow(title: name, checked: name.caseInsensitiveCompare(model.language) == .orderedSame) {
                        languagesOpen = false
                        Task { await model.choose(language: name) }
                    }
                }
            }
            .scrollContentBackground(.hidden)
        } else {
            switch model.phase {
            case .loading:
                centered(FindAnotherWording.loadingText(model.kind))
            case .problem(let sentence):
                centered(sentence)
            case .rows:
                ScrollView {
                    LazyVStack(spacing: TuvimaTokens.space2) {
                        ForEach(Array(model.items.enumerated()), id: \.element.key) { index, item in
                            row(index, item)
                        }
                    }
                    .padding(.horizontal, TuvimaTokens.space4)
                    .padding(.vertical, TuvimaTokens.space2)
                }
            }
        }
    }

    private func centered(_ words: String) -> some View {
        Text(words).multilineTextAlignment(.center).padding(TuvimaTokens.space6)
    }

    private func row(_ index: Int, _ item: TextTrackAlternative) -> some View {
        let selected = index == model.selected
        let mixed = Set(model.items.map { $0.language.lowercased() }).count > 1
        let lyrics = model.kind == .lyrics
        let title = lyrics ? FindAnotherWording.lyricsTitle(item) : FindAnotherWording.subtitleTitle(item)
        let detail = lyrics
            ? FindAnotherWording.lyricsDetail(item)
            : FindAnotherWording.subtitleDetail(
                item, showLanguage: mixed, languageName: FindAnotherLanguages.name(for: item.language)
            )
        let checks = lyrics ? FindAnotherWording.lyricsChecks(item) : FindAnotherWording.subtitleChecks(item)
        return Button { model.tap(index) } label: {
            VStack(alignment: .leading, spacing: TuvimaTokens.space1) {
                HStack(alignment: .top, spacing: TuvimaTokens.space2) {
                    // Long release names wrap; nothing is cut off.
                    VStack(alignment: .leading, spacing: 2) {
                        Text(title).font(.body.bold())
                        if let detail { Text(detail).font(.footnote).foregroundStyle(TuvimaTokens.textMuted) }
                        ForEach(Array(checks.enumerated()), id: \.offset) { _, check in
                            Text(check.text).font(.footnote).foregroundStyle(color(check.tone))
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    VStack(alignment: .trailing, spacing: TuvimaTokens.space1) {
                        if index == 0 { chip(FindAnotherWording.bestMatchChip) }
                        if item.isCurrent { chip(FindAnotherWording.inUseChip) }
                    }
                }
                pane(FindAnotherSheetRules.pane(
                    item, kind: model.kind, selected: selected,
                    reading: model.reading.contains(item.key), problem: model.readProblems[item.key]
                ))
            }
            .multilineTextAlignment(.leading)
            .padding(TuvimaTokens.space3)
            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget, alignment: .leading)
            .background(TuvimaTokens.bgSurfaceElevated, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
            .overlay(
                RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl)
                    .stroke(selected ? TuvimaTokens.accentPrimary : .clear, lineWidth: 2)
            )
        }
        .buttonStyle(.plain)
        .disabled(model.isApplying)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    @ViewBuilder
    private func pane(_ pane: FindAnotherPane) -> some View {
        switch pane {
        case .none:
            EmptyView()
        case .note(let words):
            Text(words).font(.footnote).foregroundStyle(TuvimaTokens.textMuted)
        case .lines(let lines):
            VStack(alignment: .leading, spacing: TuvimaTokens.space1) {
                ForEach(Array(lines.enumerated()), id: \.offset) { _, line in
                    HStack(alignment: .firstTextBaseline, spacing: TuvimaTokens.space2) {
                        if let time = line.time {
                            Text(time).font(.footnote.monospacedDigit()).foregroundStyle(TuvimaTokens.accentPrimaryHover)
                        }
                        Text(line.text).font(.subheadline)
                    }
                }
            }
            .padding(.top, TuvimaTokens.space1)
        }
    }

    private func chip(_ words: String) -> some View {
        Text(words)
            .font(.caption.bold())
            .foregroundStyle(TuvimaTokens.textOnAccent)
            .padding(.horizontal, 10)
            .padding(.vertical, 3)
            .background(TuvimaTokens.accentPrimary, in: Capsule())
    }

    private func color(_ tone: FindAnotherTone) -> Color {
        switch tone {
        case .ok: Color(red: 0.435, green: 0.816, blue: 0.549)
        case .warn: Color(red: 0.949, green: 0.722, blue: 0.294)
        case .bad: Color(red: 1.0, green: 0.420, blue: 0.420)
        case .neutral: TuvimaTokens.textMuted
        }
    }

    private var footer: some View {
        VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
            if model.isApplying {
                Text(FindAnotherWording.updating).font(.footnote).foregroundStyle(TuvimaTokens.textMuted)
            } else if let problem = model.applyProblem {
                Text(problem).font(.footnote).foregroundStyle(color(.warn))
            }
            HStack(spacing: TuvimaTokens.space3) {
                Button { dismiss() } label: {
                    Text(FindAnotherWording.cancel).frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
                }
                .buttonStyle(.bordered)
                .disabled(model.isApplying)
                if model.phase == .rows {
                    Button { Task { await model.useSelected() } } label: {
                        Text(FindAnotherWording.useThis).frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(model.isApplying)
                }
            }
        }
        .padding(.horizontal, TuvimaTokens.space4)
        .padding(.vertical, TuvimaTokens.space2)
        .background(TuvimaTokens.bgSurface)
    }
}
