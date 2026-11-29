import Foundation

// CarPlay without a screen (spec ios-apps D5, player controls contract "Cars"): the four tabs and what Music holds,
// the rows of each list, what a press plays, the words of the empty and error states, and the Now playing card's
// buttons. The rules are the Android Auto ones (`CarBrowse.kt`) so the two cars stay identical. Only songs and
// audiobooks ever appear: nothing here can start a video. Every list is a read the phone already makes, and the
// Engine alone decides what the signed-in profile may see.

/// The car's tabs. The declaration order is the contract's `car-list` table.
public enum CarTab: String, CaseIterable, Sendable {
    case continueListening = "Continue"
    case music = "Music"
    case audiobooks = "Audiobooks"
    case playlists = "Playlists"

    public var title: String { rawValue }

    /// The SF Symbol on the tab.
    public var symbol: String {
        switch self {
        case .continueListening: "play.circle"
        case .music: "music.note"
        case .audiobooks: "book"
        case .playlists: "music.note.list"
        }
    }

    public var source: CarSource { .tab(self) }
}

/// What the Music tab holds, in order.
public enum CarMusicFolder: String, CaseIterable, Sendable {
    case recentlyPlayed = "Recently played"
    case artists = "Artists"
    case albums = "Albums"
    case songs = "Songs"

    public var title: String { rawValue }

    public var symbol: String {
        switch self {
        case .recentlyPlayed: "clock"
        case .artists: "music.mic"
        case .albums: "square.stack"
        case .songs: "music.note"
        }
    }
}

/// A list the car can show.
public enum CarSource: Equatable, Sendable {
    case tab(CarTab)
    case folder(CarMusicFolder)
    case album(entityType: String, id: UUID, title: String)
    case artist(String)
    case playlist(id: UUID, name: String)

    public var title: String {
        switch self {
        case .tab(let tab): tab.title
        case .folder(let folder): folder.title
        case .album(_, _, let title): title
        case .artist(let name): name
        case .playlist(_, let name): name
        }
    }
}

/// One row of a car list: its words, its small cover and what a press does.
public struct CarRow: Equatable, Sendable {
    public enum Target: Equatable, Sendable {
        /// A song or an audiobook: it plays.
        case play(PlaybackQueueEntry)
        /// A folder, album, artist or playlist: it opens a list.
        case open(CarSource)
    }

    public let title: String
    public let line: String?
    /// The cover's path on the server; nil leaves the symbol.
    public let artworkPath: String?
    public let symbol: String
    public let target: Target

    public init(title: String, line: String?, artworkPath: String?, symbol: String, target: Target) {
        self.title = title
        self.line = line
        self.artworkPath = artworkPath
        self.symbol = symbol
        self.target = target
    }

    public var entry: PlaybackQueueEntry? {
        if case .play(let entry) = target { return entry }
        return nil
    }
}

public enum CarLists {
    /// A list in the car stays short (the same limit as Android Auto).
    public static let rowLimit = 50
    /// The most templates CarPlay lets an audio app stack, the tab bar included.
    public static let maximumDepth = 5
    public static let recentlyPlayedShelf = "recently-played"
    public static let albumsShelf = "albums"
    public static let artistsShelf = "artists"

    /// How many rows to show when this car allows `system` of them.
    public static func limit(system: Int) -> Int { max(0, min(rowLimit, system)) }

    /// The Music tab's rows.
    public static var musicFolders: [CarRow] {
        CarMusicFolder.allCases.map {
            CarRow(title: $0.title, line: nil, artworkPath: nil, symbol: $0.symbol, target: .open(.folder($0)))
        }
    }

    /// What a card is in the car, or nil when it has no place there. Only audio: a film, a show, a book, a comic or a
    /// photo is left out, and so is anything with no file to play and no album page to open.
    public static func row(_ card: DisplayCard) -> CarRow? {
        let title = card.title.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !title.isEmpty else { return nil }
        let type = card.mediaType.lowercased()
        let art = card.artwork?.squareUrl ?? card.artworkPath
        let subtitle = clean(card.subtitle)
        if type.contains("audiobook") {
            guard let asset = card.playableAssetID else { return nil }
            let entry = PlaybackQueueEntry(
                assetID: asset, title: title, subtitle: subtitle, artworkPath: art, kind: .audiobook,
                workID: card.workId, author: subtitle
            )
            return CarRow(title: title, line: subtitle, artworkPath: art, symbol: "book", target: .play(entry))
        }
        guard type == "music" else { return nil }
        switch card.groupingType?.lowercased() {
        case "album":
            guard let target = card.actions.lazy.compactMap({ detailTargetFromRoute($0.webUrl) }).first else { return nil }
            return CarRow(
                title: title, line: subtitle, artworkPath: art, symbol: "square.stack",
                target: .open(.album(entityType: target.entityType, id: target.id, title: title))
            )
        case "artist":
            return nil
        default:
            guard let entry = ListPlay.entry(card) else { return nil }
            return CarRow(title: title, line: entry.subtitle, artworkPath: entry.artworkPath, symbol: "music.note", target: .play(entry))
        }
    }

    /// Audio only, each file or album once, in the order given.
    public static func rows(_ cards: [DisplayCard], limit: Int = rowLimit) -> [CarRow] {
        once(cards.compactMap(row), limit: limit)
    }

    /// The artists of the Artists shelf: a press lists that artist's songs.
    public static func artistRows(_ cards: [DisplayCard], limit: Int = rowLimit) -> [CarRow] {
        let artists = cards.compactMap { card -> CarRow? in
            let name = card.title.trimmingCharacters(in: .whitespacesAndNewlines)
            guard card.groupingType?.lowercased() == "artist", !name.isEmpty else { return nil }
            return CarRow(
                title: name, line: clean(card.subtitle), artworkPath: card.artwork?.squareUrl ?? card.artworkPath,
                symbol: "music.mic", target: .open(.artist(name))
            )
        }
        return once(artists, limit: limit)
    }

    /// The profile's playlists in the Engine's order; an empty one is left out.
    public static func playlistRows(_ playlists: [Playlist], limit: Int = rowLimit) -> [CarRow] {
        let rows = playlists.compactMap { playlist -> CarRow? in
            let name = playlist.name.trimmingCharacters(in: .whitespacesAndNewlines)
            guard (playlist.itemCount ?? 0) > 0, !name.isEmpty else { return nil }
            return CarRow(
                title: name, line: PlaylistsLogic.tileLine(playlist), artworkPath: nil, symbol: "music.note.list",
                target: .open(.playlist(id: playlist.id, name: name))
            )
        }
        return once(rows, limit: limit)
    }

    /// Songs already known as queue entries (a playlist's or an album page's).
    public static func songRows(_ entries: [PlaybackQueueEntry], limit: Int = rowLimit) -> [CarRow] {
        let rows = entries.map { entry in
            CarRow(
                title: entry.title,
                line: PlayerText.join([entry.artist, entry.album]) ?? entry.subtitle,
                artworkPath: entry.artworkPath, symbol: "music.note", target: .play(entry)
            )
        }
        return once(rows, limit: limit)
    }

    /// What a press on a song or book starts: a song plays the songs of its list from there (so the car goes on by
    /// itself); an audiobook plays alone. Nil for a row that opens a list.
    public static func playRequest(_ rows: [CarRow], pressed: CarRow, source: String) -> ListPlayRequest? {
        guard let entry = pressed.entry else { return nil }
        if entry.kind != .music { return ListPlay.request([entry], source: nil) }
        let songs = rows.compactMap(\.entry).filter { $0.kind == .music }
        return ListPlay.request(songs, startingAt: entry.assetID, source: source)
    }

    private static func once(_ rows: [CarRow], limit: Int) -> [CarRow] {
        var files = Set<UUID>()
        var opened: [CarSource] = []
        let kept = rows.filter { row in
            switch row.target {
            case .play(let entry):
                return files.insert(entry.assetID).inserted
            case .open(let source):
                if opened.contains(source) { return false }
                opened.append(source)
                return true
            }
        }
        return Array(kept.prefix(max(0, limit)))
    }

    private static func clean(_ text: String?) -> String? {
        let value = text?.trimmingCharacters(in: .whitespacesAndNewlines)
        return value?.isEmpty == false ? value : nil
    }
}

/// The words of the car's states, the phone apps' own.
public enum CarWords {
    public static let rootTitle = "Library"
    public static let notPairedTitle = "Open Library on iPhone"
    public static let notPairedDetail = "Connect and pair this iPhone before using CarPlay."
    public static let loading = "Loading…"
    public static let offline = "Can't reach your Library server"
    public static let tryAgain = "Try again"
    public static let nothingHere = "Nothing here yet."
    public static let upNext = "Up Next"
    public static let nothingUpNext = "Nothing up next."
    public static let ok = "OK"

    public static func empty(_ source: CarSource) -> String {
        switch source {
        case .tab(.playlists): PlaylistsLogic.emptyList
        case .playlist: PlaylistsLogic.emptyPlaylist
        case .folder(.artists): ListenLogic.emptyArtists
        case .folder(.albums): ListenLogic.emptyAlbums
        case .folder(.songs), .album, .artist: ListenLogic.emptySongs
        default: nothingHere
        }
    }

    /// Why a list could not be read.
    public static func failure(_ error: Error, source: CarSource) -> String {
        if error is URLError {
            switch source {
            case .tab(.playlists), .playlist: return PlaylistsLogic.offlineList
            default: return offline
            }
        }
        if case .playlist = source { return PlaylistsLogic.errorMessage(error) }
        return listErrorMessage(error)
    }
}

extension TuvimaAPIClient {
    /// The rows of one car list, read through routes the phone already uses.
    public func carRows(_ source: CarSource, limit: Int = CarLists.rowLimit) async throws -> [CarRow] {
        switch source {
        case .tab(.continueListening):
            return CarLists.rows(try await continuePage(lane: "listen").shelves.flatMap(\.items), limit: limit)
        case .tab(.music):
            return Array(CarLists.musicFolders.prefix(max(0, limit)))
        case .tab(.audiobooks):
            let query = BrowseQuery(lane: "listen", mediaType: "Audiobook", sort: "newest", limit: CarLists.rowLimit)
            return CarLists.rows(try await browsePage(query).cards, limit: limit)
        case .tab(.playlists):
            return CarLists.playlistRows(try await playlistsPage().items, limit: limit)
        case .folder(.recentlyPlayed):
            let page: DisplayPage = try await get(
                ClientRoutes.browse(BrowseQuery(lane: "listen", mediaType: "Music", grouping: "home"))
            )
            let shelf = page.shelves.first { $0.key == CarLists.recentlyPlayedShelf }
            return CarLists.rows(shelf?.items ?? [], limit: limit)
        case .folder(.artists):
            return CarLists.artistRows(try await carShelf(CarLists.artistsShelf), limit: limit)
        case .folder(.albums):
            return CarLists.rows(try await carShelf(CarLists.albumsShelf), limit: limit)
        case .folder(.songs):
            return CarLists.rows(try await carSongs(artist: nil), limit: limit)
        case .artist(let name):
            let songs = try await carSongs(artist: name).filter { ListenLogic.isByArtist($0, artist: name) }
            return CarLists.rows(songs, limit: limit)
        case .album(let entityType, let id, _):
            let answer = try await detailAnswer(entityType: entityType, id: id)
            let target = DetailPlayTarget.resolve(
                assetID: nil, groups: answer.listing.groups, title: answer.page.title,
                artist: answer.page.subtitle, artworkPath: answer.page.posterPath
            )
            if case .songs(let songs) = target { return CarLists.songRows(songs, limit: limit) }
            return []
        case .playlist(let id, _):
            let songs = try await playlistSongsPage(id, limit: CarLists.rowLimit).items
            return CarLists.songRows(songs.compactMap(PlaylistsLogic.entry), limit: limit)
        }
    }

    /// A playlist has no picture of its own: its first song's cover is the row's.
    public func carPlaylistCover(_ id: UUID) async throws -> String? {
        let songs = try await playlistSongsPage(id, limit: PlaylistsLogic.coverRead).items
        return PlaylistsLogic.coverLayout(mosaic: false, songCovers: songs.map(\.coverUrl)).first
    }

    private func carSongs(artist: String?) async throws -> [DisplayCard] {
        var query = ListenLogic.songsQuery(search: nil, sort: .title, artist: artist, offset: 0)
        query.limit = CarLists.rowLimit
        return try await browsePage(query).cards
    }

    private func carShelf(_ key: String) async throws -> [DisplayCard] {
        do {
            let page: DisplayShelfPage = try await get(ClientRoutes.listenShelf(key, limit: CarLists.rowLimit))
            return page.shelf.items
        } catch TuvimaClientError.http(404, _) {
            // The Engine has no such shelf when there is nothing to put on it.
            return []
        }
    }
}

// MARK: Now playing

/// The extra buttons on CarPlay's Now playing card. The system draws the cover, the lines, the timeline and the
/// transport from the same information and commands as the lock screen.
public enum CarButtonKind: Equatable, Sendable {
    case shuffle, repeatMode, previousChapter, speed, nextChapter
}

public struct CarButton: Equatable, Sendable {
    public let kind: CarButtonKind
    public let enabled: Bool
    public let selected: Bool

    public init(_ kind: CarButtonKind, enabled: Bool = true, selected: Bool = false) {
        self.kind = kind
        self.enabled = enabled
        self.selected = selected
    }
}

public struct CarNowPlayingState: Equatable, Sendable {
    public let buttons: [CarButton]
    public let upNext: Bool

    public static let hidden = CarNowPlayingState(buttons: [], upNext: false)

    public init(buttons: [CarButton], upNext: Bool) {
        self.buttons = buttons
        self.upNext = upNext
    }
}

public enum CarNowPlaying {
    /// Music has Shuffle and Repeat. An audiobook has Speed in their place, between Previous and Next chapter when
    /// the book has chapters (dimmed in place when there is none that way). A hidden card (a locked Vault item) and
    /// a video have nothing.
    public static func state(
        kind: PlaybackKind?, visible: Bool, shuffled: Bool, repeatChoice: RepeatChoice, hasChapters: Bool,
        canPrevious: Bool, canNext: Bool, hasUpcoming: Bool
    ) -> CarNowPlayingState {
        guard visible else { return .hidden }
        switch kind {
        case .music:
            return CarNowPlayingState(
                buttons: [CarButton(.shuffle, selected: shuffled), CarButton(.repeatMode, selected: repeatChoice != .off)],
                upNext: true
            )
        case .audiobook:
            let speed = CarButton(.speed)
            let buttons = hasChapters
                ? [CarButton(.previousChapter, enabled: canPrevious), speed, CarButton(.nextChapter, enabled: canNext)]
                : [speed]
            return CarNowPlayingState(buttons: buttons, upNext: hasUpcoming)
        default:
            return .hidden
        }
    }

    /// In the car an audiobook's transport shows Back and Forward, so the system's previous and next track commands
    /// are off there (the chapters have their own buttons). Everything else keeps the lock screen's commands.
    public static func allowsTrackCommands(kind: PlaybackKind?, inCar: Bool) -> Bool {
        !(inCar && kind == .audiobook)
    }

    /// The artist and album lines the car draws apart for a song; anything else keeps the card's second line.
    public static func lines(_ item: PlaybackQueueEntry, line2: String?) -> (artist: String?, album: String?) {
        guard item.kind == .music, let artist = item.artist, !artist.isEmpty else { return (line2, nil) }
        return (artist, item.album)
    }

    /// The contract's preset after the speed now set: the next one up, then round to the first.
    public static func nextSpeed(_ current: Double) -> Double {
        let now = PlaybackSpeed.clamp(current)
        return PlaybackSpeed.presets.first { $0 > now + 0.0001 } ?? PlaybackSpeed.presets[0]
    }
}
