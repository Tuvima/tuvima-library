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

public struct PlayQueue: Equatable, Sendable {
    /// The longest queue one press hands over (the Android app's limit).
    public static let maximumItems = 100

    public private(set) var entries: [PlaybackQueueEntry]
    public private(set) var index: Int
    public private(set) var isShuffled: Bool
    /// The order the queue started in, which Shuffle off returns to.
    private var original: [UUID]

    public init() {
        entries = []
        index = 0
        isShuffled = false
        original = []
    }

    /// A queue from `startIndex`. A shuffled start plays the whole list in a random order from its first item. A very
    /// long list is cut to `maximumItems` around the start.
    public init<R: RandomNumberGenerator>(
        _ items: [PlaybackQueueEntry], startIndex: Int = 0, shuffled: Bool = false, using random: inout R
    ) {
        var list = items
        var start = items.indices.contains(startIndex) ? startIndex : 0
        if shuffled { start = 0 }
        original = []
        if shuffled {
            list.shuffle(using: &random)
        }
        if list.count > Self.maximumItems {
            let from = min(start, list.count - Self.maximumItems)
            list = Array(list[from..<(from + Self.maximumItems)])
            start -= from
        }
        entries = list
        index = start
        isShuffled = shuffled
        let kept = Set(list.map(\.assetID))
        original = items.map(\.assetID).filter { kept.contains($0) }
    }

    public init(_ items: [PlaybackQueueEntry], startIndex: Int = 0) {
        var random = SystemRandomNumberGenerator()
        self.init(items, startIndex: startIndex, shuffled: false, using: &random)
    }

    public var current: PlaybackQueueEntry? { entries.indices.contains(index) ? entries[index] : nil }
    public var upcoming: [PlaybackQueueEntry] { index + 1 < entries.count ? Array(entries[(index + 1)...]) : [] }
    /// What already played, most recent first.
    public var history: [(index: Int, entry: PlaybackQueueEntry)] {
        entries.indices.prefix(max(0, index)).reversed().map { ($0, entries[$0]) }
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
        var rest = Array(entries[keep...])
        if on {
            original = entries.map(\.assetID)
            rest.shuffle(using: &random)
        } else {
            let rank = Dictionary(original.enumerated().map { ($0.element, $0.offset) }, uniquingKeysWith: { first, _ in first })
            // Items the starting order does not know keep their present order, after the known ones.
            rest = rest.enumerated().sorted {
                let a = rank[$0.element.assetID] ?? Int.max, b = rank[$1.element.assetID] ?? Int.max
                return a == b ? $0.offset < $1.offset : a < b
            }.map(\.element)
        }
        entries = Array(entries[..<keep]) + rest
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
        let item = entries.remove(at: row)
        switch action {
        case .playNext: entries.insert(item, at: index + 1)
        case .moveUp: entries.insert(item, at: row - 1)
        case .moveDown: entries.insert(item, at: row + 1)
        case .remove: break
        }
    }

    /// Removes the upcoming items and never stops the current one.
    public mutating func clearUpcoming() {
        if index + 1 < entries.count { entries.removeSubrange((index + 1)...) }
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
