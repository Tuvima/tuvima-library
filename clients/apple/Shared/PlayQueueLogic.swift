import Foundation

// The play queue without a player: what follows what, Shuffle (a random order after the item in play, and the way
// back), Repeat, the moves of a Queue row and the words of the Queue panel. The decisions are the Android app's.

public enum QueueRowAction: CaseIterable, Sendable {
    case playNext, moveUp, moveDown, remove

    public var label: String {
        switch self {
        case .playNext: "Play next"
        case .moveUp: "Move up"
        case .moveDown: "Move down"
        case .remove: "Remove"
        }
    }
}

public struct PlayQueue: Equatable, Sendable, Codable {
    public private(set) var entries: [PlaybackQueueEntry]
    public private(set) var index: Int
    public private(set) var isShuffled: Bool
    /// The order the queue started in, which Shuffle off returns to.
    private var original: [Int]

    public init() {
        entries = []
        index = 0
        isShuffled = false
        original = []
    }

    /// Keep the entire order. The player resolves each stream as playback reaches it.
    public init<R: RandomNumberGenerator>(
        _ items: [PlaybackQueueEntry], startIndex: Int = 0, shuffled: Bool = false, using random: inout R
    ) {
        var positions = Array(items.indices)
        if shuffled { positions.shuffle(using: &random) }
        entries = positions.map { items[$0] }
        index = !shuffled && items.indices.contains(startIndex) ? startIndex : 0
        isShuffled = shuffled
        original = positions
    }

    public init(_ items: [PlaybackQueueEntry], startIndex: Int = 0) {
        var random = SystemRandomNumberGenerator()
        self.init(items, startIndex: startIndex, shuffled: false, using: &random)
    }

    /// Keep display metadata but never persist a signed artwork URL with a checkpoint.
    public var localCheckpoint: PlayQueue {
        var result = self
        result.entries = entries.map {
            $0.with(title: $0.title, subtitle: $0.subtitle, artworkPath: nil, kind: $0.kind, showID: $0.showID)
        }
        return result
    }

    public var current: PlaybackQueueEntry? { entries.indices.contains(index) ? entries[index] : nil }
    public var upcoming: [PlaybackQueueEntry] { index + 1 < entries.count ? Array(entries[(index + 1)...]) : [] }
    /// What already played, most recent first.
    public var history: [(index: Int, entry: PlaybackQueueEntry)] {
        entries.indices.prefix(max(0, index)).reversed().map { ($0, entries[$0]) }
    }

    public func gainMode(_ selected: String?) -> String? {
        guard selected == "auto" else { return selected }
        guard !isShuffled, entries.count > 1, let album = current?.album, !album.isEmpty,
              entries.allSatisfy({ $0.album == album }) else { return "track" }
        return "album"
    }

    /// A CUE chapter change is a position change inside one item, never a new player item.
    public func preloadIndex(repeatChoice: RepeatChoice) -> Int? {
        guard current?.kind == .music, let next = indexAfterEnd(repeatChoice: repeatChoice),
              next != index, entries[next].kind == .music else { return nil }
        return next
    }

    /// The item a manual Next goes to (Repeat all wraps), or nil.
    public func nextIndex(repeatChoice: RepeatChoice) -> Int? {
        if index + 1 < entries.count { return index + 1 }
        return repeatChoice == .all && entries.count > 1 ? 0 : nil
    }

    public func previousIndex(repeatChoice: RepeatChoice) -> Int? {
        if index > 0 { return index - 1 }
        return repeatChoice == .all && entries.count > 1 ? entries.count - 1 : nil
    }

    /// What plays when the item in play ends by itself: Repeat one plays it again, Repeat all wraps.
    public func indexAfterEnd(repeatChoice: RepeatChoice) -> Int? {
        switch repeatChoice {
        case .one: return current == nil ? nil : index
        case .all: return entries.isEmpty ? nil : (index + 1) % entries.count
        case .off: return index + 1 < entries.count ? index + 1 : nil
        }
    }

    public mutating func jump(to target: Int) {
        if entries.indices.contains(target) { index = target }
    }

    /// Puts what the player learned about an item (its kind, title or work) in its place.
    public mutating func replace(at target: Int, with entry: PlaybackQueueEntry) {
        if entries.indices.contains(target) { entries[target] = entry }
    }

    public mutating func setShuffle<R: RandomNumberGenerator>(_ on: Bool, using random: inout R) {
        guard on != isShuffled else { return }
        isShuffled = on
        let keep = min(max(index + 1, 0), entries.count)
        guard entries.count == original.count else { return }
        var order = Array(entries.indices.dropFirst(keep))
        if on {
            original = Array(entries.indices)
            order.shuffle(using: &random)
        } else {
            order.sort { original[$0] < original[$1] }
        }
        entries = Array(entries.prefix(keep)) + order.map { entries[$0] }
        original = Array(original.prefix(keep)) + order.map { original[$0] }
    }

    public mutating func setShuffle(_ on: Bool) {
        var random = SystemRandomNumberGenerator()
        setShuffle(on, using: &random)
    }

    /// The "..." menu of an upcoming row, in the contract's order. Play next and Move up are not offered on the row
    /// that is already next, nor Move down on the last.
    public func actions(at row: Int) -> [QueueRowAction] {
        guard row > index, row < entries.count else { return [] }
        var list: [QueueRowAction] = []
        if row > index + 1 { list += [.playNext, .moveUp] }
        if row < entries.count - 1 { list.append(.moveDown) }
        list.append(.remove)
        return list
    }

    public mutating func perform(_ action: QueueRowAction, at row: Int) {
        guard actions(at: row).contains(action) else { return }
        guard entries.count == original.count else { return }
        let item = entries.remove(at: row)
        let position = original.remove(at: row)
        let target: Int
        switch action {
        case .playNext: target = index + 1
        case .moveUp: target = row - 1
        case .moveDown: target = row + 1
        case .remove: return
        }
        entries.insert(item, at: target)
        original.insert(position, at: target)
    }

    /// Removes the upcoming items and never stops the current one.
    public mutating func clearUpcoming() {
        if index + 1 < entries.count {
            entries.removeSubrange((index + 1)...)
            original = Array(original.prefix(entries.count))
        }
    }

    public var canRestoreMusic: Bool {
        entries.indices.contains(index) && entries.count == original.count &&
            Set(original).count == original.count && entries.allSatisfy { $0.kind == .music }
    }

    public var upNextLabel: String { "Up next · \(upcoming.count)" }
}

public enum QueueWords {
    public static let title = "Queue"
    public static let history = "History"
    public static let clear = "Clear"

    public static func footer(source: String?) -> String? {
        guard let name = source?.trimmingCharacters(in: .whitespaces), !name.isEmpty else { return nil }
        return "\(PlayerWords.playingFrom) · \(name)"
    }
}
