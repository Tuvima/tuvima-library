import Foundation

// The Apple TV browse screens without a view: the words and rows of the Android TV app (`MainActivity.kt`), so both
// televisions show the same pages, and what the player needs from a details answer.

public enum TVWords {
    public static let connectTitle = "LIBRARY"
    public static let connectHint = "Enter the HTTPS address shown in Settings → Network & Remote Access."
    public static let addressField = "Dashboard address"
    public static let addressPlaceholder = "https://library.example"
    public static let allowPhotos = "Allow access to my photos and videos (optional)"
    public static let pairTitle = "PAIR THIS TELEVISION"
    public static let pairOpen = "On a signed-in browser, open:"
    public static let pairWaiting = "Waiting for approval…"
    public static let pairExpired = "The pairing code expired."
    public static let connecting = "Connecting to Library…"
    public static let loadingLibrary = "Loading your library…"
    public static let errorTitle = "Library needs attention"
    public static let connectAgain = "Connect again"
    public static let tryAgain = "Try again"
    public static let anotherAddress = "Use another address"
    public static let somethingWrong = "Something went wrong."
    public static let settings = "Settings"
    public static let settingsLine = "These choices are kept on this Apple TV only."
    public static let matchFrameRate = "Match frame rate and resolution"
    public static let matchFrameRateLine =
        "Asks the Apple TV to show films at their own speed. The screen may go dark for a moment when a film starts."
    public static let moreFailed = "Could not load more. Move along the row to try again."
    public static let search = "Search"
    public static let collections = "Collections"
    public static let collectionsLine = "Shows, series, collections and lists from your library"
    public static let view = "View"
    public static let viewLine = "Your photos and videos, newest first"
    public static let video = "VIDEO"
    public static let play = "PLAY"
    public static let universe = "UNIVERSE"
    public static let more = "MORE"
    public static let previous = "PREVIOUS"
    public static let next = "NEXT"
    public static let lanes = ["watch", "read", "listen"]
    /// What the app asks for at pairing; the photo scopes are added only when the person ticks the box.
    public static let scopes =
        "library.read artwork.read progress.read progress.write queue.read queue.write playback.read playback.write"

    public static func noResults(_ query: String) -> String { "No results for “\(query)”." }
}

/// A title to open: a Details route's pair, and the file to play when the card that was pressed named one.
public struct TVDetailTarget: Hashable, Sendable {
    public let entityType: String
    public let id: UUID
    public let playableAssetID: UUID?

    public init(entityType: String, id: UUID, playableAssetID: UUID? = nil) {
        self.entityType = entityType
        self.id = id
        self.playableAssetID = playableAssetID
    }

    public init(card: DisplayCard) {
        let target = cardDetailTarget(card)
        self.init(entityType: target.entityType, id: target.id, playableAssetID: card.playAssetID)
    }
}

public struct TVSearchRow: Identifiable, Equatable, Sendable {
    public var id: String { "\(entityType):\(entityID.uuidString)" }
    public let entityType: String
    public let entityID: UUID
    public let title: String
    public let subtitle: String?
}

public enum TVBrowse {
    /// Home: Continue first (from /display/continue), then the Home shelves that have something in them.
    public static func homeShelves(_ home: DisplayPage, continuing: DisplayPage?) -> [DisplayShelf] {
        var shelves = home.shelves.filter { $0.key != "continue" && !$0.items.isEmpty }
        if let first = continuing?.shelves.first(where: { !$0.items.isEmpty }) {
            shelves.insert(DisplayShelf(key: "continue", title: "Continue", subtitle: first.subtitle, items: first.items), at: 0)
        }
        return shelves
    }

    /// One column of results in the Engine's section order, each title once.
    public static func searchRows(_ response: SearchResponse) -> [TVSearchRow] {
        var seen = Set<String>()
        return response.sections.flatMap(\.results).compactMap { result in
            let target = result.detailTarget ?? (result.entityType, result.id)
            let row = TVSearchRow(
                entityType: target.entityType, entityID: target.id, title: result.title,
                subtitle: result.subtitle?.isEmpty == false ? result.subtitle : nil
            )
            return seen.insert(row.id).inserted ? row : nil
        }
    }
}

/// Smaller Home rows for the Apple TV app (spec tv-speed-and-remote-navigation, D7). Home asks the Engine for `pageSize` cards a
/// row; a row the Engine cut says `hasMore`, and the rest is read a page at a time as the person nears the end of it.
public enum TVRowPaging {
    /// Cards per Home row on first paint, and per page after that.
    public static let pageSize = 12
    /// The next page is read once a tile this close to the last loaded card is drawn.
    public static let prefetch = 4

    /// True when the tile at `index` of a row holding `count` loaded cards is near enough to the end to read the next page:
    /// the Engine said the row has more, and no page is already coming.
    public static func shouldLoadMore(index: Int, count: Int, hasMore: Bool, loading: Bool) -> Bool {
        hasMore && !loading && count > 0 && index >= 0 && count - 1 - index <= prefetch
    }

    /// The row with `page` added at its end. Cards are appended as they come, so the next page is always asked for by the
    /// number of cards the row holds, which is what the Engine's shelf route counts. A page with no cards ends the row, so a
    /// row that ends early never asks again.
    public static func merge(_ shelf: DisplayShelf, page: DisplayShelfPage) -> DisplayShelf {
        DisplayShelf(
            key: shelf.key, title: shelf.title, subtitle: shelf.subtitle,
            items: shelf.items + page.shelf.items, seeAllRoute: shelf.seeAllRoute,
            hasMore: (page.hasMore ?? false) && !page.shelf.items.isEmpty
        )
    }
}

/// "Match frame rate and resolution" on the Apple TV app (spec hdr-and-surround, D5 and WP5). When the person turns it on, a film
/// that is 24 frames a second asks the Apple TV to show 24 instead of 60 (tvOS picks the mode and the picture size from the
/// request, and the system's own Match Content settings still apply). Off until the person turns it on.
public enum TVDisplayMatch {
    /// Where the choice is kept: this Apple TV only, never sent to the Engine.
    public static let defaultsKey = "tv.matchFrameRate"
    /// Frame rates above this are not film or television rates; nothing is asked for.
    public static let maxFrameRate = 120.0

    /// The refresh rate to ask the screen for, or nil to leave the screen alone: the setting is off, what plays is not a picture,
    /// or the Engine did not give a usable frame rate.
    public static func requestedRate(enabled: Bool, isVideo: Bool, frameRate: Double?) -> Float? {
        guard enabled, isVideo, let frameRate, frameRate > 0, frameRate <= maxFrameRate else { return nil }
        return Float(frameRate)
    }
}

/// What a details answer says that the details page and the player need.
public struct TVDetail: Sendable {
    public let page: DetailPage
    /// The show an episode belongs to, when its own answer names it.
    public let showID: UUID?
    /// The Universe the title belongs to when its page can open; nil draws no Universe button.
    public let universeQID: String?

    public static func parse(_ data: Data) throws -> TVDetail {
        let page = try JSONDecoder().decode(DetailPage.self, from: data)
        let extra = try JSONDecoder().decode(Extra.self, from: data)
        let show = [extra.showId, extra.episodeContext?.showWorkId]
            .compactMap { $0?.trimmingCharacters(in: .whitespaces) }
            .first { !$0.isEmpty }
        let qid = extra.universeLink?.qid?.trimmingCharacters(in: .whitespaces)
        return TVDetail(page: page, showID: show.flatMap(UUID.init(uuidString:)), universeQID: qid?.isEmpty == false ? qid : nil)
    }

    private struct Extra: Decodable {
        let showId: String?
        let episodeContext: Context?
        let universeLink: Link?
        struct Context: Decodable { let showWorkId: String? }
        struct Link: Decodable { let qid: String? }
    }
}

// MARK: Starting the player

/// What a Play press hands to the player.
public struct TVPlayRequest: Equatable, Sendable {
    public let assetID: UUID
    public let title: String
    public let entityType: String
    public let entityID: UUID

    public init(assetID: UUID, title: String, entityType: String, entityID: UUID) {
        self.assetID = assetID
        self.title = title
        self.entityType = entityType
        self.entityID = entityID
    }
}

public enum TVPlayback {
    /// The show of the title being played: the show page itself, else what the episode's details name.
    public static func showID(_ request: TVPlayRequest, detail: TVDetail?) -> UUID? {
        OfflineLogic.isShowEntity(request.entityType) && request.entityType.lowercased() != "tvepisode"
            ? request.entityID : detail?.showID
    }

    /// The work bookmarks hang on: the episode's own work for a show, else the title's own id when the page is one
    /// playable title.
    public static func workID(_ request: TVPlayRequest, episode: ShowEpisode?, hasEpisodes: Bool) -> UUID? {
        if hasEpisodes { return episode?.workID }
        return ["tvshow", "collection"].contains(request.entityType.lowercased()) ? nil : request.entityID
    }

    /// The entry the lines of text and the system's Now playing card are built from.
    public static func entry(
        _ request: TVPlayRequest, kind: PlaybackKind, detail: TVDetail?, show: ShowEpisodes, assetID: UUID,
        workID: UUID?, duration: Double?
    ) -> PlaybackQueueEntry {
        let episode = show.find(assetID)
        let page = detail?.page
        let author = page?.previewContributors?
            .first { $0.primaryRole?.localizedCaseInsensitiveContains("author") == true }?.displayName
        let showTitle = show.showTitle ?? (kind == .episode ? page?.title : nil)
        let own = page?.title ?? request.title
        return PlaybackQueueEntry(
            assetID: assetID,
            title: episode.flatMap { $0.title.isEmpty ? nil : $0.title } ?? own,
            subtitle: page?.subtitle,
            artworkPath: ClientRoutes.serverPicturePath(episode?.stillPath ?? page?.posterPath)
                ?? ClientRoutes.assetCover(assetID),
            kind: kind,
            durationSeconds: duration,
            workID: workID,
            showTitle: showTitle,
            artist: kind == .music ? page?.subtitle : nil,
            author: kind == .audiobook ? (author ?? page?.subtitle) : nil,
            seasonNumber: episode?.season,
            episodeNumber: episode?.number,
            year: page?.facts?.year
        )
    }

    /// The big title at the bottom left: the show, the course or the film.
    public static func title(_ entry: PlaybackQueueEntry) -> String {
        entry.kind == .episode ? (entry.showTitle ?? entry.title) : entry.title
    }

    /// The one line under it. A song and a book show their second line; a video the contract's detail line.
    public static func line(_ entry: PlaybackQueueEntry, chapter: String? = nil, duration: Double?) -> String {
        if !entry.kind.isVideo { return LockScreen.line2(entry, chapter: chapter) ?? "" }
        let own = entry.kind == .film ? entry.title : entry.title == title(entry) ? "" : entry.title
        return PlayerText.videoDetailLine(entry, title: own, duration: duration)
    }

    /// The rating card at the top left, shown only when the Engine gives a content rating.
    public static func rating(contentRating: String?, episodeTitle: String?) -> String {
        guard let rating = contentRating?.trimmingCharacters(in: .whitespaces), !rating.isEmpty else { return "" }
        return PlayerText.join([rating, episodeTitle]) ?? rating
    }

    /// Whether a request for a picture, a stream or a subtitle file stays on the person's own server, so the device's
    /// sign-in may go with it.
    public static func isOwnServer(_ url: URL, origin: URL) -> Bool {
        TuvimaAPIClient.isOwnServer(url, origin: origin)
    }

    /// Repeat plays the one song again when it ends; there is no queue on a television.
    public static func replaysAtEnd(kind: PlaybackKind, repeatChoice: RepeatChoice) -> Bool {
        kind == .music && repeatChoice != .off
    }
}
