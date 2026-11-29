import Foundation

// The Bookmarks panel without a screen: Mine | Global (the choice shows only when a Global set exists), the rows of
// one tab in time order, the search box above eight rows and the words. Mine is the Engine's `isYours`, Global its
// `inEveryone`; a client never filters by its own profile.

public struct PlayerBookmark: Decodable, Equatable, Identifiable, Sendable {
    public let id: UUID
    public let positionSeconds: Double
    public let label: String?
    public let note: String?
    public let frameUrl: String?
    public let ownerName: String?
    public let isYours: Bool?
    public let inEveryone: Bool?

    public init(
        id: UUID, positionSeconds: Double, label: String? = nil, note: String? = nil, frameUrl: String? = nil,
        ownerName: String? = nil, isYours: Bool? = true, inEveryone: Bool? = false
    ) {
        self.id = id
        self.positionSeconds = positionSeconds
        self.label = label
        self.note = note
        self.frameUrl = frameUrl
        self.ownerName = ownerName
        self.isYours = isYours
        self.inEveryone = inEveryone
    }
}

public enum BookmarkTab: Sendable { case mine, global }

public struct BookmarkRow: Equatable, Identifiable, Sendable {
    public var id: UUID { bookmark.id }
    public let bookmark: PlayerBookmark
    public let time: String
    /// The name, else the note, else "Bookmark at 34:12".
    public let words: String
    /// The maker's name, on Global.
    public let byline: String?
    /// Mine rows only: rename, note, delete.
    public let canChange: Bool
}

public struct BookmarkList: Equatable, Sendable {
    public let showChoice: Bool
    public let shown: BookmarkTab
    public let mineLabel: String
    public let globalLabel: String
    public let rows: [BookmarkRow]
    public let showSearch: Bool
    public let emptyText: String?
}

public enum BookmarkRules {
    public static let title = "Bookmarks"
    public static let addNote = "Add a note…"
    public static let search = "Search bookmarks"
    public static let showOnTimeline = "Show on timeline"
    public static let couldNotSave = "Couldn’t save · Try again"
    public static let hint = "Select a bookmark to jump to that moment."
    public static let searchAbove = 8
    public static let maximumText = 200

    public static func bookmarkAt(_ seconds: Double) -> String { "Bookmark at \(PlayerText.time(seconds))" }

    public static func list(_ items: [PlayerBookmark], tab: BookmarkTab, query: String, loaded: Bool) -> BookmarkList {
        let mine = items.filter { $0.isYours == true }
        let global = items.filter { $0.inEveryone == true }
        let showChoice = !global.isEmpty
        let shown: BookmarkTab = showChoice && tab == .global ? .global : .mine
        let all = shown == .global ? global : mine
        let needle = query.trimmingCharacters(in: .whitespaces)
        let matching = needle.isEmpty ? all : all.filter { item in
            [item.label, item.note, item.ownerName, PlayerText.time(item.positionSeconds)]
                .compactMap { $0 }.contains { $0.localizedCaseInsensitiveContains(needle) }
        }
        let rows = matching.sorted { $0.positionSeconds < $1.positionSeconds }.map { item in
            let words = [item.label, item.note].compactMap { $0 }.first { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
            return BookmarkRow(
                bookmark: item,
                time: PlayerText.time(item.positionSeconds),
                words: words ?? bookmarkAt(item.positionSeconds),
                byline: shown == .global && item.ownerName?.isEmpty == false ? item.ownerName : nil,
                canChange: shown == .mine && item.isYours == true
            )
        }
        var empty: String?
        if rows.isEmpty && loaded {
            empty = !needle.isEmpty && !all.isEmpty ? "No bookmarks match your search" : "No bookmarks of yours yet"
        }
        return BookmarkList(
            showChoice: showChoice,
            shown: shown,
            mineLabel: "Mine · \(mine.count)",
            globalLabel: "Global · \(global.count)",
            rows: rows,
            showSearch: all.count > searchAbove,
            emptyText: empty
        )
    }

    public static func fits(_ text: String) -> Bool { text.trimmingCharacters(in: .whitespacesAndNewlines).count <= maximumText }

    /// Where each bookmark sits on the timeline, 0 to 1.
    public static func ticks(_ items: [PlayerBookmark], timeline: PlayerTimeline, show: Bool) -> [Double] {
        guard show, let end = timeline.end, end > timeline.start else { return [] }
        return items.map { ($0.positionSeconds - timeline.start) / (end - timeline.start) }.filter { $0 >= 0 && $0 <= 1 }
    }
}

// MARK: Like and Dislike

public enum SongReaction: String, Sendable, CaseIterable {
    case like, dislike

    public var label: String { self == .like ? "Like" : "Dislike" }

    /// The same button again takes the reaction away, the other one switches to it.
    public static func after(_ current: SongReaction?, pressed: SongReaction) -> SongReaction? {
        current == pressed ? nil : pressed
    }
}
