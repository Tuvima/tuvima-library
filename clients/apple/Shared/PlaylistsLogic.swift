import Foundation

// Playlists (read only: they are made and changed on the Dashboard): the wire shapes of `/collections/playlists` and
// `/collections/{id}/items` (snake_case, decoded with `.convertFromSnakeCase`) and the rules and words of the Android
// phone app (`PlaylistsLogic.kt`).

public struct Playlist: Decodable, Identifiable, Hashable, Sendable {
    public let id: UUID
    public let name: String
    public let description: String?
    public let itemCount: Int?
    public let totalDurationSeconds: Double?
    public let isPinned: Bool?
    public let membershipMode: String?
    public let coverMode: String?

    public var isSmart: Bool { membershipMode?.caseInsensitiveCompare("Smart") == .orderedSame }
    /// A mosaic of its songs' covers unless the Engine says one picture.
    public var isMosaic: Bool { coverMode?.caseInsensitiveCompare("picture") != .orderedSame }
}

/// One song of a playlist. `assetId` is the file that plays it (nil when it has none).
public struct PlaylistSong: Decodable, Identifiable, Hashable, Sendable {
    public let id: UUID
    public let workId: UUID?
    public let title: String
    public let creator: String?
    public let album: String?
    public let coverUrl: String?
    public let assetId: UUID?
    public let durationSeconds: Double?
    public let sortOrder: Int?
}

public enum PlaylistsLogic {
    public static let listPage = 50
    public static let songsPage = 200
    public static let maxSongPages = 50
    public static let coverSample = 4
    /// How many songs a tile reads for its cover.
    public static let coverRead = 12

    public static let pinned = "Pinned"
    public static let smart = "Smart playlist"
    public static let downloadAll = "Download all"
    public static let emptyList = "No playlists yet. Playlists are created and changed on the Dashboard; the ones you make there show up here to play."
    public static let emptyPlaylist = "This playlist has no songs yet. Playlists are changed on the Dashboard; Library only plays them."
    public static let offlineList = "You are offline. Playlists need a connection to open, but songs you downloaded play from Downloads."
    public static let offlinePlaylist = "You are offline. Only the songs downloaded to this phone play right now."
    public static let offlineNothingHeld = "You are offline and none of this playlist's songs are downloaded to this phone."
    public static let noFile = "This song has no file to play."
    public static let noFileRow = "No file to play here"
    public static let notAvailable = "That playlist is not available."

    public static func errorMessage(_ error: Error) -> String {
        if case TuvimaClientError.http(404, _) = error { return notAvailable }
        return listErrorMessage(error)
    }

    /// "Smart playlist · 12 songs · 48 min", whichever parts are known.
    public static func tileLine(_ playlist: Playlist) -> String {
        let count = ListenLogic.songCountText(playlist.itemCount ?? 0)
        return [
            playlist.isSmart ? smart : "",
            count.isEmpty ? "No songs" : count,
            totalLength(playlist.totalDurationSeconds),
        ].filter { !$0.isEmpty }.joined(separator: " · ")
    }

    /// "48 min", "2 hr 2 min", "3 hr"; empty when unknown or nothing.
    public static func totalLength(_ seconds: Double?) -> String {
        guard let seconds, seconds.isFinite, seconds > 0 else { return "" }
        let minutes = max(1, Int((seconds / 60).rounded()))
        if minutes < 60 { return "\(minutes) min" }
        return minutes % 60 == 0 ? "\(minutes / 60) hr" : "\(minutes / 60) hr \(minutes % 60) min"
    }

    /// "3:21", "1:01:40"; empty when unknown.
    public static func songLength(_ seconds: Double?) -> String {
        guard let seconds, seconds.isFinite else { return "" }
        let total = max(0, Int(seconds))
        let hours = total / 3600, minutes = (total % 3600) / 60, rest = total % 60
        return hours > 0
            ? String(format: "%d:%02d:%02d", hours, minutes, rest)
            : String(format: "%d:%02d", minutes, rest)
    }

    public static func songLine(_ song: PlaylistSong) -> String { joinedDistinct([song.creator, song.album]) }

    /// The song count the Engine gave, and the length once every song is read.
    public static func headerLine(totalCount: Int, loaded: [PlaylistSong], allLoaded: Bool, isSmart: Bool) -> String {
        let length = allLoaded ? totalLength(loaded.reduce(0) { $0 + ($1.durationSeconds ?? 0) }) : ""
        return [isSmart ? smart : "", ListenLogic.songCountText(totalCount), length]
            .filter { !$0.isEmpty }.joined(separator: " · ")
    }

    /// Four distinct covers for a mosaic that has them, otherwise the first cover, otherwise none.
    public static func coverLayout(mosaic: Bool, songCovers: [String?]) -> [String] {
        var seen = Set<String>()
        let distinct = songCovers.compactMap { $0 }.filter { !$0.isEmpty && seen.insert($0).inserted }
        if distinct.isEmpty { return [] }
        return mosaic && distinct.count >= coverSample ? Array(distinct.prefix(coverSample)) : [distinct[0]]
    }

    public static func partialNote(shown: Int, total: Int) -> String {
        "Showing the first \(grouped(shown)) of \(grouped(total)) songs."
    }

    /// The songs that can start now: every one with a file, or offline (`held` set) only the downloaded ones.
    public static func playableSongs(_ songs: [PlaylistSong], held: Set<UUID>?) -> [PlaylistSong] {
        songs.filter { song in
            guard let asset = song.assetId else { return false }
            return held?.contains(asset) ?? true
        }
    }

    public static func entry(_ song: PlaylistSong) -> PlaybackQueueEntry? {
        guard let asset = song.assetId else { return nil }
        let line = songLine(song)
        return PlaybackQueueEntry(
            assetID: asset,
            title: song.title,
            subtitle: line.isEmpty ? nil : line,
            artworkPath: song.coverUrl,
            kind: .music,
            durationSeconds: song.durationSeconds,
            workID: song.workId,
            artist: song.creator,
            album: song.album
        )
    }

    /// A press on a song (or Play, with nil) starts the playlist from there in its saved order.
    public static func playFrom(_ songs: [PlaylistSong], pressed: PlaylistSong?, source: String, held: Set<UUID>?) -> ListPlayRequest? {
        ListPlay.request(
            playableSongs(songs, held: held).compactMap(entry),
            startingAt: pressed?.assetId,
            source: source
        )
    }

    public static func shuffled(_ songs: [PlaylistSong], source: String, held: Set<UUID>?) -> ListPlayRequest? {
        ListPlay.shuffledRequest(playableSongs(songs, held: held).compactMap(entry), source: source)
    }

    /// The words above the songs while offline, or nil when online.
    public static func offlineNote(online: Bool, heldCount: Int) -> String? {
        if online { return nil }
        return heldCount > 0 ? offlinePlaylist : offlineNothingHeld
    }

    /// The songs as the files "Download all" can queue.
    public static func downloadChildren(_ songs: [PlaylistSong]) -> [DetailChild] {
        songs.compactMap { song in
            guard let asset = song.assetId else { return nil }
            return DetailChild(
                assetID: asset,
                title: song.title,
                subtitle: song.creator,
                artworkPath: song.coverUrl,
                entityType: "musicTrack",
                trackNumber: nil,
                groupKey: "playlist",
                groupTitle: "Songs"
            )
        }
    }

    /// The playlist a route such as `/listen/music/playlists/{id}` opens; nil for any other route, including the
    /// built-in lists under `system`.
    public static func id(fromRoute route: String?) -> UUID? {
        guard let path = route?.split(whereSeparator: { $0 == "?" || $0 == "#" }).first else { return nil }
        let parts = path.split(separator: "/").map(String.init)
        guard let index = parts.firstIndex(of: "playlists"), parts.count == index + 2 else { return nil }
        return UUID(uuidString: parts[index + 1])
    }
}
