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

    public init(
        assetID: UUID,
        title: String,
        subtitle: String? = nil,
        artworkPath: String? = nil,
        kind: PlaybackKind,
        durationSeconds: Double? = nil
    ) {
        self.assetID = assetID
        self.title = title
        self.subtitle = subtitle
        self.artworkPath = artworkPath
        self.kind = kind
        self.durationSeconds = durationSeconds
    }
}
