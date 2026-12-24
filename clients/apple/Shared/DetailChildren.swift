import Foundation

// What a Details page lists under a title (a show's episodes, an album's tracks, an audiobook's parts), what its Play
// button starts, its "..." menu and the "Download all" rules. The Engine sends albums and audiobooks as `mediaGroups`
// and shows as `sequencePlacement`, so no new route is needed. Ported from the Android phone app (`DetailChildren.kt`,
// `DetailPlayTarget.kt`, `DetailMenuLogic.kt`, `OfflineBatch.kt`).

/// One owned file a person may play or keep offline.
public struct DetailChild: Hashable, Sendable {
    public let assetID: UUID
    public let title: String
    public let subtitle: String?
    public let artworkPath: String?
    /// The download kind: `movie`, `tvEpisode`, `musicTrack` or `audiobook`.
    public let entityType: String
    public let trackNumber: String?
    public let groupKey: String
    public let groupTitle: String
    public let showID: UUID?
    public let workID: UUID?

    public init(
        assetID: UUID,
        title: String,
        subtitle: String? = nil,
        artworkPath: String? = nil,
        entityType: String,
        trackNumber: String? = nil,
        groupKey: String,
        groupTitle: String,
        showID: UUID? = nil,
        workID: UUID? = nil
    ) {
        self.assetID = assetID
        self.title = title
        self.subtitle = subtitle
        self.artworkPath = artworkPath
        self.entityType = entityType
        self.trackNumber = trackNumber
        self.groupKey = groupKey
        self.groupTitle = groupTitle
        self.showID = showID
        self.workID = workID
    }
}

public struct DetailChildGroup: Sendable {
    public let key: String
    public let title: String
    public let children: [DetailChild]
}

/// A details answer's own file list and parent show (camelCase on the wire).
public struct DetailListing: Decodable, Sendable {
    public let groups: [DetailChildGroup]
    public let showID: UUID?

    private static let alsoGroup = "also-in-this-world"

    /// `DetailEntityType` travels as a number or a word.
    private struct EntityType: Decodable {
        let downloadType: String?

        private static let names = ["work", "movie", "movieseries", "tvshow", "tvseason", "tvepisode", "book", "bookseries",
                                    "audiobook", "comicissue", "comicseries", "musicalbum", "person", "universe", "collection"]

        init(from decoder: Decoder) throws {
            let container = try decoder.singleValueContainer()
            let name: String
            if let number = try? container.decode(Int.self) {
                name = Self.names.indices.contains(number) ? Self.names[number] : ""
            } else {
                name = try container.decode(String.self).lowercased()
            }
            switch name {
            case "movie": downloadType = "movie"
            case "tvepisode": downloadType = "tvEpisode"
            case "audiobook": downloadType = "audiobook"
            // A music track is a plain Work: the only plain Work a Details list carries a file for.
            case "work": downloadType = "musicTrack"
            default: downloadType = nil
            }
        }
    }

    private struct EpisodeContext: Decodable {
        let showWorkId: UUID?
        let episodeAssetId: UUID?
        let episodeTitle: String?
        let seasonNumber: Int?
        let episodeNumber: Int?
    }

    private struct Item: Decodable {
        let id: String?
        let entityType: EntityType?
        let title: String?
        let subtitle: String?
        let trackNumber: String?
        /// Sent as text; an empty or unreadable one means the row has no file.
        let assetId: String?
        let artworkUrl: String?
        let episodeStillUrl: String?
        let isOwned: Bool?
        let groupKey: String?
        let groupTitle: String?
        let episodeContext: EpisodeContext?
    }

    private struct Group: Decodable {
        let key: String?
        let title: String?
        let items: [Item]?
    }

    private struct Placement: Decodable {
        let groups: [Group]?
        let orderedItems: [Item]?
    }

    private enum CodingKeys: String, CodingKey { case id, showId, episodeContext, mediaGroups, sequencePlacement }

    /// A page whose file list could not be read: it still shows, with nothing to play or keep from the list.
    static let empty = DetailListing()

    private init() {
        groups = []
        showID = nil
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        let pageID = (try? container.decode(String.self, forKey: .id)).flatMap(UUID.init(uuidString:))
        let context = try? container.decodeIfPresent(EpisodeContext.self, forKey: .episodeContext)
        showID = (try? container.decodeIfPresent(UUID.self, forKey: .showId)) ?? context?.showWorkId
        let media = (try container.decodeIfPresent([Group].self, forKey: .mediaGroups)) ?? []
        let placement = try container.decodeIfPresent(Placement.self, forKey: .sequencePlacement)

        var seen = Set<UUID>()
        var result: [DetailChildGroup] = []
        func add(_ key: String, _ title: String, _ children: [DetailChild]) {
            // A second row for a file already listed (an audiobook's next chapter) is the same download.
            let fresh = children.filter { seen.insert($0.assetID).inserted }
            if !fresh.isEmpty { result.append(DetailChildGroup(key: key, title: title, children: fresh)) }
        }

        for group in media where (group.key ?? "").lowercased() != Self.alsoGroup {
            let key = group.key ?? ""
            let title = group.title ?? key
            add(key, title, (group.items ?? []).compactMap { item in
                guard let asset = item.assetId.flatMap(UUID.init(uuidString:)), let type = item.entityType?.downloadType, item.isOwned ?? true else { return nil }
                return DetailChild(
                    assetID: asset,
                    title: item.title ?? "Download",
                    subtitle: item.subtitle,
                    artworkPath: item.artworkUrl,
                    entityType: type,
                    trackNumber: item.trackNumber,
                    groupKey: key,
                    groupTitle: title,
                    workID: item.id.flatMap(UUID.init(uuidString:))
                )
            })
        }

        var episodes = (placement?.groups ?? []).filter { ($0.key ?? "").lowercased() != Self.alsoGroup }
        if !episodes.contains(where: { !($0.items ?? []).isEmpty }) {
            // No group carries items: split the ordered list by its own group keys.
            var order: [String] = []
            var byKey: [String: [Item]] = [:]
            for item in placement?.orderedItems ?? [] {
                let key = item.groupKey ?? "episodes"
                if byKey[key] == nil { order.append(key) }
                byKey[key, default: []].append(item)
            }
            episodes = order.map { Group(key: $0, title: byKey[$0]?.first?.groupTitle ?? $0, items: byKey[$0]) }
        }
        for group in episodes {
            let key = group.key ?? ""
            let title = group.title ?? key
            add(key, title, (group.items ?? []).compactMap { item in
                guard item.entityType?.downloadType == "tvEpisode", item.isOwned == true,
                      let episode = item.episodeContext, let asset = episode.episodeAssetId else { return nil }
                return DetailChild(
                    assetID: asset,
                    title: episode.episodeTitle ?? item.title ?? "Episode",
                    artworkPath: item.episodeStillUrl ?? item.artworkUrl,
                    entityType: "tvEpisode",
                    trackNumber: episode.episodeNumber.map(String.init),
                    groupKey: episode.seasonNumber.map { "season-\($0)" } ?? item.groupKey ?? key,
                    groupTitle: item.groupTitle ?? title,
                    showID: episode.showWorkId ?? pageID
                )
            })
        }
        groups = result
    }
}

/// A details answer read twice: the page the screen draws and the files it lists.
public struct DetailAnswer: Decodable, Sendable {
    public let page: DetailPage
    public let listing: DetailListing

    public init(from decoder: Decoder) throws {
        page = try DetailPage(from: decoder)
        listing = (try? DetailListing(from: decoder)) ?? .empty
    }
}

// MARK: Play

/// What a Details page's Play button starts.
public enum DetailPlayTarget: Equatable, Sendable {
    case nothing
    case oneFile(UUID)
    /// An album's or playlist's songs, played as one queue named after the page.
    case songs([PlaybackQueueEntry])

    /// An album's songs win over a single file; then the page's own file, then an audiobook's file.
    public static func resolve(
        assetID: UUID?,
        groups: [DetailChildGroup],
        title: String,
        artist: String?,
        artworkPath: String?
    ) -> DetailPlayTarget {
        let children = groups.flatMap(\.children)
        let songs = children.filter { $0.entityType == "musicTrack" }.map { child -> PlaybackQueueEntry in
            let line = joinedDistinct([child.subtitle ?? artist, title])
            return PlaybackQueueEntry(
                assetID: child.assetID,
                title: child.title,
                subtitle: line.isEmpty ? nil : line,
                artworkPath: child.artworkPath ?? artworkPath,
                kind: .music,
                workID: child.workID,
                artist: child.subtitle ?? artist,
                album: title
            )
        }
        if !songs.isEmpty { return .songs(songs) }
        if let assetID { return .oneFile(assetID) }
        if let book = children.first(where: { $0.entityType == "audiobook" }) { return .oneFile(book.assetID) }
        return .nothing
    }

    public var offersShuffle: Bool {
        if case .songs(let songs) = self { return songs.count > 1 }
        return false
    }
}

// MARK: The "..." menu

public enum DetailMenuAction: Hashable, Sendable { case toggleMyList, download, downloadNextEpisodes, downloadAll, editInBrowser }

public struct DetailMenuItem: Identifiable, Equatable, Sendable {
    public var id: DetailMenuAction { action }
    public let action: DetailMenuAction
    public let label: String
    public let enabled: Bool
}

public enum DetailMenuLogic {
    public static let downloadAllLabel = "Download all…"

    /// My List, Download, Download next episodes, Download all, Edit in browser, in that order, each only where it
    /// applies. `canEdit` means not a Kids profile and the title has a Dashboard page (see `EditInBrowser`).
    public static func items(
        canSave: Bool,
        isSaved: Bool,
        canDownload: Bool,
        downloadLabel: String,
        downloadEnabled: Bool,
        canDownloadNextEpisodes: Bool,
        canDownloadAll: Bool,
        canEdit: Bool = false
    ) -> [DetailMenuItem] {
        var items: [DetailMenuItem] = []
        if canSave {
            items.append(DetailMenuItem(action: .toggleMyList, label: isSaved ? MyListLogic.remove : MyListLogic.add, enabled: true))
        }
        if canDownload { items.append(DetailMenuItem(action: .download, label: downloadLabel, enabled: downloadEnabled)) }
        if canDownload && canDownloadNextEpisodes {
            items.append(DetailMenuItem(action: .downloadNextEpisodes, label: "Download next episodes", enabled: true))
        }
        if canDownloadAll { items.append(DetailMenuItem(action: .downloadAll, label: downloadAllLabel, enabled: true)) }
        if canEdit { items.append(DetailMenuItem(action: .editInBrowser, label: EditInBrowser.label, enabled: true)) }
        return items
    }
}

// MARK: Download all

public enum BatchStop: Sendable { case none, storageCap, listFull, tooMany }

/// One choice of what to keep: everything, or one season or group.
public struct BatchScope: Identifiable, Sendable {
    public var id: String { key }
    public let key: String
    public let label: String
    public let children: [DetailChild]
}

public struct BatchPlan: Sendable {
    public let toQueue: [DetailChild]
    public let alreadyHeld: Int
    public let total: Int
    public let stop: BatchStop

    public init(toQueue: [DetailChild], alreadyHeld: Int, total: Int, stop: BatchStop) {
        self.toQueue = toQueue
        self.alreadyHeld = alreadyHeld
        self.total = total
        self.stop = stop
    }
}

public enum OfflineBatchLogic {
    public static let maxBatch = 200
    public static let starting = "Starting the downloads…"
    public static let footnote = "Larger downloads use more of your storage limit and are stopped at it. "
        + "Copies expire after a while and can be downloaded again."

    public static func allChildren(_ groups: [DetailChildGroup]) -> [DetailChild] {
        distinct(groups.flatMap(\.children))
    }

    private static func distinct(_ children: [DetailChild]) -> [DetailChild] {
        var seen = Set<UUID>()
        return children.filter { seen.insert($0.assetID).inserted }
    }

    public static func offersBatch(_ groups: [DetailChildGroup]) -> Bool { allChildren(groups).count > 1 }

    /// Everything first, then each group when there is more than one.
    public static func scopes(_ groups: [DetailChildGroup]) -> [BatchScope] {
        let withFiles = groups.filter { !$0.children.isEmpty }
        let all = allChildren(withFiles)
        if all.isEmpty { return [] }
        var scopes = [BatchScope(key: "all", label: "All \(all.count) \(noun(all, count: all.count))", children: all)]
        if withFiles.count > 1 {
            scopes += withFiles.map { group in
                let count = group.children.count
                return BatchScope(
                    key: group.key,
                    label: "\(group.title) (\(count) \(noun(group.children, count: count)))",
                    children: group.children
                )
            }
        }
        return scopes
    }

    public static func noun(_ children: [DetailChild], count: Int) -> String {
        let types = Set(children.map(\.entityType))
        let one = count == 1
        switch types.count == 1 ? types.first : nil {
        case "tvEpisode": return one ? "episode" : "episodes"
        case "musicTrack": return one ? "song" : "songs"
        case "audiobook": return one ? "part" : "parts"
        case "movie": return one ? "film" : "films"
        default: return one ? "title" : "titles"
        }
    }

    /// A rough size, only to plan how many of a batch fit under the storage limit before any of them is on disk.
    public static func estimateBytes(entityType: String, audioProfile: String = OfflineLogic.qualityAudio) -> Int64 {
        let megabyte: Int64 = 1_048_576
        if OfflineLogic.downloadKind(forEntityType: entityType) == .audio {
            let balanced = (entityType.lowercased().contains("audiobook") ? 150 : 8) * megabyte
            switch audioProfile {
            case "audio-small": return balanced * 2 / 3
            case "audio-original", "audio-lossless": return balanced * 8
            default: return balanced
            }
        }
        return 700 * megabyte
    }

    /// Skips files already held; stops at the storage limit, the Engine's list limit or `maxBatch`.
    public static func plan(
        _ children: [DetailChild],
        held: Set<UUID>,
        committedBytes: Int64,
        capBytes: Int64,
        listedCount: Int,
        estimate: (DetailChild) -> Int64
    ) -> BatchPlan {
        let all = distinct(children)
        var chosen: [DetailChild] = []
        var reserved: Int64 = 0
        var alreadyHeld = 0
        var stop = BatchStop.none
        for child in all {
            if held.contains(child.assetID) {
                alreadyHeld += 1
                continue
            }
            if chosen.count >= maxBatch {
                stop = .tooMany
                break
            }
            if listedCount + chosen.count >= OfflineLogic.maxListedDownloads {
                stop = .listFull
                break
            }
            let size = estimate(child)
            if !OfflineLogic.canQueue(committedBytes: committedBytes + reserved, capBytes: capBytes, estimatedBytes: size) {
                stop = .storageCap
                break
            }
            chosen.append(child)
            reserved += max(size, 0)
        }
        return BatchPlan(toQueue: chosen, alreadyHeld: alreadyHeld, total: all.count, stop: stop)
    }

    /// The title and second line a queued file is kept under.
    public static func name(parentTitle: String?, child: DetailChild, partIndex: Int, partCount: Int) -> (title: String, subtitle: String?) {
        let parent = parentTitle?.isEmpty == false ? parentTitle : nil
        switch child.entityType {
        case "audiobook":
            return (parent ?? child.title, partCount > 1 ? "Part \(partIndex + 1) of \(partCount)" : child.subtitle)
        case "tvEpisode":
            let season = child.groupKey.hasPrefix("season-") ? Int(child.groupKey.dropFirst("season-".count)) : nil
            let line = OfflineLogic.episodeLabel(season: season, episode: child.trackNumber.flatMap { Int($0) })
            let fallback = child.groupTitle.isEmpty || child.groupTitle.lowercased() == "episodes" ? nil : child.groupTitle
            return (child.title, line ?? fallback)
        case "musicTrack":
            return (child.title, child.subtitle ?? parent)
        default:
            return (child.title, child.subtitle)
        }
    }

    public static func message(_ plan: BatchPlan, noun: String) -> String {
        let queued = plan.toQueue.count
        let limit: String
        switch plan.stop {
        case .storageCap: limit = " Stopped at the storage limit; delete a download or raise the limit in Settings."
        case .listFull: limit = " Stopped because the server tracks no more downloads for this phone."
        case .tooMany: limit = " That is the most to start at once; start the rest again."
        case .none: limit = ""
        }
        let held = plan.alreadyHeld > 0 ? " \(plan.alreadyHeld) already in your downloads." : ""
        if plan.total == 0 { return "There is nothing here to download." }
        if queued == 0 && plan.stop == .none { return "Everything here is already in your downloads." }
        if queued == 0 { return "Nothing was started.\(limit)" }
        return "Started \(queued) \(noun). Track them under Downloads.\(held)\(limit)"
    }
}
