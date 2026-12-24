import Foundation

public struct PlaylistChoice: Decodable, Equatable, Sendable {
    public let id: UUID
    public let label: String

    public init(id: UUID, label: String) {
        self.id = id
        self.label = label
    }
}

public struct PlaylistCondition: Decodable, Equatable, Sendable {
    public var field = "artist"
    public var op = "contains"
    public var value = ""
    public init() {}
    public var operators: [String] { field == "year" ? ["eq", "gte", "lte"] : ["contains", "eq"] }
    public var valid: Bool {
        let text = value.trimmingCharacters(in: .whitespacesAndNewlines)
        return !text.isEmpty && operators.contains(op) && (field != "year" || (1...9999).contains(Int(text) ?? 0))
    }
}

/// A draft retains its ID across retries, even before the first successful create response.
public struct PlaylistDraft: Decodable, Equatable, Identifiable, Sendable {
    public var id: UUID
    public var name = ""
    public var revision = ""
    public var deleted = false
    public var songs: [PlaylistChoice] = []
    public var rules: [PlaylistCondition] = []

    public init(id: UUID = UUID(), smart: Bool = false) {
        self.id = id
        if smart { rules = [PlaylistCondition()] }
    }

    public var saveAction: String { revision.isEmpty ? "create" : "save" }
    public var valid: Bool {
        !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && name.count <= 150
            && rules.allSatisfy(\.valid) && (rules.isEmpty || songs.isEmpty)
    }

    public func duplicate() -> Self {
        var copy = self
        copy.id = UUID()
        copy.name = String("Copy of \(name)".prefix(150))
        copy.revision = ""
        return copy
    }

    public func reapply(base: Self, latest: Self) -> Self {
        var copy = self
        copy.revision = latest.revision
        if name == base.name { copy.name = latest.name }
        if rules == base.rules { copy.rules = latest.rules }
        if songs == base.songs {
            copy.songs = latest.songs
        } else {
            var counts = Dictionary(grouping: base.songs, by: \.id).mapValues(\.count)
            for song in latest.songs {
                if counts[song.id, default: 0] > 0 { counts[song.id, default: 0] -= 1 }
                else { copy.songs.append(song) }
            }
        }
        return copy
    }
}
