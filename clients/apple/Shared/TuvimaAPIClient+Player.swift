import Foundation

// The Engine calls the players make, over routes that already exist under /api/v1.

public struct PlayerAudioTrack: Decodable, Equatable, Sendable {
    public let index: Int?
    public let language: String?
    public let codec: String?
    public let displayName: String?
    public let channels: Int?
}

public struct PlayerSubtitleTrack: Decodable, Equatable, Sendable {
    public let index: Int?
    public let language: String?
    public let codec: String?
    public let displayName: String?
    public let isDefault: Bool?
    public let isForced: Bool?
    public let isHearingImpaired: Bool?
    /// Nil for a picture track, which cannot be shown as text.
    public let deliveryUrl: String?

    public init(
        index: Int? = nil, language: String? = nil, codec: String? = nil, displayName: String? = nil,
        isDefault: Bool? = nil, isForced: Bool? = nil, isHearingImpaired: Bool? = nil, deliveryUrl: String? = nil
    ) {
        self.index = index
        self.language = language
        self.codec = codec
        self.displayName = displayName
        self.isDefault = isDefault
        self.isForced = isForced
        self.isHearingImpaired = isHearingImpaired
        self.deliveryUrl = deliveryUrl
    }

    /// "English", "English · SDH" or "English · Forced".
    public var rowName: String {
        let name = displayName ?? language ?? "Subtitles"
        return PlayerText.join([name, isHearingImpaired == true ? "SDH" : nil, isForced == true ? "Forced" : nil]) ?? name
    }
}

/// Everything the player reads from a playback manifest (more than `PlaybackManifest`, which downloads use).
public struct PlayerManifest: Decodable, Sendable {
    public let assetId: UUID
    public let isVault: Bool?
    public let mediaType: String?
    public let recommendedDelivery: String
    public let directStreamUrl: String?
    public let hlsUrl: String?
    public let hlsStatus: String?
    public let durationSeconds: Double?
    public let resume: PlaybackResume?
    public let audioTracks: [PlayerAudioTrack]?
    public let subtitleTracks: [PlayerSubtitleTrack]?
    public let subtitlesPreparing: Bool?
    public var trackGainDb: Double?
    public var albumGainDb: Double?
    public var chapters: [PlayerChapter]?
    public let segments: [PlayerSegment]?
    public let technical: Technical?
    public let playbackPath: PlaybackPath?

    public struct PlaybackPath: Decodable, Sendable {
        public let rung: String?
    }
    public let warnings: [String]?
    public let conversionReason: String?

    public struct Technical: Decodable, Sendable {
        public let container: String?
        public let videoCodec: String?
        public let width: Int?
        public let height: Int?
        /// The picture's frames a second as the Engine measured them; used by "Match frame rate and resolution".
        public let frameRate: Double?
        public let audioCodec: String?
        public let channels: Int?
    }

    /// The address to play now; nil while the Engine is still preparing it, or when there is none.
    public var playablePath: String? {
        switch recommendedDelivery {
        // "streaming" is a stream the Engine is still making: it plays from its start while the rest is made, as in the Dashboard.
        // Waiting for "ready" would mean a film that needs its picture converted never starts (issue 1511).
        case "hls": hlsStatus == "ready" || hlsStatus == "streaming" ? hlsUrl : nil
        case "direct-stream": directStreamUrl
        default: nil
        }
    }

    public var isPreparing: Bool { playablePath == nil && hlsStatus == "preparing" }

    /// Why nothing can play, in the Engine's own words where it gave some.
    public var failureText: String {
        let warned = (warnings ?? []).filter { !$0.isEmpty }.joined(separator: " ")
        if !warned.isEmpty { return warned }
        if let conversionReason, !conversionReason.isEmpty { return conversionReason }
        return "This title could not be prepared for playback."
    }

    /// The lines of the Playback information view.
    public func informationLines(isDownload: Bool, deliveredHeight: Double = 0) -> [(String, String)] {
        var lines: [(String, String)] = []
        let height = technical?.height.flatMap { $0 > 0 ? "\($0)p" : nil }
        if let video = PlayerText.join([height, technical?.videoCodec?.uppercased()]) { lines.append(("Source video", video)) }
        let channels: String? = technical?.channels.flatMap {
            switch $0 {
            case 1: "Mono"
            case 2: "Stereo"
            case 6: "5.1"
            case 8: "7.1"
            default: $0 > 0 ? "\($0) channels" : nil
            }
        }
        if let audio = PlayerText.join([technical?.audioCodec?.uppercased(), channels]) { lines.append(("Source audio", audio)) }
        guard !isDownload else { return lines }
        // HLS can carry the original codecs. Only name a conversion the Engine reports.
        switch playbackPath?.rung {
        case "direct": lines.append(("Delivery", "Direct play"))
        case "repackage": lines.append(("Delivery", "Repackaged"))
        case "convert-sound": lines.append(("Delivery", "Audio converted"))
        case "encode-picture": lines.append(("Delivery", "Video re-encoded"))
        default: break
        }
        if let height = Int(exactly: deliveredHeight.rounded()), height > 0 {
            lines.append(("Delivered video", "\(height)p"))
        }
        return lines
    }
}

/// A lyrics or subtitle file the Engine holds for an asset.
public struct PlayerTextTrack: Decodable, Equatable, Sendable {
    public let id: UUID
    public let kind: String
    public let provider: String?
    public let isPreferred: Bool?

    /// The song's lyrics: the preferred lyrics track, else the first.
    public static func lyrics(in tracks: [PlayerTextTrack]) -> PlayerTextTrack? {
        let found = tracks.filter { $0.kind.caseInsensitiveCompare("lyrics") == .orderedSame }
        return found.first { $0.isPreferred == true } ?? found.first
    }
}

private struct ReactionAnswer: Decodable {
    let reaction: Value

    /// The Engine sends the kind as a number (Like 0, Dislike 1); the name is read too.
    enum Value: Decodable {
        case reaction(SongReaction?)

        init(from decoder: Decoder) throws {
            let container = try decoder.singleValueContainer()
            if let number = try? container.decode(Int.self) {
                self = .reaction(number == 0 ? .like : number == 1 ? .dislike : nil)
            } else {
                self = .reaction(SongReaction(rawValue: try container.decode(String.self).lowercased()))
            }
        }
    }
}

public extension ClientRoutes {
    /// `start=0` asks for a converted stream that begins at the start of the film. Without it the Engine begins the stream at the
    /// resume point (the Dashboard adds that point back; the apps do not), and the app's own jump to the resume point then lands twice
    /// as far in, or past the end (issue 1509). The app jumps to the resume point itself.
    static func playbackManifest(_ assetID: UUID, delivery: String? = nil) -> String {
        "/api/v1/playback/\(assetID.uuidString.lowercased())/manifest?connectionPath=local&start=0"
            + (delivery.map { "&delivery=\($0)" } ?? "")
    }

    static let playbackPreferences = "/api/v1/devices/current/playback-preferences"
    static let heartbeat = "/api/v1/player/heartbeat"

    static func bookmarks(workID: UUID) -> String { "/api/v1/player/audiobooks/\(workID.uuidString.lowercased())/bookmarks" }
    static func bookmark(_ id: UUID) -> String { "/api/v1/player/audiobooks/bookmarks/\(id.uuidString.lowercased())" }

    static func textTracks(assetID: UUID) -> String { "/api/v1/stream/\(assetID.uuidString.lowercased())/text-tracks" }
    static func textTrackFile(assetID: UUID, trackID: UUID) -> String {
        "\(textTracks(assetID: assetID))/\(trackID.uuidString.lowercased())"
    }

    static func assetCover(_ assetID: UUID) -> String { "/api/v1/stream/\(assetID.uuidString.lowercased())/cover" }

    static func songReaction(_ id: UUID) -> String { "/api/v1/profile-state/reactions/song/\(id.uuidString.lowercased())" }
    static func savedSong(_ id: UUID) -> String { "/api/v1/profile-state/saved/song/\(id.uuidString.lowercased())" }

    /// The Engine names its own files `/stream/...`; through the Dashboard they live under `/api/v1`.
    static func clientPath(_ path: String) -> String {
        path.hasPrefix("/stream/") || path.hasPrefix("/playback/") ? "/api/v1\(path)" : path
    }

    /// A picture the player may ask the server for. Nil for an address that names its own host: requests carry this
    /// device's sign-in, which must only ever go to the person's own server.
    static func serverPicturePath(_ path: String?) -> String? {
        guard let path, !path.hasPrefix("//"), URL(string: path)?.scheme == nil else { return nil }
        return clientPath(path)
    }
}

private struct AlbumTrackList: Decodable {
    let assetId: UUID
    let tracks: [PlayerChapter]
}

public extension TuvimaAPIClient {
    /// Older inspections may predate CUE support. Never apply another edition's track times.
    func albumTracks(workID: UUID, assetID: UUID) async throws -> [PlayerChapter] {
        let sheet: AlbumTrackList = try await get("/api/v1/music/songs/\(workID.uuidString)/cue", keys: .convertFromSnakeCase)
        guard sheet.assetId == assetID, sheet.tracks.count > 1,
              zip(sheet.tracks, sheet.tracks.dropFirst()).allSatisfy({ $0.0.startSeconds < $0.1.startSeconds })
        else { return [] }
        return sheet.tracks
    }

    /// `delivery: "hls"` asks for the converted stream, which another device (AirPlay) can fetch by itself.
    func playerManifest(assetID: UUID, delivery: String? = nil) async throws -> PlayerManifest {
        try await get(ClientRoutes.playbackManifest(assetID, delivery: delivery))
    }

    func playbackPreferences() async throws -> PlayerPreferences {
        try await get(ClientRoutes.playbackPreferences)
    }

    func playerHeartbeat(
        assetID: UUID, isPlaying: Bool, position: Double, duration: Double?, rate: Double, ended: Bool
    ) async throws {
        var body: [String: Any] = [
            "assetId": assetID.uuidString.lowercased(),
            "isPlaying": isPlaying && !ended,
            "hasPlaybackEnded": ended,
            "positionSeconds": max(0, ended ? (duration ?? position) : position),
            "playbackRate": rate,
        ]
        if let duration { body["durationSeconds"] = duration }
        _ = try await sendRaw(try jsonRequest("POST", ClientRoutes.heartbeat, body), authenticated: true)
    }

    /// The show's Seasons and owned episodes, from its details answer.
    func showEpisodes(showID: UUID) async throws -> ShowEpisodes {
        try ShowEpisodes.parse(try await fetchData(path: ClientRoutes.details(entityType: "tvShow", id: showID)))
    }

    func bookmarks(workID: UUID) async throws -> [PlayerBookmark] {
        try await get(ClientRoutes.bookmarks(workID: workID))
    }

    /// Saves one of the person's own bookmarks at the moment given.
    func addBookmark(workID: UUID, assetID: UUID, position: Double, duration: Double?, note: String?) async throws -> PlayerBookmark {
        var body: [String: Any] = [
            "assetId": assetID.uuidString.lowercased(),
            "positionSeconds": (max(0, position) * 10).rounded() / 10,
            "isGlobal": false,
        ]
        if let duration, duration > 0 { body["durationSeconds"] = (duration * 10).rounded() / 10 }
        if let note = note?.trimmingCharacters(in: .whitespacesAndNewlines), !note.isEmpty { body["note"] = note }
        return try await post(ClientRoutes.bookmarks(workID: workID), json: body)
    }

    func updateBookmark(_ id: UUID, label: String, note: String) async throws -> PlayerBookmark {
        func value(_ text: String) -> Any {
            let clean = text.trimmingCharacters(in: .whitespacesAndNewlines)
            return clean.isEmpty ? NSNull() : clean
        }
        let request = try jsonRequest("PUT", ClientRoutes.bookmark(id), ["label": value(label), "note": value(note)])
        return try await send(request, authenticated: true)
    }

    func deleteBookmark(_ id: UUID) async throws {
        _ = try await sendRaw(try jsonRequest("DELETE", ClientRoutes.bookmark(id), nil), authenticated: true)
    }

    func textTracks(assetID: UUID) async throws -> [PlayerTextTrack] {
        try await get(ClientRoutes.textTracks(assetID: assetID))
    }

    /// A text track or subtitle file as text.
    func textFile(path: String) async throws -> String {
        String(decoding: try await fetchData(path: ClientRoutes.clientPath(path)), as: UTF8.self)
    }

    func songReaction(_ id: UUID) async throws -> SongReaction? {
        let data = try await fetchData(path: ClientRoutes.songReaction(id))
        if data.isEmpty { return nil }
        guard case .reaction(let value) = try JSONDecoder().decode(ReactionAnswer.self, from: data).reaction else { return nil }
        return value
    }

    func setSongReaction(_ id: UUID, _ reaction: SongReaction?) async throws {
        let path = ClientRoutes.songReaction(id) + (reaction.map { "/\($0.rawValue)" } ?? "")
        let request = try jsonRequest(reaction == nil ? "DELETE" : "PUT", path, reaction == nil ? nil : [:])
        _ = try await sendRaw(request, authenticated: true)
    }

    /// Whether the song is a Favorite (the profile's saved list answers 204 when it is not).
    func isSongSaved(_ id: UUID) async throws -> Bool {
        !(try await fetchData(path: ClientRoutes.savedSong(id))).isEmpty
    }

    func setSongSaved(_ id: UUID, _ saved: Bool) async throws {
        let request = try jsonRequest(saved ? "PUT" : "DELETE", ClientRoutes.savedSong(id), saved ? [:] : nil)
        _ = try await sendRaw(request, authenticated: true)
    }

    private func jsonRequest(_ method: String, _ path: String, _ body: [String: Any]?) throws -> URLRequest {
        var request = URLRequest(url: try resolve(path))
        request.httpMethod = method
        if let body {
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONSerialization.data(withJSONObject: body)
        }
        return request
    }
}

/// The server owns occurrence IDs. Restore by queueItemId even when the asset appears twice.
private struct SharedMusicState: Decodable, Sendable {
    struct Row: Decodable, Sendable {
        let queueItemId: UUID
        let assetId: UUID?
        let workId: UUID
        let title: String
        let mediaType: String
        let artist: String?
        let album: String?
    }
    let profileId: UUID
    let currentQueueItemId: UUID?
    let positionSeconds: Double
    let stateVersion: Int64
    let queue: [Row]
}

public extension TuvimaAPIClient {
    func receiveMusicQueue() async throws -> (PlayQueue, Double) {
        guard let owner = profileBinding else { throw TuvimaClientError.notPaired }
        let state: SharedMusicState = try await get("/api/v1/player/state")
        guard owner == profileBinding, state.profileId == owner.profileID,
              let index = state.queue.firstIndex(where: { $0.queueItemId == state.currentQueueItemId }),
              state.queue.allSatisfy({ $0.mediaType.lowercased() == "music" && $0.assetId != nil })
        else { throw TuvimaClientError.noPlayableDelivery }
        let entries = state.queue.compactMap { row -> PlaybackQueueEntry? in
            guard let asset = row.assetId else { return nil }
            return PlaybackQueueEntry(assetID: asset, title: row.title, subtitle: row.artist, kind: .music,
                                      workID: row.workId, artist: row.artist, album: row.album)
        }
        return (PlayQueue(entries, startIndex: index), max(0, state.positionSeconds))
    }

    func shareMusicQueue(_ queue: PlayQueue, seconds: Double) async throws {
        guard let owner = profileBinding, queue.canRestoreMusic, seconds.isFinite else {
            throw TuvimaClientError.noPlayableDelivery
        }
        let before: SharedMusicState = try await get("/api/v1/player/state")
        guard before.profileId == owner.profileID, profileBinding == owner else { throw TuvimaClientError.profileChanged }
        let items = try queue.entries.enumerated().map { i, entry -> [String: Any] in
            guard let work = entry.workID else { throw TuvimaClientError.noPlayableDelivery }
            return ["workId": work.uuidString, "assetId": entry.assetID.uuidString,
                    "positionSeconds": i == queue.index ? max(0, seconds) : 0]
        }
        let result: SharedMusicState = try await post("/api/v1/player/queue/replace", json: [
            "profileId": owner.profileID.uuidString, "client": "ios", "items": items, "startIndex": queue.index, "expectedStateVersion": before.stateVersion
        ])
        guard profileBinding == owner, result.profileId == owner.profileID, result.queue.count == items.count else {
            throw TuvimaClientError.noPlayableDelivery
        }
    }
}
