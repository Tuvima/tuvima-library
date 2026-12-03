import Foundation

// The smaller copies of a film (spec mobile-versions-of-films) as the phone's Download sheet shows them. The Engine sends codes and
// numbers (`GET /films/{workId}/versions`, snake_case, decoded with `.convertFromSnakeCase`; a route of the Dashboard's own, outside
// `/api/v1`); the sentences are made here from each version's `queue_state` and `estimate_minutes`, with the same words as the Dashboard's
// "..." menu row and the Android app's FilmVersionWords, so a state reads the same on every phone (acceptance A6). Only the Mobile version is
// ever downloaded to a device; High is shown, never downloaded. Nothing here touches the network, the disk or UIKit, so every rule is checked
// by plain unit tests.

/// One version of a film: `label` is "mobile" or "high"; `state` is "waiting", "preparing", "ready", "failed" or "removed". `queueState`
/// says why a version that is not finished is where it is ("queued_for_tonight", "preparing", "paused", "not_enough_space",
/// "checking_computer", "trying_again", "read_only_folder" or "ready"); it is nil for a failed or removed one. `estimateMinutes` is about
/// how long making it still takes.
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
    public var queueState: String?
    public var estimateMinutes: Int?
}

extension FilmVersion {
    private enum CodingKeys: String, CodingKey {
        case id, label, state, sizeBytes, progressPct, picture, audio, subtitles, audioLanguage
        case lastUsedAt, keepForGood, removedOnPurpose, lastError, queueState, estimateMinutes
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
        queueState = try values.decodeIfPresent(String.self, forKey: .queueState)
        estimateMinutes = try values.decodeIfPresent(Int.self, forKey: .estimateMinutes)
    }
}

/// A film's versions, Mobile first. `readOnlyReason` is set when none is made because of where the film lives ("folder is read-only"). The
/// `high...` parts describe the extra High version the Engine may make on the computer; the phone only reads them.
public struct FilmVersions: Decodable, Equatable, Sendable {
    public var workId: UUID?
    public var assetId: UUID?
    public var versions: [FilmVersion]
    public var readOnlyReason: String?
    public var highAddsNothing: Bool
    public var highAddsNothingReason: String?
    public var highSizeEstimateBytes: Int64?
    public var highTimeEstimateMinutes: Int?

    public init(
        workId: UUID?,
        assetId: UUID?,
        versions: [FilmVersion],
        readOnlyReason: String?,
        highAddsNothing: Bool = false,
        highAddsNothingReason: String? = nil,
        highSizeEstimateBytes: Int64? = nil,
        highTimeEstimateMinutes: Int? = nil
    ) {
        self.workId = workId
        self.assetId = assetId
        self.versions = versions
        self.readOnlyReason = readOnlyReason
        self.highAddsNothing = highAddsNothing
        self.highAddsNothingReason = highAddsNothingReason
        self.highSizeEstimateBytes = highSizeEstimateBytes
        self.highTimeEstimateMinutes = highTimeEstimateMinutes
    }
}

extension FilmVersions {
    private enum CodingKeys: String, CodingKey {
        case workId, assetId, versions, readOnlyReason
        case highAddsNothing, highAddsNothingReason, highSizeEstimateBytes, highTimeEstimateMinutes
    }

    /// Reads a film's versions; a missing value becomes its empty form, so a quiet Engine never fails the sheet.
    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        workId = try values.decodeIfPresent(UUID.self, forKey: .workId)
        assetId = try values.decodeIfPresent(UUID.self, forKey: .assetId)
        versions = try values.decodeIfPresent([FilmVersion].self, forKey: .versions) ?? []
        readOnlyReason = try values.decodeIfPresent(String.self, forKey: .readOnlyReason)
        highAddsNothing = try values.decodeIfPresent(Bool.self, forKey: .highAddsNothing) ?? false
        highAddsNothingReason = try values.decodeIfPresent(String.self, forKey: .highAddsNothingReason)
        highSizeEstimateBytes = try values.decodeIfPresent(Int64.self, forKey: .highSizeEstimateBytes)
        highTimeEstimateMinutes = try values.decodeIfPresent(Int.self, forKey: .highTimeEstimateMinutes)
    }
}

/// One line of the version list the sheet shows when a film has more than one version. Information only: only Mobile is downloaded.
public struct FilmVersionRow: Equatable, Identifiable, Sendable {
    public var id: String { label }
    public let label: String
    public let name: String
    public let detail: String
}

/// What the film page's Download sheet draws.
public struct FilmDownloadSheet: Equatable, Sendable {
    /// "Ready to download · 0.7 GB", "Preparing · about 40 minutes", "Waiting for tonight" and the other states; empty when nothing is known.
    public let stateText: String
    /// What the copy holds ("One English stereo track · subtitles"); nil when the Engine has not said yet.
    public let holdsText: String?
    /// The versions that exist with their sizes; empty unless the film has more than one. High is listed as information only.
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

    public static let queueQueuedForTonight = "queued_for_tonight"
    public static let queuePreparing = "preparing"
    public static let queuePaused = "paused"
    public static let queueNotEnoughSpace = "not_enough_space"
    public static let queueCheckingComputer = "checking_computer"
    public static let queueTryingAgain = "trying_again"
    public static let queueReadOnlyFolder = "read_only_folder"
    public static let queueReady = "ready"

    /// The one profile key a device download of a film asks for. High is never downloaded: it plays only on the home network.
    public static let downloadProfileKey = OfflineLogic.qualityMobile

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

    /// The versions that exist: only a finished (ready) copy is listed; one still being made, failed or removed is not.
    public static func existing(_ film: FilmVersions) -> [FilmVersion] {
        film.versions.filter { $0.state == stateReady }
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

    /// The state line of a film's Mobile version, in the Dashboard's words, from its queue state; empty when the film's versions are not known.
    public static func stateText(_ film: FilmVersions?) -> String {
        guard let film else { return "" }
        if let reason = film.readOnlyReason, !reason.trimmingCharacters(in: .whitespaces).isEmpty {
            return "Not available \u{00B7} \(reason)"
        }
        guard let copy = mobile(film) else { return "Not made yet" }
        switch copy.state {
        case stateFailed:
            return "Trying again"
        case stateRemoved:
            return "Removed"
        default:
            switch copy.queueState {
            case queueReady:
                if let size = sizeText(copy.sizeBytes) { return "Ready to download \u{00B7} \(size)" }
                return "Ready to download"
            case queuePreparing:
                return "Preparing \u{00B7} " + (estimateText(copy.estimateMinutes) ?? "\(min(max(copy.progressPct, 0), 100))%")
            case queuePaused: return "Paused"
            case queueNotEnoughSpace: return "Not enough space"
            case queueCheckingComputer: return "Checking this computer"
            case queueTryingAgain: return "Trying again"
            case queueReadOnlyFolder: return "Not available \u{00B7} folder is read-only"
            default: return "Waiting for tonight"
            }
        }
    }

    /// What one version holds, joined as "One English stereo track · subtitles"; nil when the Engine named nothing.
    public static func holdsText(_ version: FilmVersion?) -> String? {
        let parts = [version?.picture, version?.audio, version?.subtitles]
            .compactMap { $0?.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        return parts.isEmpty ? nil : parts.joined(separator: " \u{00B7} ")
    }

    /// The line beside a version in the list: its size, and for High where it can be played, since it is never downloaded to a device.
    private static func versionDetail(_ version: FilmVersion) -> String {
        let size = sizeText(version.sizeBytes)
        if version.label.lowercased() == labelHigh {
            return [size, "also on your computer, only plays on your home network"].compactMap { $0 }.joined(separator: " \u{00B7} ")
        }
        return size ?? "Ready"
    }

    public static func name(for label: String) -> String {
        label.lowercased() == labelHigh ? "High" : "Mobile"
    }

    public static func sheet(_ film: FilmVersions?) -> FilmDownloadSheet {
        let listed = film.map { existing($0) } ?? []
        return FilmDownloadSheet(
            stateText: stateText(film),
            holdsText: holdsText(film.flatMap { mobile($0) }),
            versions: listed.count > 1
                ? listed.map { FilmVersionRow(label: $0.label.lowercased(), name: name(for: $0.label), detail: versionDetail($0)) }
                : []
        )
    }
}
