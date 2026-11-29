import Foundation

// The API v1 paths behind the lists: My List, Recently added, the Listen shelves, Playlists, View's People and Places and
// search. The same paths the Android phone app uses (`ClientRoutes.kt`).

extension ClientRoutes {
    private static let listsAPI = "/api/v1"

    public static let profileSaved = "/api/v1/profile-state/saved"
    public static let profileSavedFinished = "/api/v1/profile-state/saved/finished"
    public static let profileSavedRemove = "/api/v1/profile-state/saved/remove"
    public static let profileSavedRestore = "/api/v1/profile-state/saved/restore"

    /// PUT saves one title, DELETE removes it.
    public static func profileSaved(_ key: SavedKey) -> String {
        "\(profileSaved)/\(key.kind.route)/\(percentEncode(key.id))"
    }

    /// One page of the My List grid (`personal/my-list`) with the Dashboard's sort and kind filter.
    public static func myListGrid(sort: MyListSort? = nil, type: String? = nil, offset: Int = 0, limit: Int = MyListLogic.pageSize) -> String {
        var parts: [String] = []
        if let sort { parts.append("sort=\(sort.rawValue)") }
        if let type, !type.isEmpty { parts.append("type=\(percentEncode(type))") }
        parts.append("offset=\(max(0, offset))")
        parts.append("limit=\(bounded(limit, 100))")
        return "\(listsAPI)/display/grids/personal/my-list?\(parts.joined(separator: "&"))"
    }

    public static func recent(type: String? = nil, cursor: String? = nil, limit: Int = 18) -> String {
        var parts: [String] = []
        if let type, !type.isEmpty { parts.append("type=\(percentEncode(type))") }
        if let cursor, !cursor.isEmpty { parts.append("cursor=\(percentEncode(cursor))") }
        parts.append("limit=\(bounded(limit, 100))")
        return "\(listsAPI)/display/recent?\(parts.joined(separator: "&"))"
    }

    /// One page of the `albums` or `artists` shelf of the Music home. The first page sends neither a cursor nor an
    /// offset; later pages follow the Engine's cursor, or fall back to the offset when it gave none.
    public static func listenShelf(_ key: String, cursor: String? = nil, offset: Int = 0, limit: Int = ListenLogic.shelfPage) -> String {
        var parts = ["lane=listen", "mediaType=Music", "grouping=home"]
        if let cursor, !cursor.isEmpty {
            parts.append("cursor=\(percentEncode(cursor))")
        } else if offset > 0 {
            parts.append("offset=\(offset)")
        }
        parts.append("limit=\(bounded(limit, 100))")
        return "\(listsAPI)/display/shelves/\(percentEncode(key))?\(parts.joined(separator: "&"))"
    }

    public static func search(_ query: String, limit: Int = SearchLogic.resultLimit) -> String {
        let text = query.trimmingCharacters(in: .whitespacesAndNewlines)
        return "\(listsAPI)/display/search?q=\(percentEncode(text))&limit=\(bounded(limit, 100))"
    }

    public static func viewPeople(cursor: String? = nil, limit: Int = ViewDiscoveryLogic.pageSize) -> String {
        cursorPage("\(listsAPI)/view/people", cursor, bounded(limit, 100))
    }

    public static func viewPersonItems(_ key: String, cursor: String? = nil, limit: Int = 100) -> String {
        cursorPage("\(listsAPI)/view/people/\(percentEncode(key))/items", cursor, bounded(limit, 200))
    }

    public static func viewPlaces(cursor: String? = nil, limit: Int = ViewDiscoveryLogic.pageSize) -> String {
        cursorPage("\(listsAPI)/view/places", cursor, bounded(limit, 100))
    }

    /// `key` is a place's key such as `paris@48.9,2.4`, sent URL-encoded.
    public static func viewPlaceItems(_ key: String, cursor: String? = nil, limit: Int = 100) -> String {
        cursorPage("\(listsAPI)/view/places/\(percentEncode(key))/items", cursor, bounded(limit, 200))
    }

    public static func playlists(cursor: String? = nil, limit: Int = PlaylistsLogic.listPage) -> String {
        cursorPage("\(listsAPI)/collections/playlists", cursor, bounded(limit, 100))
    }

    public static func playlistItems(_ id: UUID, cursor: String? = nil, limit: Int = PlaylistsLogic.songsPage) -> String {
        cursorPage("\(listsAPI)/collections/\(id.uuidString.lowercased())/items", cursor, bounded(limit, 200))
    }

    private static func bounded(_ value: Int, _ high: Int) -> Int { min(max(value, 1), high) }

    private static func cursorPage(_ path: String, _ cursor: String?, _ limit: Int) -> String {
        var parts: [String] = []
        if let cursor, !cursor.isEmpty { parts.append("cursor=\(percentEncode(cursor))") }
        parts.append("limit=\(limit)")
        return "\(path)?\(parts.joined(separator: "&"))"
    }
}
