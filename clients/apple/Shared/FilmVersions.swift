import Foundation

// The smaller copies of a film (spec mobile-versions-of-films) as the phone's Download sheet shows them. The Engine sends codes and
// numbers (`GET /films/{workId}/versions`, snake_case, decoded with `.convertFromSnakeCase`); the sentences are made here, with the same
// words as the Dashboard's "..." menu row and the Android app's FilmVersionWords, so a state reads the same on every phone (acceptance A6).
// Nothing here touches the network, the disk or UIKit, so every rule is checked by plain unit tests.

/// One version of a film: `label` is "mobile" or "high"; `state` is "waiting", "preparing", "ready", "failed" or "removed".
public struct FilmVersion: Decodable, Equatable, Sendable {
    public var id: String
    public var label: String
    public var state: String
    public var sizeBytes: Int64
    public var progressPct: Int
    /// What the copy holds, in the Engine's words: picture, sound and subtitles. Any may be missing until the copy is made.
    public var picture: String?
    public var audio: String?
    public var subtitles: String?
    public var audioLanguage: String?
    public var lastUsedAt: Date?
    public var keepForGood: Bool
    public var removedOnPurpose: Bool
    public var lastError: String?
}

extension FilmVersion {
    private enum CodingKeys: String, CodingKey {
        case id, label, state, sizeBytes, progressPct, picture, audio, subtitles, audioLanguage
        case lastUsedAt, keepForGood, removedOnPurpose, lastError
    }

    /// Reads one version; a missing value becomes its empty form, so a quiet Engine never fails the sheet.
    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decodeIfPresent(String.self, forKey: .id) ?? ""
        label = try values.decodeIfPresent(String.self, forKey: .label) ?? FilmVersionWords.labelMobile
        state = try values.decodeIfPresent(String.self, forKey: .state) ?? FilmVersionWords.stateWaiting
        sizeBytes = try values.decodeIfPresent(Int64.self, forKey: .sizeBytes) ?? 0
        progressPct = try values.decodeIfPresent(Int.self, forKey: .progressPct) ?? 0
        picture = try values.decodeIfPresent(String.self, forKey: .picture)
        audio = try values.decodeIfPresent(String.self, forKey: .audio)
        subtitles = try values.decodeIfPresent(String.self, forKey: .subtitles)
        audioLanguage = try values.decodeIfPresent(String.self, forKey: .audioLanguage)
        let lastUsed = try values.decodeIfPresent(String.self, forKey: .lastUsedAt)
        lastUsedAt = OfflineLogic.parseIso(lastUsed)
        keepForGood = try values.decodeIfPresent(Bool.self, forKey: .keepForGood) ?? false
        removedOnPurpose = try values.decodeIfPresent(Bool.self, forKey: .removedOnPurpose) ?? false
        lastError = try values.decodeIfPresent(String.self, forKey: .lastError)
    }
}

/// A film's versions, Mobile first. `readOnlyReason` is set when none is made because of where the film lives ("folder is read-only").
public struct FilmVersions: Decodable, Equatable, Sendable {
    public var workId: UUID?
    public var assetId: UUID?
    public var versions: [FilmVersion]
    public var readOnlyReason: String?

    public init(workId: UUID?, assetId: UUID?, versions: [FilmVersion], readOnlyReason: String?) {
        self.workId = workId
        self.assetId = assetId
        self.versions = versions
        self.readOnlyReason = readOnlyReason
    }
}

/// What the Engine knows about the queue as a whole, which a film's own answer does not carry. Each part is optional: without it the
/// sheet words the state from the film's own versions alone.
public struct FilmQueueNotes: Equatable, Sendable {
    public var paused: Bool
    public var storageFull: Bool
    /// True while this computer's speed is being measured ("Checking this computer").
    public var measuring: Bool
    /// About how many minutes the film still needs while it is being prepared.
    public var estimateMinutes: Int?

    public init(paused: Bool = false, storageFull: Bool = false, measuring: Bool = false, estimateMinutes: Int? = nil) {
        self.paused = paused
        self.storageFull = storageFull
        self.measuring = measuring
        self.estimateMinutes = estimateMinutes
    }
}

/// One line of the version list the sheet shows when a film has more than one version.
public struct FilmVersionRow: Equatable, Identifiable, Sendable {
    public var id: String { label }
    public let label: String
    public let name: String
    public let detail: String
}

/// What the film page's Download sheet draws.
public struct FilmDownloadSheet: Equatable, Sendable {
    /// "Ready to download · 0.7 GB", "Preparing · about 40 minutes", "Queued for tonight" and the other states; empty when nothing is known.
    public let stateText: String
    /// What the copy holds ("One English stereo track · subtitles"); nil when the Engine has not said yet.
    public let holdsText: String?
    /// The versions that exist with their sizes; empty unless the film has more than one.
    public let versions: [FilmVersionRow]
}

public enum FilmVersionWords {
    public static let labelMobile = "mobile"
    public static let labelHigh = "high"

    public static let stateWaiting = "waiting"
    public static let statePreparing = "preparing"
    public static let stateReady = "ready"
    public static let stateFailed = "failed"
    public static let stateRemoved = "removed"

    private static let gigabyte = 1_073_741_824.0

    /// True for a film's own page (not an episode): the one place the Download sheet and its versions apply. Episodes, music and
    /// audiobooks download as before.
    public static func isFilmEntity(_ entityType: String) -> Bool {
        let type = entityType.lowercased()
        return type.contains("movie") && !type.contains("episode")
    }

    public static func mobile(_ film: FilmVersions) -> FilmVersion? {
        film.versions.first { $0.label.lowercased() == labelMobile }
    }

    /// The versions that exist: a removed one is not listed.
    public static func existing(_ film: FilmVersions) -> [FilmVersion] {
        film.versions.filter { $0.state != stateRemoved }
    }

    /// A copy's size as the Dashboard writes it: "0.7 GB" (one decimal from about 100 MB up), smaller sizes in MB or KB; nil when there is none.
    public static func sizeText(_ bytes: Int64) -> String? {
        if bytes <= 0 { return nil }
        if Double(bytes) >= gigabyte / 10 { return String(format: "%.1f GB", Double(bytes) / gigabyte) }
        return OfflineLogic.formatBytes(bytes)
    }

    /// "about 40 minutes" or "about 3 hours"; nil when the Engine gave no estimate.
    public static func estimateText(_ minutes: Int?) -> String? {
        guard let minutes, minutes > 0 else { return nil }
        if minutes < 90 { return "about \(minutes) minutes" }
        return "about \(Int((Double(minutes) / 60.0).rounded())) hours"
    }

    /// The state line of a film's Mobile version, in the Dashboard's words; empty when the film's versions are not known.
    public static func stateText(_ film: FilmVersions?, notes: FilmQueueNotes = FilmQueueNotes()) -> String {
        guard let film else { return "" }
        if let reason = film.readOnlyReason, !reason.trimmingCharacters(in: .whitespaces).isEmpty {
            return "Not available \u{00B7} \(reason)"
        }
        guard let copy = mobile(film) else { return "Not made yet" }
        switch copy.state {
        case stateReady:
            if let size = sizeText(copy.sizeBytes) { return "Ready to download \u{00B7} \(size)" }
            return "Ready to download"
        case statePreparing:
            return "Preparing \u{00B7} " + (estimateText(notes.estimateMinutes) ?? "\(min(max(copy.progressPct, 0), 100))%")
        case stateFailed:
            return "Trying again"
        case stateRemoved:
            return "Removed"
        default:
            if notes.paused { return "Paused" }
            if notes.storageFull { return "Not enough space" }
            if notes.measuring { return "Checking this computer" }
            return "Queued for tonight"
        }
    }

    /// What one version holds, joined as "One English stereo track · subtitles"; nil when the Engine named nothing.
    public static func holdsText(_ version: FilmVersion?) -> String? {
        let parts = [version?.picture, version?.audio, version?.subtitles]
            .compactMap { $0?.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        return parts.isEmpty ? nil : parts.joined(separator: " \u{00B7} ")
    }

    /// The chip beside a version in the list: the size once ready, otherwise where it stands.
    private static func versionDetail(_ version: FilmVersion) -> String {
        switch version.state {
        case stateReady: return sizeText(version.sizeBytes) ?? "Ready"
        case statePreparing: return "Preparing \u{00B7} \(min(max(version.progressPct, 0), 100))%"
        case stateFailed: return "Trying again"
        default: return "Queued"
        }
    }

    public static func name(for label: String) -> String {
        label.lowercased() == labelHigh ? "High" : "Mobile"
    }

    /// The profile key a download of the chosen version asks for. A film has one mobile size; "high" only when that extra version was chosen.
    public static func profileKey(for label: String?) -> String {
        label?.lowercased() == labelHigh ? labelHigh : OfflineLogic.qualityMobile
    }

    public static func sheet(_ film: FilmVersions?, notes: FilmQueueNotes = FilmQueueNotes()) -> FilmDownloadSheet {
        let listed = film.map { existing($0) } ?? []
        return FilmDownloadSheet(
            stateText: stateText(film, notes: notes),
            holdsText: holdsText(film.flatMap { mobile($0) }),
            versions: listed.count > 1
                ? listed.map { FilmVersionRow(label: $0.label.lowercased(), name: name(for: $0.label), detail: versionDetail($0)) }
                : []
        )
    }
}
