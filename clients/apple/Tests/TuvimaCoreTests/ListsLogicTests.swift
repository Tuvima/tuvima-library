import XCTest
@testable import TuvimaCore

/// The list screens' rules and routes, as the Android phone app has them.
final class ListsLogicTests: XCTestCase {
    private let a = UUID(uuidString: "00000000-0000-0000-0000-00000000000a")!

    func testRoutes() {
        XCTAssertEqual(ClientRoutes.profileSaved(SavedKey(.tvShow, "AB")), "/api/v1/profile-state/saved/tvshow/ab")
        XCTAssertEqual(
            ClientRoutes.myListGrid(sort: .title, type: "movie", offset: 48),
            "/api/v1/display/grids/personal/my-list?sort=title&type=movie&offset=48&limit=48"
        )
        XCTAssertEqual(ClientRoutes.recent(type: "watch"), "/api/v1/display/recent?type=watch&limit=18")
        XCTAssertEqual(
            ClientRoutes.listenShelf("albums", offset: 24),
            "/api/v1/display/shelves/albums?lane=listen&mediaType=Music&grouping=home&offset=24&limit=24"
        )
        XCTAssertEqual(
            ClientRoutes.viewPlaceItems("paris, france@48.9,2.4"),
            "/api/v1/view/places/paris%2C%20france%4048.9%2C2.4/items?limit=100"
        )
        XCTAssertEqual(ClientRoutes.playlists(), "/api/v1/collections/playlists?limit=50")
        XCTAssertEqual(
            ClientRoutes.playlistItems(a, cursor: "2"),
            "/api/v1/collections/00000000-0000-0000-0000-00000000000a/items?cursor=2&limit=200"
        )
    }

    func testSavedKeys() {
        XCTAssertEqual(SavedLogic.key(entityType: "tvEpisode", id: "e", showID: "s"), SavedKey(.tvShow, "s"))
        XCTAssertNil(SavedLogic.key(entityType: "tvEpisode", id: "e"))
        XCTAssertEqual(SavedLogic.key(entityType: "audiobook", id: "x")?.kind, .audiobook)
        XCTAssertEqual(SavedLogic.key(entityType: "musicalbum", id: "x")?.kind, .album)
        XCTAssertNil(SavedLogic.key(entityType: "collection", id: "x"))
        XCTAssertEqual(SavedKind.allCases.map(\.route), [
            "movie", "tvshow", "book", "comic", "audiobook", "album", "song", "collection", "playlist",
        ])
    }

    func testMyListWords() {
        XCTAssertEqual(MyListLogic.countText(1, pickedKind: nil), "1 title")
        XCTAssertEqual(MyListLogic.countText(1204, pickedKind: "tv"), "1,204 TV shows")
        XCTAssertEqual(MyListLogic.countText(1, pickedKind: "music"), "1 album")
        XCTAssertEqual(MyListLogic.removedText(1), "Removed from My List.")
        XCTAssertEqual(MyListLogic.removedText(3), "3 titles removed from My List.")
        XCTAssertFalse(MyListLogic.showsChips([MyListKind(value: "movie", label: "Movies", count: 3)]))
    }

    func testSelectMode() {
        let b = UUID()
        var selection = MyListSelection.off.toggled(a)
        XCTAssertEqual(selection, .off)
        selection = selection.started().toggled(a)
        XCTAssertEqual(selection.label, "1 selected")
        XCTAssertTrue(selection.canRemove)
        XCTAssertTrue(selection.selectingAll([a, b]).allSelected([a, b]))
        XCTAssertEqual(selection.retaining([b]).count, 0)
        XCTAssertEqual(selection.cleared().label, "Select titles")
    }

    func testAQueueIsCutAroundTheStartAndHoldsEachFileOnce() {
        let entries = (0..<150).map { PlaybackQueueEntry(assetID: UUID(), title: "\($0)", kind: .music) }
        let request = ListPlay.request(entries + [entries[0]], startingAt: entries[140].assetID, source: " Songs ")
        XCTAssertEqual(request?.entries.count, 100)
        XCTAssertEqual(request?.entries.first?.title, "50")
        XCTAssertEqual(request?.startIndex, 90)
        XCTAssertEqual(request?.source, "Songs")
        let shuffled = ListPlay.shuffledRequest(entries, source: "x")
        XCTAssertEqual(shuffled?.entries.count, 100)
        XCTAssertEqual(shuffled?.shuffled, true)
        // The cut list keeps the playlist's order.
        let order = shuffled?.entries.compactMap { Int($0.title) } ?? []
        XCTAssertEqual(order, order.sorted())
        XCTAssertNil(ListPlay.request([], source: nil))
    }

    func testPlaylistRules() {
        XCTAssertEqual(PlaylistsLogic.totalLength(10800), "3 hr")
        XCTAssertEqual(PlaylistsLogic.songLength(3700), "1:01:40")
        XCTAssertEqual(PlaylistsLogic.coverLayout(mosaic: true, songCovers: ["a", "a", "b", nil]), ["a"])
        XCTAssertEqual(PlaylistsLogic.coverLayout(mosaic: true, songCovers: ["a", "b", "c", "d", "e"]).count, 4)
        XCTAssertNil(PlaylistsLogic.offlineNote(online: true, heldCount: 0))
        XCTAssertEqual(PlaylistsLogic.offlineNote(online: false, heldCount: 0), PlaylistsLogic.offlineNothingHeld)
        XCTAssertEqual(PlaylistsLogic.partialNote(shown: 10000, total: 12000), "Showing the first 10,000 of 12,000 songs.")
        XCTAssertEqual(PlaylistsLogic.id(fromRoute: "/listen/music/playlists/\(a.uuidString)?x=1"), a)
        XCTAssertNil(PlaylistsLogic.id(fromRoute: "/listen/music/playlists/system/favorites"))
        XCTAssertEqual(PlaylistsLogic.errorMessage(TuvimaClientError.http(404, "")), "That playlist is not available.")
        XCTAssertEqual(listErrorMessage(TuvimaClientError.http(404, "")), "That item is not available.")
    }

    func testHomeRowsAreContinueThenMyListThenTheShelvesOnce() throws {
        let json = #"{"id":"\#(a.uuidString)","mediaType":"Movie","title":"A","facts":[],"actions":[]}"#
        let card = try JSONDecoder().decode(DisplayCard.self, from: Data(json.utf8))
        let rows = HomeHeroLogic.shelves(
            continuing: [DisplayShelf(key: "continue-watching", title: "Keep watching", items: [card])],
            home: ["continue", "my-list", "new"].map { DisplayShelf(key: $0, title: $0, items: [card]) },
            myList: [card]
        )
        XCTAssertEqual(rows.map(\.title), ["Continue", "My List", "new"])
    }

    func testDetailMenuAndBatchMessages() {
        let items = DetailMenuLogic.items(
            canSave: true, isSaved: true, canDownload: true, downloadLabel: "Download", downloadEnabled: true,
            canDownloadNextEpisodes: true, canDownloadAll: true
        )
        XCTAssertEqual(items.map(\.label), ["Remove from My List", "Download", "Download next episodes", "Download all…"])
        let children = (0..<3).map {
            DetailChild(assetID: UUID(), title: "\($0)", entityType: "musicTrack", groupKey: "tracks", groupTitle: "Tracks")
        }
        let plan = OfflineBatchLogic.plan(
            children, held: [children[0].assetID], committedBytes: 0, capBytes: 10, listedCount: 0, estimate: { _ in 8 }
        )
        XCTAssertEqual(plan.toQueue.count, 1)
        XCTAssertEqual(plan.stop, .storageCap)
        XCTAssertEqual(
            OfflineBatchLogic.message(plan, noun: "song"),
            "Started 1 song. Track them under Downloads. 1 already in your downloads. "
                + "Stopped at the storage limit; delete a download or raise the limit in Settings."
        )
    }

    func testSearchWords() {
        XCTAssertNil(SearchLogic.queryToSend(" a "))
        XCTAssertEqual(SearchLogic.noResults(" dune "), "No results for “dune”.")
    }
}

final class SavedSeriesKeyTests: XCTestCase {
    func testASeriesOrSeasonPageIsNeverSavedAsAMediaKind() {
        for type in ["bookseries", "comicseries", "movieseries", "tvseason"] {
            XCTAssertNil(SavedLogic.key(entityType: type, id: UUID().uuidString), type)
        }
    }
}
