import Foundation

// My List: the profile's saved titles (`/api/v1/profile-state/saved`), the My List page's words and Select mode. The
// words and rules are the Android phone app's (`SavedItems.kt`, `MyListLogic.kt`, `MyListSelection.kt`). Pure rules.

/// What My List stores a title as. The raw value is the Engine's `ProfileEntityKind` number.
public enum SavedKind: Int, CaseIterable, Sendable {
    case movie = 0, tvShow, book, comic, audiobook, album, song, collection, playlist

    /// The name the `/saved/{entityKind}/{id}` routes accept.
    public var route: String { String(describing: self).lowercased() }

    /// Reads a number, or (being lenient) the kind's name.
    public static func fromText(_ text: String) -> SavedKind? {
        let value = text.trimmingCharacters(in: .whitespaces)
        if let number = Int(value) { return SavedKind(rawValue: number) }
        return allCases.first { $0.route.caseInsensitiveCompare(value) == .orderedSame }
    }
}

/// One saved title: its kind and the id My List knows it by (the show for an episode), kept in lower case.
public struct SavedKey: Hashable, Sendable {
    public let kind: SavedKind
    public let id: String

    public init(_ kind: SavedKind, _ id: String) {
        self.kind = kind
        self.id = id.trimmingCharacters(in: .whitespaces).lowercased()
    }
}

/// A saved title as the Engine returns it. `savedAt` is the Engine's own text, kept so Undo restores the original date.
public struct SavedItem: Sendable, Equatable {
    public let key: SavedKey
    public let savedAt: String?
    public let position: Int?

    public init(key: SavedKey, savedAt: String? = nil, position: Int? = nil) {
        self.key = key
        self.savedAt = savedAt
        self.position = position
    }
}

/// The Engine's list of saved titles; a row with an unknown kind or no id is skipped.
public struct SavedItemList: Decodable, Sendable {
    public let items: [SavedItem]

    private struct Row: Decodable {
        let item: SavedItem?

        private enum CodingKeys: String, CodingKey { case entityKind, entityId, savedAt, position }

        init(from decoder: Decoder) throws {
            let row = try decoder.container(keyedBy: CodingKeys.self)
            let kind: SavedKind?
            if let number = try? row.decode(Int.self, forKey: .entityKind) {
                kind = SavedKind(rawValue: number)
            } else {
                kind = (try? row.decode(String.self, forKey: .entityKind)).flatMap(SavedKind.fromText)
            }
            let id = (try? row.decode(String.self, forKey: .entityId)) ?? ""
            guard let kind, !id.isEmpty else {
                item = nil
                return
            }
            item = SavedItem(
                key: SavedKey(kind, id),
                savedAt: try? row.decodeIfPresent(String.self, forKey: .savedAt),
                position: try? row.decodeIfPresent(Int.self, forKey: .position)
            )
        }
    }

    public init(from decoder: Decoder) throws {
        var container = try decoder.unkeyedContainer()
        var read: [SavedItem] = []
        while !container.isAtEnd {
            if let item = try container.decode(Row.self).item { read.append(item) }
        }
        items = read
    }
}

public enum SavedLogic {
    /// Body of `POST /saved/remove`.
    public static func removeBody(_ keys: [SavedKey]) -> [String: Any] {
        ["items": keys.map { ["entityKind": $0.kind.rawValue, "entityId": $0.id] as [String: Any] }]
    }

    /// Body of `POST /saved/restore`: what a remove returned, with the original dates.
    public static func restoreBody(_ items: [SavedItem]) -> [String: Any] {
        ["items": items.map { item in
            [
                "entityKind": item.key.kind.rawValue,
                "entityId": item.key.id,
                "savedAt": item.savedAt.map { $0 as Any } ?? NSNull(),
                "position": item.position.map { $0 as Any } ?? NSNull(),
            ] as [String: Any]
        }]
    }

    /// The title a details route stands for, as My List stores it. Nil when My List holds no such kind from this app
    /// (a Series or curated collection, a playlist, a person, a photo). An episode is saved as its show.
    public static func key(entityType: String, id: String, showID: String? = nil) -> SavedKey? {
        let type = entityType.trimmingCharacters(in: .whitespaces).lowercased()
        if id.trimmingCharacters(in: .whitespaces).isEmpty { return nil }
        if type.contains("episode") {
            guard let showID, !showID.isEmpty else { return nil }
            return SavedKey(.tvShow, showID)
        }
        // A Series or a season holds titles; My List saves neither from here, whatever media word its name carries.
        if type.contains("series") || type.contains("season") { return nil }
        if type.contains("audiobook") { return SavedKey(.audiobook, id) }
        if type.contains("comic") { return SavedKey(.comic, id) }
        if type.contains("book") { return SavedKey(.book, id) }
        if type.contains("movie") { return SavedKey(.movie, id) }
        if type.contains("tv") || type.contains("show") { return SavedKey(.tvShow, id) }
        if type.contains("album") || type.contains("music") { return SavedKey(.album, id) }
        return nil
    }

    /// Where a card's details route points, as the saved rules read it: only a `/details/` route counts, then the
    /// card's collection, then its media type.
    static func target(of card: DisplayCard) -> (entityType: String, id: UUID) {
        for action in card.actions {
            if let url = action.webUrl, url.contains("/details/"), let target = detailTargetFromRoute(url) { return target }
        }
        if let collection = card.collectionId { return ("collection", collection) }
        return (detailEntityType(forMediaType: card.mediaType), card.workId ?? card.id)
    }

    /// The key a card's plus or tick works on, or nil for a card that gets none. A song is hearted from Listen, never
    /// saved to My List, unless the profile saved it as an album (a Music work card looks the same).
    public static func key(for card: DisplayCard, saved: SavedSet?) -> SavedKey? {
        if ListenLogic.isSong(card) {
            let key = SavedKey(.album, (card.workId ?? card.id).uuidString)
            return saved?.contains(key) == true ? key : nil
        }
        let target = target(of: card)
        if let key = key(entityType: target.entityType, id: target.id.uuidString) { return key }
        return saved?.key(forID: (card.collectionId ?? card.workId ?? card.id).uuidString)
    }
}

/// The saved titles as the screens need them. A value: each change returns the next state.
public struct SavedSet: Equatable, Sendable {
    private var keys: Set<SavedKey>

    public init(_ items: [SavedItem] = []) { keys = Set(items.map(\.key)) }

    public var count: Int { keys.count }
    public func contains(_ key: SavedKey) -> Bool { keys.contains(key) }

    public func adding(_ key: SavedKey) -> SavedSet {
        var next = self
        next.keys.insert(key)
        return next
    }

    public func removing(_ key: SavedKey) -> SavedSet {
        var next = self
        next.keys.remove(key)
        return next
    }

    /// The saved key with this id, for a group card whose kind the card alone does not say.
    public func key(forID id: String) -> SavedKey? {
        let wanted = id.trimmingCharacters(in: .whitespaces).lowercased()
        return wanted.isEmpty ? nil : keys.first { $0.id == wanted }
    }
}

// MARK: The My List page

/// The sorts the My List grid accepts, in the Dashboard's order.
public enum MyListSort: String, CaseIterable, Identifiable, Sendable {
    case added, title, year

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .added: return "Date added"
        case .title: return "Title"
        case .year: return "Release year"
        }
    }

    public static func fromWire(_ value: String?) -> MyListSort {
        MyListSort(rawValue: (value ?? "").trimmingCharacters(in: .whitespaces).lowercased()) ?? .added
    }
}

/// One kind chip: the Engine's own `type` filter option with its count.
public struct MyListKind: Decodable, Identifiable, Equatable, Sendable {
    public var id: String { value }
    public let value: String
    public let label: String
    public let count: Int
    public let selected: Bool?

    public init(value: String, label: String, count: Int, selected: Bool? = false) {
        self.value = value
        self.label = label
        self.count = count
        self.selected = selected
    }
}

/// One page of `GET /api/v1/display/grids/personal/my-list`.
public struct MyListPage: Decodable, Sendable {
    public struct Filter: Decodable, Sendable {
        public let key: String
        public let options: [MyListKind]?
    }

    public let items: [DisplayCard]
    public let totalCount: Int?
    public let hasMore: Bool?
    public let sort: String?
    public let filters: [Filter]?

    public var kinds: [MyListKind] {
        (filters?.first { $0.key == "type" }?.options ?? []).filter { !$0.value.isEmpty }
    }
}

public enum MyListLogic {
    public static let pageSize = 48
    public static let rowSize = 20
    /// How long an Undo line stays after a removal.
    public static let undoSeconds = 10

    public static let title = "My List"
    public static let add = "Add to My List"
    public static let remove = "Remove from My List"
    public static let all = "All"
    public static let sortBy = "Sort by"
    public static let removeFinished = "Remove finished"
    public static let nothingFinished = "Nothing finished yet"
    public static let continueTitle = "Continue"
    public static let emptyTitle = "Your list is empty"
    public static let emptyMessage = "Press + on any title to save it for later."
    public static let browseHome = "Browse Home"
    public static let couldNotLoad = "My List could not load"
    public static let couldNotChange = "My List could not be changed. Try again."
    public static let undo = "Undo"
    public static let moreActions = "More actions for My List"

    /// The kinds worth a chip: those with something in them, and the picked one even when it has emptied.
    public static func visibleKinds(_ kinds: [MyListKind]) -> [MyListKind] {
        kinds.filter { $0.count > 0 || $0.selected == true }
    }

    /// With one kind saved there is nothing to narrow, so the chip row is hidden.
    public static func showsChips(_ kinds: [MyListKind]) -> Bool { visibleKinds(kinds).count >= 2 }

    public static func allCount(_ kinds: [MyListKind], total: Int) -> Int {
        kinds.isEmpty ? total : kinds.reduce(0) { $0 + $1.count }
    }

    /// "1 title" or "12 titles"; with a kind picked, "9 movies", "4 TV shows", "1 album".
    public static func countText(_ total: Int, pickedKind: String?) -> String {
        if total < 0 { return "" }
        let one = total == 1
        let word: String
        switch (pickedKind ?? "").trimmingCharacters(in: .whitespaces).lowercased() {
        case "": word = one ? "title" : "titles"
        case "movie": word = one ? "movie" : "movies"
        case "tv": word = one ? "TV show" : "TV shows"
        case "video": word = one ? "video" : "videos"
        case "book": word = one ? "book" : "books"
        case "comic": word = one ? "comic" : "comics"
        case "audiobook": word = one ? "audiobook" : "audiobooks"
        case "music": word = one ? "album" : "albums"
        case "playlist": word = one ? "playlist" : "playlists"
        default: word = one ? "collection" : "collections"
        }
        return "\(grouped(total)) \(word)"
    }

    public static func removedText(_ count: Int) -> String {
        count == 1 ? "Removed from My List." : "\(grouped(count)) titles removed from My List."
    }
}

/// "1,204", the way the Dashboard writes a count (US English).
public func grouped(_ value: Int) -> String {
    value.formatted(.number.locale(Locale(identifier: "en_US")))
}

/// Select mode: tick several saved titles, then Remove them in one go.
public struct MyListSelection: Equatable, Sendable {
    public private(set) var isActive: Bool
    public private(set) var ids: Set<UUID>

    public static let off = MyListSelection(isActive: false, ids: [])

    public static let select = "Select"
    public static let cancel = "Cancel"
    public static let selectAll = "Select all"
    public static let clear = "Clear"
    public static let remove = "Remove"
    public static let prompt = "Select titles"
    public static let nothingToRemove = "These titles can't be removed from here. Open one to change it."
    public static let selectedMark = "Selected"
    public static let notSelectedMark = "Not selected"

    public var count: Int { ids.count }
    public var canRemove: Bool { isActive && !ids.isEmpty }
    public var label: String { ids.isEmpty ? Self.prompt : "\(grouped(ids.count)) selected" }

    public func started() -> MyListSelection { isActive ? self : MyListSelection(isActive: true, ids: []) }

    public func toggled(_ id: UUID) -> MyListSelection {
        guard isActive else { return self }
        return MyListSelection(isActive: true, ids: ids.symmetricDifference([id]))
    }

    public func selectingAll(_ shown: [UUID]) -> MyListSelection {
        isActive ? MyListSelection(isActive: true, ids: Set(shown)) : self
    }

    public func cleared() -> MyListSelection { isActive ? MyListSelection(isActive: true, ids: []) : self }

    /// Drops ticks for cards no longer shown, so the count and Remove never name a title that is gone.
    public func retaining(_ shown: [UUID]) -> MyListSelection {
        isActive ? MyListSelection(isActive: true, ids: ids.intersection(shown)) : self
    }

    public func allSelected(_ shown: [UUID]) -> Bool { !shown.isEmpty && shown.allSatisfy(ids.contains) }

    /// The keys to take off My List: ticked cards still shown, in order, each once.
    public func keysToRemove(_ cards: [DisplayCard], keyFor: (DisplayCard) -> SavedKey?) -> [SavedKey] {
        var seen = Set<SavedKey>()
        return cards.filter { ids.contains($0.id) }.compactMap(keyFor).filter { seen.insert($0).inserted }
    }
}
