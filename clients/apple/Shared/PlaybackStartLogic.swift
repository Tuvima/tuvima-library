import Foundation

// What a Play press hands to the player from the screens that know more than a file: a Details page and the Downloads
// list. A page that cannot tell the media kind leaves it to the player, which reads it from the playback answer.

public struct PlaybackStart: Sendable {
    public let entry: PlaybackQueueEntry
    /// False when `entry.kind` is only a placeholder.
    public let kindKnown: Bool

    /// The kind a Details or download entity type names; nil when it does not say (a plain "work").
    public static func kind(entityType: String) -> PlaybackKind? {
        switch entityType.lowercased().replacingOccurrences(of: "-", with: "").replacingOccurrences(of: "_", with: "") {
        case "movie": .film
        case "tvshow", "tvseason", "tvepisode", "show", "season", "episode": .episode
        case "audiobook": .audiobook
        case "musicalbum", "musictrack", "song", "music": .music
        case "video", "videos": .lesson
        default: nil
        }
    }

    /// The work a title's bookmarks hang on, from the page: its own id, but only for a page that is one playable title.
    /// A show, a Series or an album has none from its page.
    public static func workID(entityType: String, id: UUID) -> UUID? {
        ["movie", "work", "video", "videos", "audiobook", "musictrack", "song"].contains(entityType.lowercased()) ? id : nil
    }

    public static func details(entityType: String, id: UUID, assetID: UUID, page: DetailPage) -> PlaybackStart {
        let kind = kind(entityType: entityType)
        let author = page.previewContributors?
            .first { $0.primaryRole?.localizedCaseInsensitiveContains("author") == true }?.displayName
        let entry = PlaybackQueueEntry(
            assetID: assetID,
            title: page.title,
            subtitle: page.subtitle,
            artworkPath: page.posterPath,
            kind: kind ?? .film,
            workID: workID(entityType: entityType, id: id),
            showID: OfflineLogic.isShowEntity(entityType) ? id : nil,
            showTitle: OfflineLogic.isShowEntity(entityType) ? page.title : nil,
            artist: kind == .music ? page.subtitle : nil,
            author: kind == .audiobook ? (author ?? page.subtitle) : nil,
            year: page.facts?.year
        )
        return PlaybackStart(entry: entry, kindKnown: kind != nil)
    }

    public static func download(_ record: DownloadRecord) -> PlaybackStart {
        let kind = kind(entityType: record.entityType)
        let numbers = DownloadedEpisodes.numbers(record.subtitle)
        let entry = PlaybackQueueEntry(
            assetID: record.assetId,
            title: record.title,
            subtitle: record.subtitle,
            artworkPath: record.artworkPath,
            kind: kind ?? .film,
            showID: record.showId,
            artist: kind == .music ? record.subtitle : nil,
            author: kind == .audiobook ? record.subtitle : nil,
            seasonNumber: numbers?.season,
            episodeNumber: numbers?.episode
        )
        return PlaybackStart(entry: entry, kindKnown: kind != nil)
    }
}

/// The episodes of a show that are on this device, for when the Engine cannot be reached: the next one is offered from
/// the downloads. Order comes from the label every download of an episode carries ("Season 1, episode 2").
public enum DownloadedEpisodes {
    public static let notDownloaded = "The next episode isn't downloaded."

    public static func numbers(_ label: String?) -> (season: Int, episode: Int)? {
        guard let text = label?.trimmingCharacters(in: .whitespaces) else { return nil }
        if let match = text.wholeMatch(of: /Season (\d+), episode (\d+)/), let s = Int(match.1), let e = Int(match.2) { return (s, e) }
        if let match = text.wholeMatch(of: /Special (\d+)/), let e = Int(match.1) { return (0, e) }
        if let match = text.wholeMatch(of: /Episode (\d+)/), let e = Int(match.1) { return (1, e) }
        return nil
    }

    /// The finished, unexpired downloads of the show after the one in play, in season and episode order.
    public static func after(_ records: [DownloadRecord], showID: UUID, currentAsset: UUID, now: Date) -> [DownloadRecord] {
        let own = records
            .filter { $0.showId == showID && $0.isComplete && !$0.isPhoto && !OfflineLogic.isExpired($0, now: now) }
            .sorted {
                let a = numbers($0.subtitle) ?? (Int.max, Int.max), b = numbers($1.subtitle) ?? (Int.max, Int.max)
                if a.0 != b.0 { return a.0 < b.0 }
                if a.1 != b.1 { return a.1 < b.1 }
                return $0.queuedAt < $1.queuedAt
            }
        if let at = own.firstIndex(where: { $0.assetId == currentAsset }) { return Array(own.dropFirst(at + 1)) }
        return own.filter { $0.assetId != currentAsset }
    }
}

public extension NextEpisode {
    /// An episode offered from this device's downloads.
    init(download record: DownloadRecord) {
        let numbers = DownloadedEpisodes.numbers(record.subtitle)
        self.init(
            workId: nil, assetId: record.assetId, title: record.title,
            seasonNumber: numbers?.season, episodeNumber: numbers?.episode, stillUrl: record.artworkPath
        )
    }
}
