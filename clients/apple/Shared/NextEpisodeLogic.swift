import Foundation

// When and how a finishing video offers the next one, the skip buttons for intros and credits, and the show's episode
// list the Episodes panel reads. The timing is the Android app's; the words are the contract's end card.

/// A skippable span such as an intro or credits, from the playback manifest.
public struct PlayerSegment: Decodable, Equatable, Sendable {
    public let kind: String
    public let startSeconds: Double
    public let endSeconds: Double?
    public let isSkippable: Bool?
    public let reviewStatus: String?

    public init(kind: String, startSeconds: Double, endSeconds: Double? = nil, isSkippable: Bool? = true, reviewStatus: String? = nil) {
        self.kind = kind
        self.startSeconds = startSeconds
        self.endSeconds = endSeconds
        self.isSkippable = isSkippable
        self.reviewStatus = reviewStatus
    }

    var isRejected: Bool { reviewStatus?.lowercased() == "rejected" }
}

public struct SkipOffer: Equatable, Sendable {
    public let label: String
    public let targetSeconds: Double
}

public enum SkipSegments {
    /// The Skip button to show right now. Nothing is ever skipped by itself.
    public static func offer(position: Double, segments: [PlayerSegment], duration: Double?) -> SkipOffer? {
        for segment in segments.sorted(by: { $0.startSeconds < $1.startSeconds }) {
            let label: String
            switch segment.kind.trimmingCharacters(in: .whitespaces).lowercased() {
            case "intro": label = "Skip Intro"
            case "credits": label = "Skip Credits"
            default: continue
            }
            guard segment.isSkippable != false, !segment.isRejected,
                  let end = segment.endSeconds ?? duration, end > segment.startSeconds,
                  position >= segment.startSeconds, position < end else { continue }
            return SkipOffer(label: label, targetSeconds: end)
        }
        return nil
    }
}

public enum NextEpisodeOffer: Equatable, Sendable {
    case none
    /// The card with Play now and no countdown.
    case manual
    case countdown
}

public struct EndCard: Equatable, Sendable {
    public let heading: String
    public let countdown: String?
    public let title: String
    public let kindLine: String
    public let cancel: String
    public let playNow: String
}

public enum NextEpisodeRules {
    public static let finalWindowSeconds = 15.0
    public static let countdownSeconds = 8

    /// The first usable Credits segment, else the last 15 seconds.
    public static func offerStart(duration: Double?, segments: [PlayerSegment]) -> Double? {
        let credits = segments
            .filter { $0.kind.trimmingCharacters(in: .whitespaces).lowercased() == "credits" && !$0.isRejected && $0.startSeconds >= 0 }
            .map(\.startSeconds).min()
        if let credits { return credits }
        guard let duration, duration > 0 else { return nil }
        return max(0, duration - finalWindowSeconds)
    }

    /// Cancel only stops the countdown: the card stays and never restarts one.
    public static func offer(
        position: Double, duration: Double?, segments: [PlayerSegment], autoplay: Bool, ended: Bool, cancelled: Bool
    ) -> NextEpisodeOffer {
        let start = offerStart(duration: duration, segments: segments)
        guard ended || (start.map { position >= $0 } ?? false) else { return .none }
        return autoplay && !cancelled ? .countdown : .manual
    }

    /// The countdown never runs while the person has paused or the picture is not on screen.
    public static func shouldTick(visible: Bool, playing: Bool, ended: Bool) -> Bool { visible && (playing || ended) }

    public static func card(nextTitle: String, kind: PlaybackKind, secondsLeft: Int?) -> EndCard {
        EndCard(
            heading: "Up next",
            countdown: secondsLeft.map { "Starts in \($0) seconds" },
            title: nextTitle,
            kindLine: kind == .lesson ? "Next lesson" : "Next episode",
            cancel: "Cancel",
            playNow: "Play now"
        )
    }
}

// MARK: The show's episodes

/// One owned episode of a show, as the Episodes panel lists it.
public struct ShowEpisode: Equatable, Identifiable, Sendable {
    public var id: UUID { assetID }
    public let assetID: UUID
    public let workID: UUID?
    public let season: Int?
    public let number: Int?
    public let title: String
    public let description: String
    public let duration: String
    public let positionSeconds: Double?
    public let durationSeconds: Double?
    public let state: String
    public let stillPath: String?

    public init(
        assetID: UUID, workID: UUID? = nil, season: Int? = nil, number: Int? = nil, title: String,
        description: String = "", duration: String = "", positionSeconds: Double? = nil,
        durationSeconds: Double? = nil, state: String = "", stillPath: String? = nil
    ) {
        self.assetID = assetID
        self.workID = workID
        self.season = season
        self.number = number
        self.title = title
        self.description = description
        self.duration = duration
        self.positionSeconds = positionSeconds
        self.durationSeconds = durationSeconds
        self.state = state
        self.stillPath = stillPath
    }
}

public struct ShowSeason: Equatable, Identifiable, Sendable {
    public let id: String
    public let title: String
    public let episodes: [ShowEpisode]

    public init(id: String, title: String, episodes: [ShowEpisode]) {
        self.id = id
        self.title = title
        self.episodes = episodes
    }
}

public struct ShowEpisodes: Equatable, Sendable {
    public let showTitle: String?
    public let seasons: [ShowSeason]

    public static let none = ShowEpisodes(showTitle: nil, seasons: [])

    public init(showTitle: String?, seasons: [ShowSeason]) {
        self.showTitle = showTitle
        self.seasons = seasons
    }

    public var all: [ShowEpisode] { seasons.flatMap(\.episodes) }

    public func find(_ assetID: UUID) -> ShowEpisode? { all.first { $0.assetID == assetID } }

    /// The episode before and after the one in play, across Seasons.
    public func neighbours(of assetID: UUID) -> (previous: ShowEpisode?, next: ShowEpisode?) {
        let list = all
        guard let at = list.firstIndex(where: { $0.assetID == assetID }) else { return (nil, nil) }
        return (at > 0 ? list[at - 1] : nil, at + 1 < list.count ? list[at + 1] : nil)
    }

    /// Reads a show's details answer (`sequencePlacement.groups`), owned episodes only.
    public static func parse(_ data: Data) throws -> ShowEpisodes {
        let wire = try JSONDecoder().decode(Wire.self, from: data)
        var seasons: [ShowSeason] = []
        for (offset, group) in (wire.sequencePlacement?.groups ?? []).enumerated() {
            let episodes: [ShowEpisode] = (group.items ?? []).compactMap { item in
                guard let context = item.episodeContext, item.isOwned != false,
                      let asset = context.episodeAssetId.flatMap(UUID.init(uuidString:)) else { return nil }
                return ShowEpisode(
                    assetID: asset,
                    workID: context.episodeWorkId.flatMap(UUID.init(uuidString:)),
                    season: context.seasonNumber.flatMap { $0 > 0 ? $0 : nil },
                    number: context.episodeNumber.flatMap { $0 > 0 ? $0 : nil },
                    title: item.title ?? "",
                    description: item.description ?? "",
                    duration: item.duration ?? "",
                    positionSeconds: item.positionSeconds ?? context.positionSeconds,
                    durationSeconds: item.durationSeconds ?? context.durationSeconds,
                    state: item.state?.name ?? "",
                    stillPath: item.episodeStillUrl ?? item.artworkUrl
                )
            }
            guard let first = episodes.first else { continue }
            seasons.append(ShowSeason(
                id: group.key ?? String(offset),
                title: group.title ?? "Season \(first.season ?? seasons.count + 1)",
                episodes: episodes
            ))
        }
        return ShowEpisodes(showTitle: wire.title, seasons: seasons)
    }

    private struct Wire: Decodable {
        let title: String?
        let sequencePlacement: Placement?
        struct Placement: Decodable { let groups: [Group]? }
        struct Group: Decodable {
            let key: String?
            let title: String?
            let items: [Item]?
        }
        struct Item: Decodable {
            let title: String?
            let description: String?
            let duration: String?
            let positionSeconds: Double?
            let durationSeconds: Double?
            let state: State?
            let isOwned: Bool?
            let episodeStillUrl: String?
            let artworkUrl: String?
            let episodeContext: Context?
        }
        /// The state's name; anything else (a number) reads as none rather than losing the whole list.
        struct State: Decodable {
            let name: String?
            init(from decoder: Decoder) throws {
                name = try? decoder.singleValueContainer().decode(String.self)
            }
        }
        struct Context: Decodable {
            let episodeAssetId: String?
            let episodeWorkId: String?
            let seasonNumber: Int?
            let episodeNumber: Int?
            let positionSeconds: Double?
            let durationSeconds: Double?
        }
    }
}

public enum EpisodePanel {
    public static let autoplay = "Autoplay next episode"

    public static func count(_ count: Int, lessons: Bool) -> String {
        let noun = lessons ? "lesson" : "episode"
        return "\(count) \(noun)\(count == 1 ? "" : "s")"
    }

    /// The line under a row: "Playing · 2:23 of 22:41" for the one in play, "Paused · 4:10 of 22:00" for one left
    /// part way, else its length and synopsis.
    public static func detail(
        _ episode: ShowEpisode, currentAsset: UUID, playing: Bool, position: Double, duration: Double?
    ) -> String? {
        if episode.assetID == currentAsset {
            return "\(playing ? "Playing" : "Paused") · \(PlayerText.time(position)) of \(PlayerText.time(duration ?? 0))"
        }
        if episode.state == "InProgress", let at = episode.positionSeconds, at > 0,
           let length = episode.durationSeconds, length > 0 {
            return "Paused · \(PlayerText.time(at)) of \(PlayerText.time(length))"
        }
        return PlayerText.join([episode.duration, episode.description])
    }
}
