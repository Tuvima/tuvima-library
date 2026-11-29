import Foundation

// The Listen section (Songs, Albums, Artists, Audiobooks, Playlists, Favorites), the play-queue rules its lists use,
// the Home hero card, Recently added, View's People and Places, and the search rows. The words and rules are the
// Android phone app's (`ListenLogic.kt`, `QueueOrder.kt`, `HomeHero.kt`, `RecentlyAdded.kt`, `ViewDiscovery.kt`,
// `SearchLogic.kt`). Pure rules; nothing here draws anything.

// MARK: Listen

public enum ListenTab: String, CaseIterable, Identifiable, Sendable {
    case songs = "Songs", albums = "Albums", artists = "Artists"
    case audiobooks = "Audiobooks", playlists = "Playlists", favorites = "Favorites"

    public var id: String { rawValue }
}

/// The sorts the Songs list offers (the browse route's own values).
public enum SongSort: String, CaseIterable, Identifiable, Sendable {
    case title, newest, artist = "creator"

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .title: return "A-Z"
        case .newest: return "Newest"
        case .artist: return "Artist"
        }
    }
}

public enum ListenLogic {
    public static let songsPage = 48
    public static let shelfPage = 24
    public static let favoritesPage = 200
    public static let favoritesMaxPages = 10

    public static let searchSongs = "Search songs"
    public static let heartAdd = "Add to Favorites"
    public static let heartRemove = "Remove from Favorites"
    public static let couldNotChange = "Favorites could not be changed. Try again."
    public static let emptySongs = "No songs yet."
    public static let emptyAlbums = "No albums yet."
    public static let emptyArtists = "No artists yet."
    public static let emptyFavorites = "No favorites yet. Press the heart on a song to add it here."
    public static let noMatches = "No songs match that search."
    public static let songsSource = "Songs"
    public static let favoritesSource = "Favorites"

    public static func songsQuery(search: String?, sort: SongSort, artist: String?, offset: Int) -> BrowseQuery {
        let text = search?.trimmingCharacters(in: .whitespacesAndNewlines)
        let name = artist?.trimmingCharacters(in: .whitespacesAndNewlines)
        return BrowseQuery(
            lane: "listen",
            mediaType: "Music",
            search: text?.isEmpty == false ? text : nil,
            creators: name?.isEmpty == false ? [name ?? ""] : [],
            sort: sort.rawValue,
            offset: offset,
            limit: songsPage
        )
    }

    public static func favoritesQuery(offset: Int) -> BrowseQuery {
        BrowseQuery(lane: "listen", mediaType: "Music", status: "favorite", offset: offset, limit: favoritesPage)
    }

    /// A single song (a work of Music), as opposed to an album, artist or collection card.
    public static func isSong(_ card: DisplayCard) -> Bool {
        card.mediaType.caseInsensitiveCompare("Music") == .orderedSame && card.groupingType?.lowercased() == "work"
    }

    /// The Engine's creator filter also matches names that share a comma-separated part, so the card is checked again.
    public static func isByArtist(_ card: DisplayCard, artist: String) -> Bool {
        let name = (card.listMetadata?.artist ?? card.subtitle)?.trimmingCharacters(in: .whitespaces) ?? ""
        return name.caseInsensitiveCompare(artist.trimmingCharacters(in: .whitespaces)) == .orderedSame
    }

    public static func songKey(_ card: DisplayCard) -> SavedKey { SavedKey(.song, (card.workId ?? card.id).uuidString) }

    /// The saved list once it is read, otherwise the Engine's own flag on the card.
    public static func isHearted(_ card: DisplayCard, saved: SavedSet?) -> Bool {
        if let saved { return saved.contains(songKey(card)) }
        return card.flags?.isFavorite == true
    }

    public static func heartLabel(_ hearted: Bool) -> String { hearted ? heartRemove : heartAdd }

    /// "Artist · Album"; whichever is missing is left out and a repeat is not shown twice.
    public static func songLine(_ card: DisplayCard) -> String {
        joinedDistinct([card.listMetadata?.artist ?? card.subtitle, card.listMetadata?.album])
    }

    public static func songLength(_ card: DisplayCard) -> String {
        card.listMetadata?.duration?.trimmingCharacters(in: .whitespaces) ?? ""
    }

    /// "1 song" / "1,204 songs"; empty while nothing has loaded.
    public static func songCountText(_ total: Int) -> String {
        total <= 0 ? "" : "\(grouped(total)) \(total == 1 ? "song" : "songs")"
    }

    /// The hearted songs in the person's own order (the saved list carries it); unknown songs keep their place at the end.
    public static func orderFavorites(_ cards: [DisplayCard], saved: [SavedItem]) -> [DisplayCard] {
        var order: [String: Int] = [:]
        for (index, item) in saved.filter({ $0.key.kind == .song }).enumerated() { order[item.key.id] = index }
        return cards.enumerated()
            .sorted { left, right in
                let a = order[songKey(left.element).id] ?? Int.max
                let b = order[songKey(right.element).id] ?? Int.max
                return a == b ? left.offset < right.offset : a < b
            }
            .map(\.element)
    }
}

/// Joins the parts that are there with " · ", trimmed, each once.
func joinedDistinct(_ parts: [String?]) -> String {
    var seen = Set<String>()
    return parts.compactMap { $0?.trimmingCharacters(in: .whitespacesAndNewlines) }
        .filter { !$0.isEmpty && seen.insert($0).inserted }
        .joined(separator: " · ")
}

/// Adds a page to what is shown, dropping a row that arrives twice.
public func mergedByID<Element: Identifiable>(_ shown: [Element], _ incoming: [Element]) -> [Element] {
    var seen = Set(shown.map(\.id))
    return shown + incoming.filter { seen.insert($0.id).inserted }
}

// MARK: Play queues

/// What a Play press asks the player for.
public struct ListPlayRequest: Equatable, Sendable {
    public let entries: [PlaybackQueueEntry]
    public let startIndex: Int
    public let source: String?
    public let shuffled: Bool
}

public enum ListPlay {
    /// The longest queue one press hands over.
    public static let maxTracks = 100
    public static let play = "Play"
    public static let shuffle = "Shuffle"

    /// The songs from `startIndex` in order, cut at `maxTracks` around the start, each file once. Nil when empty.
    public static func request(
        _ entries: [PlaybackQueueEntry],
        startingAt assetID: UUID? = nil,
        source: String?,
        shuffled: Bool = false
    ) -> ListPlayRequest? {
        var seen = Set<UUID>()
        var kept = entries.filter { seen.insert($0.assetID).inserted }
        if kept.isEmpty { return nil }
        var start = assetID.flatMap { id in kept.firstIndex { $0.assetID == id } } ?? 0
        if kept.count > maxTracks {
            let from = min(start, kept.count - maxTracks)
            kept = Array(kept[from..<(from + maxTracks)])
            start -= from
        }
        let name = source?.trimmingCharacters(in: .whitespacesAndNewlines)
        return ListPlayRequest(entries: kept, startIndex: start, source: name?.isEmpty == false ? name : nil, shuffled: shuffled)
    }

    /// Shuffle: a list longer than one queue holds is cut to a random `maxTracks` of its songs, kept in list order.
    public static func shuffledRequest<Generator: RandomNumberGenerator>(
        _ entries: [PlaybackQueueEntry],
        source: String?,
        using generator: inout Generator
    ) -> ListPlayRequest? {
        var picked = entries
        if entries.count > maxTracks {
            picked = entries.indices.shuffled(using: &generator).prefix(maxTracks).sorted().map { entries[$0] }
        }
        return request(picked, source: source, shuffled: true)
    }

    public static func shuffledRequest(_ entries: [PlaybackQueueEntry], source: String?) -> ListPlayRequest? {
        var generator = SystemRandomNumberGenerator()
        return shuffledRequest(entries, source: source, using: &generator)
    }

    /// A song card as a queue entry; nil when the card names no file.
    public static func entry(_ card: DisplayCard) -> PlaybackQueueEntry? {
        guard let asset = card.playableAssetID else { return nil }
        let line = ListenLogic.songLine(card)
        return PlaybackQueueEntry(
            assetID: asset,
            title: card.title,
            subtitle: line.isEmpty ? nil : line,
            artworkPath: card.artwork?.squareUrl ?? card.artworkPath,
            kind: .music,
            durationSeconds: seconds(card.listMetadata?.duration),
            workID: card.workId,
            artist: card.listMetadata?.artist,
            album: card.listMetadata?.album
        )
    }

    /// What the player treats a title of this media or entity type as.
    public static func kind(forType type: String) -> PlaybackKind {
        let value = type.lowercased()
        if value.contains("audiobook") { return .audiobook }
        if value.contains("music") || value.contains("song") || value.contains("track") || value.contains("album") {
            return .music
        }
        if value.contains("episode") || value.contains("tv") || value.contains("show") { return .episode }
        return .film
    }

    /// "3:41" or "1:01:40" in seconds.
    public static func seconds(_ text: String?) -> Double? {
        guard let text else { return nil }
        let parts = text.trimmingCharacters(in: .whitespaces).split(separator: ":", omittingEmptySubsequences: false)
        guard (2...3).contains(parts.count) else { return nil }
        var total = 0.0
        for part in parts {
            guard let value = Double(part) else { return nil }
            total = total * 60 + value
        }
        return total
    }
}

// MARK: Home hero card

/// One slide of the Home hero: the same card shape every screen opens, its eyebrow and, for the "Recently added music"
/// slide, the newest covers.
public struct HeroSlide: Identifiable, Sendable {
    public var id: UUID { card.id }
    public let card: DisplayCard
    public let eyebrow: String?
    public let collageUrls: [String]

    /// The collage stands for all the new music: it never opens, saves or plays the one album it was built from.
    public var isCollage: Bool { !collageUrls.isEmpty }
    public var metaLine: String { isCollage ? "" : HomeHeroLogic.metaLine(card) }
}

public struct HeroPrimary: Equatable, Sendable {
    public let label: String
    /// Set when the button plays something.
    public let assetID: UUID?
    public let opensMusic: Bool
}

/// What Home draws from `GET /api/v1/display/home`: the shelves and the hero slides (`spotlights`, else `hero`).
public struct HomeAnswer: Decodable, Sendable {
    public let page: DisplayPage
    public let heroes: [HeroSlide]

    private struct Slide: Decodable {
        let slide: HeroSlide?

        private enum CodingKeys: String, CodingKey { case eyebrow, collageUrls }

        init(from decoder: Decoder) throws {
            // A slide that cannot be read is skipped rather than failing Home.
            guard let card = try? DisplayCard(from: decoder), !card.title.isEmpty,
                  let extra = try? decoder.container(keyedBy: CodingKeys.self) else {
                slide = nil
                return
            }
            slide = HeroSlide(
                card: card,
                eyebrow: try? extra.decodeIfPresent(String.self, forKey: .eyebrow),
                collageUrls: (try? extra.decodeIfPresent([String].self, forKey: .collageUrls)) ?? []
            )
        }
    }

    private enum CodingKeys: String, CodingKey { case spotlights, hero }

    public init(from decoder: Decoder) throws {
        page = try DisplayPage(from: decoder)
        let container = try decoder.container(keyedBy: CodingKeys.self)
        var sources = (try container.decodeIfPresent([Slide].self, forKey: .spotlights)) ?? []
        if sources.isEmpty, let hero = try container.decodeIfPresent(Slide.self, forKey: .hero) { sources = [hero] }
        var seen = Set<UUID>()
        heroes = Array(sources.compactMap(\.slide).filter { seen.insert($0.id).inserted }.prefix(HomeHeroLogic.maxSlides))
    }
}

public enum HomeHeroLogic {
    public static let maxSlides = 5
    public static let openMusic = "Open music"
    public static let openDetails = "Details"
    public static let play = "Play"
    public static let resume = "Resume"
    public static let emptyHome = "Nothing to show yet. Your library is empty or still being prepared."

    /// The first facts (year, rating, length), else the subtitle.
    public static func metaLine(_ card: DisplayCard) -> String {
        let facts = card.facts.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        if !facts.isEmpty { return facts.prefix(3).joined(separator: " · ") }
        return card.subtitle?.trimmingCharacters(in: .whitespaces) ?? ""
    }

    /// A title with a file to play says Resume part-way through, otherwise Play. Anything else opens its details.
    public static func primary(_ slide: HeroSlide) -> HeroPrimary {
        if slide.isCollage { return HeroPrimary(label: openMusic, assetID: nil, opensMusic: true) }
        let action = slide.card.actions.first {
            ["playasset", "playalbum"].contains($0.type.lowercased()) && $0.assetId != nil
        }
        guard let action else { return HeroPrimary(label: openDetails, assetID: nil, opensMusic: false) }
        let label = action.label.lowercased()
        let resuming = showsProgress(slide.card) || label.contains("resume") || label.contains("continue")
        return HeroPrimary(label: resuming ? resume : play, assetID: action.assetId, opensMusic: false)
    }

    public static func showsProgress(_ card: DisplayCard) -> Bool {
        guard let percent = card.progress?.percent else { return false }
        return percent > 0 && percent < 99.5
    }

    public static func dotLabel(_ index: Int, count: Int, title: String) -> String {
        "Show featured item \(index + 1) of \(count): \(title)"
    }

    /// Home's rows: Continue first, then My List (when it has titles), then the other shelves. The Engine's own
    /// Continue and My List shelves are dropped so neither shows twice.
    public static func shelves(continuing: [DisplayShelf], home: [DisplayShelf], myList: [DisplayCard]) -> [DisplayShelf] {
        var rows: [DisplayShelf] = []
        if let first = continuing.first(where: { !$0.items.isEmpty }) {
            rows.append(DisplayShelf(key: "continue", title: MyListLogic.continueTitle, items: first.items))
        }
        if !myList.isEmpty { rows.append(DisplayShelf(key: "my-list", title: MyListLogic.title, items: myList)) }
        return rows + home.filter { $0.key != "continue" && $0.key != "my-list" && !$0.items.isEmpty }
    }
}

// MARK: Recently added

/// One page of `GET /api/v1/display/recent`: the catalogue cards (a personal photo stays in View).
public struct RecentPage: Decodable, Sendable {
    private struct Item: Decodable { let catalogue: DisplayCard? }

    private let items: [Item]
    public let nextCursor: String?
    public let hasMore: Bool?
    public let availableTypes: [String]?

    public var cards: [DisplayCard] { items.compactMap(\.catalogue) }
}

public enum RecentlyAddedLogic {
    public static let title = "Recently added"
    public static let empty = "Nothing has been added yet."
    public static let all = "All"

    public struct Chip: Identifiable, Equatable, Sendable {
        public var id: String { value }
        public let value: String
        public let label: String
    }

    /// Watch, Read, Listen for the types that have something; none when fewer than two.
    public static func typeChips(_ available: [String]?) -> [Chip] {
        let chips = [Chip(value: "watch", label: "Watch"), Chip(value: "read", label: "Read"), Chip(value: "listen", label: "Listen")]
            .filter { chip in available?.contains { $0.caseInsensitiveCompare(chip.value) == .orderedSame } == true }
        return chips.count >= 2 ? chips : []
    }
}

// MARK: View: People and Places

public struct ViewDiscoveryCapability: Decodable, Sendable {
    public let state: String?
    public let hasIndexedData: Bool?
    public let message: String?
}

public struct ViewPerson: Decodable, Identifiable, Hashable, Sendable {
    public var id: String { key }
    public let key: String
    public let displayName: String?
    public let assetCount: Int?
    public let representativeAssetId: UUID?
}

public struct ViewPlace: Decodable, Identifiable, Hashable, Sendable {
    public var id: String { key }
    public let key: String
    public let name: String?
    public let latitude: Double?
    public let longitude: Double?
    public let assetCount: Int?
    public let representativeAssetId: UUID?
}

public struct ViewPeoplePage: Decodable, Sendable {
    public let items: [ViewPerson]
    public let nextCursor: String?
    public let hasMore: Bool?
    public let capability: ViewDiscoveryCapability?
}

public struct ViewPlacesPage: Decodable, Sendable {
    public let items: [ViewPlace]
    public let nextCursor: String?
    public let hasMore: Bool?
    public let capability: ViewDiscoveryCapability?
}

public enum ViewDiscoveryLogic {
    public static let pageSize = 48
    public static let emptyPeople = "No people yet. Names you add or review in your photos show up here."
    public static let emptyPlaces = "No places yet. Photos with a location show up here."
    public static let noPersonItems = "No photos or videos for this person yet."
    public static let noPlaceItems = "No photos or videos for this place yet."

    public static func countText(_ count: Int) -> String {
        count == 1 ? "1 photo or video" : "\(grouped(count)) photos and videos"
    }

    public static func name(_ person: ViewPerson) -> String {
        let value = person.displayName?.trimmingCharacters(in: .whitespaces) ?? ""
        return value.isEmpty ? "Unnamed person" : value
    }

    public static func name(_ place: ViewPlace) -> String {
        let value = place.name?.trimmingCharacters(in: .whitespaces) ?? ""
        return value.isEmpty ? "Unnamed place" : value
    }

    /// The Engine's own explanation when it gave one, otherwise the fixed line.
    public static func emptyText(_ capability: ViewDiscoveryCapability?, fallback: String) -> String {
        let message = capability?.message?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return message.isEmpty ? fallback : message
    }
}

// MARK: Search

public struct SearchRowGroup: Identifiable, Sendable {
    public var id: String { key }
    public let key: String
    public let title: String
    public let results: [SearchResult]
}

public enum SearchLogic {
    public static let minQueryLength = 2
    public static let resultLimit = 24
    public static let placeholder = "Search your library"
    public static let cancel = "Cancel"
    public static let topResult = "Top result"
    public static let hint = "Find movies, shows, books, comics, music and audiobooks you own."
    public static let clear = "Clear search"

    public static func queryToSend(_ typed: String) -> String? {
        let text = typed.trimmingCharacters(in: .whitespacesAndNewlines)
        return text.count >= minQueryLength ? text : nil
    }

    public static func noResults(_ query: String) -> String {
        "No results for “\(query.trimmingCharacters(in: .whitespacesAndNewlines))”."
    }

    private static func isPlaylist(_ result: SearchResult) -> Bool {
        result.entityType.lowercased().contains("playlist")
            || (result.mediaType ?? "").lowercased().contains("playlist")
            || result.detailRoute.lowercased().contains("/playlist")
    }

    /// The playlist a hit opens, when it is one of the profile's own.
    public static func playlistID(_ result: SearchResult) -> UUID? {
        isPlaylist(result) ? PlaylistsLogic.id(fromRoute: result.detailRoute) : nil
    }

    /// The line under a hit's title: subtitle or creator, creator, year, each once.
    public static func line(_ result: SearchResult) -> String {
        joinedDistinct([result.subtitle ?? result.creator, result.creator, result.year])
    }

    /// The top result under its own heading, then each kind under its heading. A title shows once, a kind left with
    /// nothing is not drawn, and a built-in list (which this app cannot open) is left out.
    public static func groups(_ response: SearchResponse) -> [SearchRowGroup] {
        var seen = Set<String>()
        func fresh(_ results: [SearchResult]) -> [SearchResult] {
            results.filter { result in
                if result.title.isEmpty || (isPlaylist(result) && playlistID(result) == nil) { return false }
                return seen.insert("\(result.entityType.lowercased()):\(result.id)").inserted
            }
        }
        var groups: [SearchRowGroup] = []
        if let top = response.topResult {
            let rows = fresh([top])
            if !rows.isEmpty { groups.append(SearchRowGroup(key: "top-result", title: topResult, results: rows)) }
        }
        for section in response.sections {
            let rows = fresh(section.results)
            if !rows.isEmpty {
                groups.append(SearchRowGroup(
                    key: section.key,
                    title: section.title.isEmpty ? "Results" : section.title,
                    results: rows
                ))
            }
        }
        return groups
    }
}

// MARK: Failed reads

/// Plain words for a failed read, as the Android app says them.
public func listErrorMessage(_ error: Error) -> String {
    if case TuvimaClientError.http(404, _) = error { return "That item is not available." }
    return error.localizedDescription
}
