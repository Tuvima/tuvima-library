import XCTest
@testable import TuvimaCore

/// The list screens' wire shapes, decoded from `tests/fixtures/native-client-v1` the way the client decodes them.
final class ListsFixtureTests: XCTestCase {
    func testSavedListFixtureDecodesKindsByNumber() throws {
        let list = try decode(SavedItemList.self, "my-list-saved", snake: false)
        XCTAssertEqual(list.items.map(\.key.kind), [.movie, .tvShow, .book])
        XCTAssertEqual(list.items[0].key.id, "6f0c2a3e-0000-0000-0000-000000000002")
        XCTAssertEqual(list.items[0].savedAt, "2026-11-01T09:30:00+00:00")
    }

    func testRemoveAndRestoreBodiesMatchTheFixtures() throws {
        let saved = try decode(SavedItemList.self, "my-list-saved", snake: false).items
        let wanted = [saved[0], saved[2]]
        try assertSameJSON(SavedLogic.removeBody(wanted.map(\.key)), "my-list-remove-request")
        try assertSameJSON(SavedLogic.restoreBody(wanted), "my-list-restore-request")
    }

    func testAnUnknownSavedKindIsSkipped() throws {
        let json = #"[{"entityKind": 99, "entityId": "a"}, {"entityKind": "song", "entityId": "AB"}]"#
        let list = try JSONDecoder().decode(SavedItemList.self, from: Data(json.utf8))
        XCTAssertEqual(list.items.map(\.key), [SavedKey(.song, "ab")])
    }

    func testMyListGridFixtureDecodes() throws {
        let page = try decode(MyListPage.self, "my-list-grid", snake: false)
        XCTAssertEqual(page.totalCount, 2)
        XCTAssertEqual(page.hasMore, false)
        XCTAssertEqual(MyListSort.fromWire(page.sort), .added)
        XCTAssertEqual(page.kinds.map(\.label), ["Movies", "TV shows"])
        XCTAssertEqual(SavedLogic.key(for: page.items[0], saved: nil)?.kind, .movie)
        XCTAssertEqual(SavedLogic.key(for: page.items[1], saved: nil)?.kind, .tvShow)
    }

    func testRecentFixtureDecodesCatalogueCards() throws {
        let page = try decode(RecentPage.self, "display-recent", snake: false)
        XCTAssertEqual(page.cards.first?.title, "Alpha One")
        XCTAssertEqual(page.nextCursor, "opaque-cursor-1")
        // View is not offered as a filter: its additions are not catalogue titles.
        XCTAssertEqual(RecentlyAddedLogic.typeChips(page.availableTypes).map(\.label), ["Watch", "Read"])
    }

    func testHomeFixtureGivesTheHeroSlides() throws {
        let home = try decode(HomeAnswer.self, "display-home", snake: false)
        XCTAssertFalse(home.page.shelves.isEmpty)
        let first = try XCTUnwrap(home.heroes.first)
        XCTAssertEqual(first.card.title, "Alpha One")
        XCTAssertEqual(first.eyebrow, "Continue")
        XCTAssertEqual(first.metaLine, "2024 · PG · 1h 52m")
        XCTAssertEqual(HomeHeroLogic.primary(first).label, "Resume")
        XCTAssertNotNil(HomeHeroLogic.primary(first).assetID)
        // A book has no file to play from here: its button opens the details.
        let book = try XCTUnwrap(home.heroes.first { $0.card.title == "Alpha Rising" })
        XCTAssertEqual(HomeHeroLogic.primary(book).label, "Details")
        XCTAssertLessThanOrEqual(home.heroes.count, HomeHeroLogic.maxSlides)
    }

    func testSongsFixtureCarriesTheSongLineAndHeart() throws {
        let page = try decode(BrowseResponse.self, "display-songs", snake: false).page
        let song = try XCTUnwrap(page.cards.first)
        XCTAssertTrue(ListenLogic.isSong(song))
        XCTAssertEqual(ListenLogic.songLine(song), "Alpha Band · Alpha Songs")
        XCTAssertEqual(ListenLogic.songLength(song), "3:10")
        XCTAssertTrue(ListenLogic.isHearted(song, saved: nil))
        XCTAssertFalse(ListenLogic.isHearted(song, saved: SavedSet()))
        // A song gets no My List plus unless the profile saved it as an album.
        XCTAssertNil(SavedLogic.key(for: song, saved: SavedSet()))
        let album = SavedKey(.album, song.workId?.uuidString ?? "")
        XCTAssertEqual(SavedLogic.key(for: song, saved: SavedSet([SavedItem(key: album)])), album)
        let entry = try XCTUnwrap(ListPlay.entry(song))
        XCTAssertEqual(entry.durationSeconds, 190)
        XCTAssertEqual(entry.kind, .music)
    }

    func testShelfPageFixtureDecodes() throws {
        let page = try decode(DisplayShelfPage.self, "display-shelf-page", snake: false)
        XCTAssertEqual(page.shelf.key, "albums")
        XCTAssertEqual(page.shelf.items.first?.title, "Alpha Songs")
    }

    func testPlaylistsFixtureDecodes() throws {
        let page = try decode(PagedList<Playlist>.self, "playlists", snake: true)
        XCTAssertEqual(page.items.count, 5)
        XCTAssertEqual(page.items[0].isPinned, true)
        XCTAssertTrue(page.items[0].isMosaic)
        XCTAssertFalse(page.items[1].isMosaic)
        XCTAssertTrue(page.items[4].isSmart)
        XCTAssertEqual(PlaylistsLogic.tileLine(page.items[0]), "12 songs · 48 min")
        XCTAssertEqual(PlaylistsLogic.tileLine(page.items[1]), "30 songs · 2 hr 2 min")
        XCTAssertEqual(PlaylistsLogic.tileLine(page.items[3]), "No songs")
        XCTAssertFalse(page.canLoadMore)
    }

    func testPlaylistItemsFixtureDecodes() throws {
        let page = try decode(PagedList<PlaylistSong>.self, "playlist-items", snake: true)
        XCTAssertEqual(page.items.map(\.title), ["Open Road", "Night Lights"])
        XCTAssertEqual(PlaylistsLogic.songLength(page.items[0].durationSeconds), "3:20")
        XCTAssertEqual(PlaylistsLogic.songLine(page.items[0]), "The Drivers · Road Songs")
        XCTAssertNotNil(page.items[0].assetId)
    }

    func testPeopleAndPlacesFixturesDecode() throws {
        let people = try decode(ViewPeoplePage.self, "view-people", snake: true)
        XCTAssertEqual(people.items.first?.displayName, "Ada Lovelace")
        XCTAssertNotNil(people.items.first?.representativeAssetId)
        XCTAssertEqual(people.capability?.message, "Showing people you named or reviewed.")
        let places = try decode(ViewPlacesPage.self, "view-places", snake: true)
        XCTAssertEqual(places.items.first?.key, "paris, france@48.9,2.4")
        XCTAssertEqual(ViewDiscoveryLogic.countText(places.items[0].assetCount ?? 0), "24 photos and videos")
        let items = try decode(ViewItemPage.self, "view-place-items", snake: true)
        XCTAssertEqual(items.items.map(\.displayTitle), ["Eiffel Tower", "River walk"])
    }

    func testSearchFixtureShowsEachTitleOnceTopResultFirst() throws {
        let response = try decode(SearchResponse.self, "display-search", snake: false)
        let groups = SearchLogic.groups(response)
        XCTAssertEqual(groups.first?.title, "Top result")
        XCTAssertEqual(groups.first?.results.first?.title, "Alpha One")
        XCTAssertEqual(groups.flatMap(\.results).filter { $0.title == "Alpha One" }.count, 1)
        // A kind left with nothing is not drawn.
        XCTAssertFalse(groups.contains { $0.key == "watch" })
        XCTAssertEqual(SearchLogic.line(groups[0].results[0]), "Ada Director · 2024")
    }

    func testAlbumDetailsListTheOwnedSongs() throws {
        let listing = try decode(DetailListing.self, "details-album-media-groups", snake: false)
        XCTAssertEqual(listing.groups.map(\.title), ["Tracks"])
        XCTAssertEqual(listing.groups[0].children.map(\.title), ["First Song", "Second Song"])
        XCTAssertTrue(listing.groups[0].children.allSatisfy { $0.entityType == "musicTrack" })
        let target = DetailPlayTarget.resolve(
            assetID: listing.groups[0].children[1].assetID,
            groups: listing.groups, title: "The Fixture Album", artist: nil, artworkPath: nil
        )
        guard case .songs(let songs) = target else { return XCTFail("An album plays its songs") }
        XCTAssertEqual(songs.count, 2)
        XCTAssertTrue(target.offersShuffle)
    }

    func testAnAudiobookListsOneFilePerPart() throws {
        let listing = try decode(DetailListing.self, "details-audiobook-media-groups", snake: false)
        XCTAssertEqual(listing.groups.flatMap(\.children).count, 2)
        let target = DetailPlayTarget.resolve(assetID: nil, groups: listing.groups, title: "Book", artist: nil, artworkPath: nil)
        XCTAssertEqual(target, .oneFile(listing.groups[0].children[0].assetID))
        XCTAssertEqual(OfflineBatchLogic.scopes(listing.groups).first?.label, "All 2 parts")
    }

    func testShowDetailsListEpisodesBySeason() throws {
        let listing = try decode(DetailListing.self, "details-show-sequence", snake: false)
        XCTAssertEqual(Array(listing.groups.map(\.title).prefix(2)), ["Season 1", "Season 2"])
        let first = try XCTUnwrap(listing.groups.first?.children.first)
        XCTAssertEqual(first.entityType, "tvEpisode")
        XCTAssertEqual(first.showID, UUID(uuidString: "11111111-1111-1111-1111-111111111111"))
        XCTAssertEqual(listing.groups[0].children.count, 2)
        XCTAssertEqual(OfflineBatchLogic.scopes(listing.groups)[1].label, "Season 1 (2 episodes)")
    }

    // MARK: Helpers

    private func data(_ name: String) throws -> Data {
        var url = URL(fileURLWithPath: #filePath)
        for _ in 0..<5 { url = url.deletingLastPathComponent() }
        return try Data(contentsOf: url.appendingPathComponent("tests/fixtures/native-client-v1/\(name).json"))
    }

    private func decode<T: Decodable>(_ type: T.Type, _ name: String, snake: Bool) throws -> T {
        let decoder = JSONDecoder()
        if snake { decoder.keyDecodingStrategy = .convertFromSnakeCase }
        return try decoder.decode(T.self, from: data(name))
    }

    private func assertSameJSON(_ body: [String: Any], _ fixture: String) throws {
        let expected = try XCTUnwrap(JSONSerialization.jsonObject(with: data(fixture)) as? NSDictionary)
        let sent = try XCTUnwrap(JSONSerialization.jsonObject(
            with: JSONSerialization.data(withJSONObject: body)
        ) as? NSDictionary)
        XCTAssertEqual(sent, expected)
    }
}
