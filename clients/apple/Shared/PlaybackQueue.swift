import Foundation

/// What is being played: it decides the player's buttons, panels and lock-screen card (player controls contract).
public enum PlaybackKind: String, Codable, Sendable {
    case music, audiobook, episode, film, lesson
}

/// One entry of the play queue.
public struct PlaybackQueueEntry: Identifiable, Hashable, Codable, Sendable {
    public var id: UUID { assetID }
    public let assetID: UUID
    public let title: String
    /// The contract's second line: artist · album, author · chapter, show · S1 E1, year · Movie.
    public let subtitle: String?
    public let artworkPath: String?
    public let kind: PlaybackKind
    public let durationSeconds: Double?
    /// What the lines under the title and the player's tools are built from. Each is left out when the list does not
    /// know it: the player fills what it can from the playback answer and the show's episode list.
    public let workID: UUID?
    public let showID: UUID?
    public let showTitle: String?
    public let artist: String?
    public let album: String?
    public let author: String?
    public let seasonNumber: Int?
    public let episodeNumber: Int?
    public let year: String?

    public init(
        assetID: UUID,
        title: String,
        subtitle: String? = nil,
        artworkPath: String? = nil,
        kind: PlaybackKind,
        durationSeconds: Double? = nil,
        workID: UUID? = nil,
        showID: UUID? = nil,
        showTitle: String? = nil,
        artist: String? = nil,
        album: String? = nil,
        author: String? = nil,
        seasonNumber: Int? = nil,
        episodeNumber: Int? = nil,
        year: String? = nil
    ) {
        self.assetID = assetID
        self.title = title
        self.subtitle = subtitle
        self.artworkPath = artworkPath
        self.kind = kind
        self.durationSeconds = durationSeconds
        self.workID = workID
        self.showID = showID
        self.showTitle = showTitle
        self.artist = artist
        self.album = album
        self.author = author
        self.seasonNumber = seasonNumber
        self.episodeNumber = episodeNumber
        self.year = year
    }
}

public extension PlaybackQueueEntry {
    /// The same entry with what the player learned about it.
    func with(title: String, subtitle: String?, artworkPath: String?, kind: PlaybackKind, showID: UUID?) -> PlaybackQueueEntry {
        PlaybackQueueEntry(
            assetID: assetID, title: title, subtitle: subtitle, artworkPath: artworkPath, kind: kind,
            durationSeconds: durationSeconds, workID: workID, showID: showID, showTitle: showTitle, artist: artist,
            album: album, author: author, seasonNumber: seasonNumber, episodeNumber: episodeNumber, year: year
        )
    }
}
