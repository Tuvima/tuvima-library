import Foundation

// The calls behind the lists. Every route already exists under `/api/v1`; the display and profile-state routes are
// camelCase on the wire, the View and playlist routes snake_case.

extension TuvimaAPIClient {
    /// Home's shelves and the hero card's slides.
    public func homeAnswer() async throws -> HomeAnswer { try await get(ClientRoutes.home()) }

    // MARK: My List and Favorites

    /// Everything the profile has saved (My List titles, and the songs hearted as Favorites).
    public func savedItems() async throws -> [SavedItem] {
        let list: SavedItemList = try await get(ClientRoutes.profileSaved)
        return list.items
    }

    /// The saved titles the profile has finished, which Remove finished takes.
    public func finishedSavedItems() async throws -> [SavedItem] {
        let list: SavedItemList = try await get(ClientRoutes.profileSavedFinished)
        return list.items
    }

    public func saveItem(_ key: SavedKey) async throws {
        var request = URLRequest(url: try resolve(ClientRoutes.profileSaved(key)))
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data("{}".utf8)
        _ = try await sendRaw(request, authenticated: true)
    }

    public func unsaveItem(_ key: SavedKey) async throws {
        var request = URLRequest(url: try resolve(ClientRoutes.profileSaved(key)))
        request.httpMethod = "DELETE"
        _ = try await sendRaw(request, authenticated: true)
    }

    /// Takes titles off My List and returns exactly what was taken, with the saved dates, so Undo can put it back.
    public func removeSavedItems(_ keys: [SavedKey]) async throws -> [SavedItem] {
        let list: SavedItemList = try await post(ClientRoutes.profileSavedRemove, json: SavedLogic.removeBody(keys))
        return list.items
    }

    public func restoreSavedItems(_ items: [SavedItem]) async throws -> [SavedItem] {
        let list: SavedItemList = try await post(ClientRoutes.profileSavedRestore, json: SavedLogic.restoreBody(items))
        return list.items
    }

    public func myListPage(
        sort: MyListSort? = nil,
        type: String? = nil,
        offset: Int = 0,
        limit: Int = MyListLogic.pageSize
    ) async throws -> MyListPage {
        try await get(ClientRoutes.myListGrid(sort: sort, type: type, offset: offset, limit: limit))
    }

    /// Every hearted song in the person's own order: the saved list gives the order, the favorite filter the songs.
    public func favoriteSongs() async throws -> [DisplayCard] {
        let saved = try await savedItems()
        var cards: [DisplayCard] = []
        for _ in 0..<ListenLogic.favoritesMaxPages {
            let page = try await browsePage(ListenLogic.favoritesQuery(offset: cards.count))
            let merged = mergedByID(cards, page.cards)
            let grew = merged.count > cards.count
            cards = merged
            if !grew || cards.count >= page.totalCount { break }
        }
        return ListenLogic.orderFavorites(cards, saved: saved)
    }

    // MARK: Browse

    public func recentPage(type: String? = nil, cursor: String? = nil) async throws -> RecentPage {
        try await get(ClientRoutes.recent(type: type, cursor: cursor))
    }

    public func listenShelfPage(_ key: String, cursor: String? = nil, offset: Int = 0) async throws -> DisplayShelfPage {
        try await get(ClientRoutes.listenShelf(key, cursor: cursor, offset: offset))
    }

    public func searchLibrary(_ query: String) async throws -> SearchResponse {
        try await get(ClientRoutes.search(query))
    }

    public func detailAnswer(entityType: String, id: UUID) async throws -> DetailAnswer {
        try await get(ClientRoutes.details(entityType: entityType, id: id))
    }

    // MARK: Playlists

    public func playlistsPage(cursor: String? = nil) async throws -> PagedList<Playlist> {
        try await get(ClientRoutes.playlists(cursor: cursor), keys: .convertFromSnakeCase)
    }

    /// One page of a playlist's songs in the saved order; a list that is not the profile's own answers 404.
    public func playlistSongsPage(
        _ id: UUID,
        cursor: String? = nil,
        limit: Int = PlaylistsLogic.songsPage
    ) async throws -> PagedList<PlaylistSong> {
        try await get(ClientRoutes.playlistItems(id, cursor: cursor, limit: limit), keys: .convertFromSnakeCase)
    }

    // MARK: View: People and Places

    public func viewPeoplePage(cursor: String? = nil) async throws -> ViewPeoplePage {
        try await getPhoto(ClientRoutes.viewPeople(cursor: cursor))
    }

    public func viewPersonItems(_ key: String, cursor: String? = nil) async throws -> ViewItemPage {
        try await getPhoto(ClientRoutes.viewPersonItems(key, cursor: cursor))
    }

    public func viewPlacesPage(cursor: String? = nil) async throws -> ViewPlacesPage {
        try await getPhoto(ClientRoutes.viewPlaces(cursor: cursor))
    }

    public func viewPlaceItems(_ key: String, cursor: String? = nil) async throws -> ViewItemPage {
        try await getPhoto(ClientRoutes.viewPlaceItems(key, cursor: cursor))
    }
}

/// One page of a shelf (`/display/shelves/{key}`).
public struct DisplayShelfPage: Decodable, Sendable {
    public let shelf: DisplayShelf
    public let nextCursor: String?
    public let hasMore: Bool?
}

extension TuvimaAPIClient {
    public func editPlaylist(_ draft: PlaylistDraft, action: String, binding: ProfileBinding,
                             search: String = "", assets: [UUID] = []) async throws -> PlaylistDraft {
        guard binding == profileBinding else { throw TuvimaClientError.profileChanged }
        var body: [String: Any] = [
            "profile_id": binding.profileID.uuidString, "id": draft.id.uuidString,
            "action": action, "revision": draft.revision, "search": search,
            "asset_ids": assets.map(\.uuidString)
        ]
        if action == "save" || action == "create" {
            body["name"] = draft.name
            body["work_ids"] = draft.songs.map { $0.id.uuidString }
            body["rules"] = draft.rules.map { ["field": $0.field, "op": $0.op, "value": $0.value] }
        }
        let result: PlaylistDraft = try await post("/api/v1/playlists/edit", json: body)
        guard binding == profileBinding else { throw TuvimaClientError.profileChanged }
        return result
    }
}
