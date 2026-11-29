import Combine
import Foundation

// The Find another bottom sheet on iPhone and iPad (contract "Find another"; the Android phone app's
// `FindAnotherModel.kt`, `FindAnotherSheet.kt` and `FindAnotherLanguages.kt`): asks for the list, reads a result when it
// is tapped (never twice in one window) and uses one. No views: the app draws what this publishes.

/// The three Engine calls the sheet makes for one item, as a protocol so it can be tested without a network.
public protocol FindAnotherServing: Sendable {
    func alternatives(language: String?) async throws -> TextTrackAlternativesResponse
    func preview(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackAlternativePreviewResponse
    func choose(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackChoiceResponse
}

/// The real calls, through the paired client.
public struct FindAnotherEngine: FindAnotherServing {
    private let api: TuvimaAPIClient
    private let assetID: UUID
    private let kind: TextTrackKind

    public init(api: TuvimaAPIClient, assetID: UUID, kind: TextTrackKind) {
        self.api = api
        self.assetID = assetID
        self.kind = kind
    }

    public func alternatives(language: String?) async throws -> TextTrackAlternativesResponse {
        try await api.textTrackAlternatives(assetID: assetID, kind: kind, language: language)
    }

    public func preview(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackAlternativePreviewResponse {
        try await api.previewTextTrackAlternative(
            assetID: assetID, kind: kind, provider: item.provider, sourceID: item.sourceId, language: language
        )
    }

    public func choose(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackChoiceResponse {
        try await api.chooseTextTrackAlternative(
            assetID: assetID,
            ChooseTextTrackAlternativeRequest(kind: kind, provider: item.provider, sourceId: item.sourceId, language: language)
        )
    }
}

public enum FindAnotherPhase: Equatable, Sendable {
    case loading, rows
    /// One plain sentence in place of the list.
    case problem(String)
}

/// What a row shows under its checks.
public enum FindAnotherPane: Equatable, Sendable {
    case none
    case note(String)
    case lines([FindAnotherLine])
}

public enum FindAnotherSheetRules {
    /// The most lines a row shows.
    public static let fullWordsLines = 20

    /// The entry rows are drawn only when the sources check says Ready and the item is not a downloaded copy (a
    /// download has none of the Engine's files to swap).
    public static func entryVisible(_ sources: TextTrackSourcesResponse?, playingDownloadedCopy: Bool) -> Bool {
        sources?.isReady == true && !playingDownloadedCopy
    }

    /// A row with words shows them; "Reading…" and a failed read show on their own row; the prompt to read shows only
    /// on the selected row.
    public static func pane(
        _ item: TextTrackAlternative, kind: TextTrackKind, selected: Bool, reading: Bool, problem: String?
    ) -> FindAnotherPane {
        let lines = FindAnotherWording.lines(item, timed: kind == .subtitles || item.isTimed)
        if !lines.isEmpty { return .lines(Array(lines.prefix(fullWordsLines))) }
        if reading { return .note(FindAnotherWording.readingText) }
        if let problem { return .note(problem) }
        return selected ? .note(FindAnotherWording.notReadYet) : .none
    }

    /// Statuses whose sentence is about something a different language cannot fix.
    private static let noLanguageStatuses: Set<String> = [
        "NoSourceOn", "SourceKeyRequired", "Blocked", "NotAllowed", "IdentityUnverified", "Unsupported", "AssetMissing",
    ]

    /// Lyrics are searched in the song's own language: no Language button.
    public static func offersLanguage(_ kind: TextTrackKind, problemStatus: String?) -> Bool {
        kind == .subtitles && !(problemStatus.map(noLanguageStatuses.contains) ?? false)
    }

    /// Which subtitle track to switch on after Use this: the file just chosen when its address names it, else the
    /// profile's language, else the default, else the first that can be shown.
    public static func chosenSubtitle(
        _ tracks: [PlayerSubtitleTrack], trackID: UUID?, language: String?
    ) -> Int? {
        let usable = tracks.indices.filter { tracks[$0].deliveryUrl != nil }
        if let id = trackID?.uuidString.lowercased(),
           let match = usable.first(where: { tracks[$0].deliveryUrl?.lowercased().contains(id) == true }) {
            return match
        }
        return usable.first { TrackLanguage.matches(tracks[$0].language, language) && tracks[$0].isForced != true }
            ?? usable.first { TrackLanguage.matches(tracks[$0].language, language) }
            ?? usable.first { tracks[$0].isDefault == true }
            ?? usable.first
    }
}

/// The short list the Language button opens: the profile's own languages first, then the languages of the item's tracks,
/// then a few common ones. Names are English names; the Engine accepts a name or a code.
public enum FindAnotherLanguages {
    public static let maximumChoices = 10

    private static let common = [
        "English", "Spanish", "French", "German", "Italian", "Portuguese", "Japanese", "Korean", "Chinese", "Dutch",
    ]

    private static let names: [String: String] = {
        let list = "English:en,eng Spanish:es,spa French:fr,fra,fre German:de,deu,ger Italian:it,ita Portuguese:pt,por "
            + "Japanese:ja,jpn Korean:ko,kor Chinese:zh,zho,chi Dutch:nl,nld,dut Russian:ru,rus Arabic:ar,ara Hindi:hi,hin "
            + "Swedish:sv,swe Polish:pl,pol Turkish:tr,tur Hebrew:he,heb Greek:el,ell,gre Danish:da,dan Finnish:fi,fin "
            + "Norwegian:no,nor Czech:cs,ces,cze Ukrainian:uk,ukr Thai:th,tha Vietnamese:vi,vie Indonesian:id,ind "
            + "Hungarian:hu,hun Romanian:ro,ron,rum"
        var map: [String: String] = [:]
        for entry in list.split(separator: " ") {
            let parts = entry.split(separator: ":")
            let name = String(parts[0])
            map[name.lowercased()] = name
            for code in parts[1].split(separator: ",") { map[String(code)] = name }
        }
        return map
    }()

    /// The English name for a language code or name ("eng" gives "English"); an unknown value comes back as given.
    public static func name(for code: String?) -> String {
        let value = code?.trimmingCharacters(in: .whitespaces) ?? ""
        if value.isEmpty || value.lowercased() == "und" { return "Unknown" }
        let base = value.split(whereSeparator: { "-_ ".contains($0) }).first.map { $0.lowercased() } ?? ""
        return names[base] ?? value
    }

    public static func choices(preferred: String?, others: [String?] = []) -> [String] {
        var seen = Set<String>()
        var result: [String] = []
        for value in [preferred] + others + common.map(Optional.some) {
            guard let value, !value.trimmingCharacters(in: .whitespaces).isEmpty, value.lowercased() != "und" else { continue }
            let label = name(for: value)
            if seen.insert(label.lowercased()).inserted { result.append(label) }
        }
        return Array(result.prefix(maximumChoices))
    }

    /// The language the first search uses: the profile's subtitle language, else English.
    public static func initial(preferred: String?) -> String {
        let named = name(for: preferred)
        return named == "Unknown" ? "English" : named
    }
}

/// One Find another window.
@MainActor
public final class FindAnotherModel: ObservableObject {
    public let kind: TextTrackKind
    public let languageChoices: [String]

    @Published public private(set) var phase = FindAnotherPhase.loading
    /// The language being searched (subtitles).
    @Published public private(set) var language: String
    /// The results in the Engine's order; the first is the best match. A row read on request gains its words in place.
    @Published public private(set) var items: [TextTrackAlternative] = []
    /// The selected row, which Use this applies (the best match until another is tapped).
    @Published public private(set) var selected = 0
    @Published public private(set) var reading: Set<String> = []
    /// Rows whose read failed, with the sentence to show; they can still be used.
    @Published public private(set) var readProblems: [String: String] = [:]
    @Published public private(set) var isApplying = false
    /// Why Use this did not work.
    @Published public private(set) var applyProblem: String?
    @Published public private(set) var offersLanguage: Bool
    /// True once a choice was accepted: the sheet closes.
    @Published public private(set) var isDone = false

    private let service: any FindAnotherServing
    private let isEpisode: Bool
    private let onApplied: (TextTrackChoiceResponse, String?) -> Void
    private var generation = 0
    private lazy var reads = FindAnotherReadingRule(scheduler: MainQueueDwellScheduler()) { [weak self] key in
        MainActor.assumeIsolated { self?.read(key) }
    }

    /// - Parameter onApplied: the Engine accepted the choice; the host closes the sheet and shows the new track. The
    ///   second value is the language searched (nil for lyrics).
    public init(
        service: any FindAnotherServing,
        kind: TextTrackKind,
        language: String = "",
        languageChoices: [String] = [],
        isEpisode: Bool = false,
        onApplied: @escaping (TextTrackChoiceResponse, String?) -> Void
    ) {
        self.service = service
        self.kind = kind
        self.language = language
        self.languageChoices = languageChoices
        self.isEpisode = isEpisode
        self.onApplied = onApplied
        offersLanguage = FindAnotherSheetRules.offersLanguage(kind, problemStatus: nil)
    }

    /// The language sent with each call.
    private var sentLanguage: String? { kind == .lyrics ? nil : language }

    /// Searches in the current language.
    public func search() async {
        generation += 1
        let wanted = generation
        reads.close()
        phase = .loading
        items = []
        selected = 0
        reading = []
        readProblems = [:]
        applyProblem = nil
        offersLanguage = FindAnotherSheetRules.offersLanguage(kind, problemStatus: nil)
        let answer = try? await service.alternatives(language: sentLanguage)
        guard wanted == generation else { return }
        let failed = TextTrackAlternativesResponse(assetId: UUID(), kind: kind.rawValue, status: "Failed")
        let response = answer ?? failed
        if let sentence = FindAnotherWording.problemSentence(
            for: response, kind: kind, languageName: kind == .lyrics ? nil : language, isEpisode: isEpisode
        ) {
            phase = .problem(sentence)
            offersLanguage = FindAnotherSheetRules.offersLanguage(kind, problemStatus: response.status)
            return
        }
        items = response.items
        phase = .rows
        // The best match is read as soon as the list opens.
        reads.listOpened(
            bestMatchKey: items.first?.key,
            alreadyRead: items.filter { !$0.previewLines.isEmpty }.map(\.key)
        )
    }

    public func choose(language chosen: String) async {
        guard !isApplying, kind == .subtitles else { return }
        language = chosen
        await search()
    }

    /// A tap on a row: it becomes the selected one and is read at once when it has not been read.
    public func tap(_ index: Int) {
        guard !isApplying, phase == .rows, items.indices.contains(index) else { return }
        selected = index
        applyProblem = nil
        reads.readNow(items[index].key)
    }

    /// A television: focus rests on a row, which becomes the selected one and is read only after one second there, once
    /// per window.
    public func focus(_ index: Int) {
        guard !isApplying, phase == .rows, items.indices.contains(index) else { return }
        selected = index
        applyProblem = nil
        reads.focusChanged(to: items[index].key)
    }

    /// A television: focus left the list, so a waiting read is called off.
    public func leaveList() { reads.focusChanged(to: nil) }

    /// Use this: applies the selected row.
    public func useSelected() async {
        guard !isApplying, phase == .rows, items.indices.contains(selected) else { return }
        let wanted = generation
        let searched = sentLanguage
        let item = items[selected]
        isApplying = true
        applyProblem = nil
        let result = try? await service.choose(item, language: searched)
        guard wanted == generation else { return }
        if let result, result.isUpdated {
            isDone = true
            onApplied(result, searched)
        } else {
            isApplying = false
            applyProblem = result.map(FindAnotherWording.choiceProblemSentence) ?? FindAnotherWording.couldNotUseText
        }
    }

    /// The sheet closed: nothing more is read, and answers still on their way are ignored (a choice being applied is
    /// still carried through).
    public func close() {
        reads.close()
        if !isApplying { generation += 1 }
    }

    private func read(_ key: String) {
        guard let item = items.first(where: { $0.key == key }) else { return }
        let wanted = generation
        let searched = sentLanguage
        reading.insert(key)
        Task {
            let answer = try? await service.preview(item, language: searched)
            guard wanted == generation else { return }
            reading.remove(key)
            if let answer, answer.status == "Found", let words = answer.item,
               let index = items.firstIndex(where: { $0.key == key }) {
                items[index] = words.keeping(current: items[index].isCurrent)
                if words.previewLines.isEmpty { readProblems[key] = FindAnotherWording.couldNotReadText }
            } else {
                readProblems[key] = FindAnotherWording.previewProblemSentence(status: answer?.status ?? "")
            }
        }
    }
}

extension TextTrackAlternative {
    /// This result, still marked "In use" when the list said so.
    func keeping(current: Bool) -> TextTrackAlternative {
        TextTrackAlternative(
            provider: provider, providerName: providerName, sourceId: sourceId, language: language, isTimed: isTimed,
            confidence: confidence, durationMatchScore: durationMatchScore, isHearingImpaired: isHearingImpaired,
            releaseName: releaseName, preview: preview, isCurrent: isCurrent || current, title: title, artist: artist,
            album: album, lengthSeconds: lengthSeconds, itemLengthSeconds: itemLengthSeconds, previewLines: previewLines,
            endsAtSeconds: endsAtSeconds, lengthCheck: lengthCheck, lengthDifferenceSeconds: lengthDifferenceSeconds
        )
    }
}
