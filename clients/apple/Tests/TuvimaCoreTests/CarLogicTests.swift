import XCTest
@testable import TuvimaCore

/// CarPlay's rules (`CarLogic.swift`), compared with the contract's car list.
final class CarLogicTests: XCTestCase {
    private let origin = URL(string: "http://localhost:5016")!

    override func tearDown() {
        StubURLProtocol.handler = nil
        StubURLProtocol.seen = []
        super.tearDown()
    }

    private func contractTable(_ name: String) throws -> [[String]] {
        var url = URL(fileURLWithPath: #filePath)
        for _ in 0..<5 { url = url.deletingLastPathComponent() }
        url = url.appendingPathComponent("clients/contracts/v1/player-controls.md")
        let text = try String(contentsOf: url, encoding: .utf8).replacingOccurrences(of: "\r\n", with: "\n")
        let after = try XCTUnwrap(text.components(separatedBy: "<!-- contract-table: \(name) -->\n").dropFirst().first)
        return after.components(separatedBy: "\n").prefix { $0.hasPrefix("|") }.dropFirst(2).map { line in
            line.split(separator: "|").map { $0.trimmingCharacters(in: .whitespaces) }
        }
    }

    private func json(
        _ title: String, _ mediaType: String, grouping: String? = "work", asset: UUID? = UUID(),
        subtitle: String = "Maya Ellis", route: String? = nil
    ) -> String {
        var fields = [
            "\"id\":\"\(UUID().uuidString)\"", "\"mediaType\":\"\(mediaType)\"", "\"title\":\"\(title)\"",
            "\"subtitle\":\"\(subtitle)\"", "\"facts\":[]",
        ]
        if let grouping { fields.append("\"groupingType\":\"\(grouping)\"") }
        if let asset { fields.append("\"assetId\":\"\(asset.uuidString)\"") }
        let action = route.map { "{\"type\":\"open\",\"label\":\"Open\",\"webUrl\":\"\($0)\"}" } ?? ""
        fields.append("\"actions\":[\(action)]")
        return "{\(fields.joined(separator: ","))}"
    }

    private func card(
        _ title: String, _ mediaType: String, grouping: String? = "work", asset: UUID? = UUID(), route: String? = nil
    ) throws -> DisplayCard {
        let text = json(title, mediaType, grouping: grouping, asset: asset, route: route)
        return try JSONDecoder().decode(DisplayCard.self, from: Data(text.utf8))
    }

    private func song(_ title: String, asset: UUID = UUID()) -> PlaybackQueueEntry {
        PlaybackQueueEntry(assetID: asset, title: title, kind: .music, artist: "Maya Ellis", album: "Northern Lights")
    }

    // MARK: Tabs

    func testTheTabsAreTheContractsCarListInOrder() throws {
        let rows = try contractTable("car-list")
        XCTAssertEqual(rows.map { $0[1] }, CarTab.allCases.map(\.title))
        XCTAssertEqual(CarTab.allCases.map(\.title), ["Continue", "Music", "Audiobooks", "Playlists"])
        XCTAssertEqual(CarTab.allCases.count, 4)
    }

    func testMusicHoldsRecentlyPlayedFirstThenArtistsAlbumsAndSongs() {
        XCTAssertEqual(CarLists.musicFolders.map(\.title), ["Recently played", "Artists", "Albums", "Songs"])
        XCTAssertEqual(CarLists.musicFolders.map(\.target), CarMusicFolder.allCases.map { .open(.folder($0)) })
    }

    // MARK: Rows

    func testOnlySongsAudiobooksAndAlbumsAreListedSoNothingInTheCarStartsAVideo() throws {
        let album = UUID()
        let rows = CarLists.rows([
            try card("A Film", "Movie"), try card("An Episode", "TV"), try card("A Book", "Book"),
            try card("A Comic", "Comic"), try card("An Artist", "Music", grouping: "artist"),
            try card("A Song", "Music"), try card("A Story", "Audiobook"),
            try card("Northern Lights", "Music", grouping: "album", route: "/details/musicalbum/\(album.uuidString)?context=listen"),
            try card("No page", "Music", grouping: "album"), try card("No file", "Music", asset: nil),
        ])
        XCTAssertEqual(rows.map(\.title), ["A Song", "A Story", "Northern Lights"])
        XCTAssertEqual(rows[1].entry?.kind, .audiobook)
        XCTAssertEqual(rows[2].target, .open(.album(entityType: "musicalbum", id: album, title: "Northern Lights")))
    }

    func testArtistsOpenTheirSongsOnce() throws {
        let rows = CarLists.artistRows([
            try card("Maya Ellis", "Music", grouping: "artist"), try card("Maya Ellis", "Music", grouping: "artist"),
            try card("A Song", "Music"),
        ])
        XCTAssertEqual(rows.map(\.target), [.open(.artist("Maya Ellis"))])
    }

    func testAListShowsEachFileOnceAndStaysWithinTheCarsLimit() {
        let same = UUID()
        XCTAssertEqual(CarLists.songRows([song("A", asset: same), song("B", asset: same)]).count, 1)
        XCTAssertEqual(CarLists.songRows((0..<80).map { song("\($0)") }).count, 50)
        XCTAssertEqual(CarLists.songRows((0..<80).map { song("\($0)") }, limit: 12).count, 12)
        XCTAssertEqual(CarLists.limit(system: 500), 50)
        XCTAssertEqual(CarLists.limit(system: 12), 12)
        XCTAssertEqual(CarLists.limit(system: -1), 0)
    }

    func testEmptyPlaylistsAreLeftOut() throws {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        let playlists = try ["Road trip": 12, "New ideas": 0].sorted { $0.key > $1.key }.map { name, count in
            try decoder.decode(Playlist.self, from: Data(
                "{\"id\":\"\(UUID().uuidString)\",\"name\":\"\(name)\",\"item_count\":\(count)}".utf8
            ))
        }
        XCTAssertEqual(CarLists.playlistRows(playlists).map(\.title), ["Road trip"])
    }

    // MARK: Pressing

    func testASongPlaysItsListFromThereAndAnAudiobookPlaysAlone() throws {
        let rows = CarLists.songRows([song("One"), song("Two"), song("Three")])
        let request = try XCTUnwrap(CarLists.playRequest(rows, pressed: rows[1], source: "Road trip"))
        XCTAssertEqual(request.entries.map(\.title), ["One", "Two", "Three"])
        XCTAssertEqual(request.startIndex, 1)
        XCTAssertEqual(request.source, "Road trip")

        let mixed = CarLists.rows([try card("A Song", "Music"), try card("A Story", "Audiobook")])
        let book = try XCTUnwrap(CarLists.playRequest(mixed, pressed: mixed[1], source: "Continue"))
        XCTAssertEqual(book.entries.map(\.title), ["A Story"])
        XCTAssertNil(CarLists.playRequest(CarLists.musicFolders, pressed: CarLists.musicFolders[0], source: "Music"))
    }

    // MARK: Words

    func testEmptyAndOfflineWordsAreThePhoneApps() {
        XCTAssertEqual(CarWords.empty(.folder(.artists)), "No artists yet.")
        XCTAssertEqual(CarWords.empty(.folder(.songs)), "No songs yet.")
        XCTAssertEqual(CarWords.empty(.tab(.playlists)), PlaylistsLogic.emptyList)
        XCTAssertEqual(CarWords.empty(.tab(.continueListening)), "Nothing here yet.")
        let gone = URLError(.notConnectedToInternet)
        XCTAssertEqual(CarWords.failure(gone, source: .tab(.audiobooks)), "Can't reach your Library server")
        XCTAssertEqual(CarWords.failure(gone, source: .tab(.playlists)), PlaylistsLogic.offlineList)
        XCTAssertEqual(
            CarWords.failure(TuvimaClientError.http(404, ""), source: .playlist(id: UUID(), name: "x")),
            "That playlist is not available."
        )
    }

    // MARK: Now playing

    private func state(
        _ kind: PlaybackKind?, visible: Bool = true, chapters: Bool = false, next: Bool = true, upcoming: Bool = false
    ) -> CarNowPlayingState {
        CarNowPlaying.state(
            kind: kind, visible: visible, shuffled: true, repeatChoice: .off, hasChapters: chapters,
            canPrevious: true, canNext: next, hasUpcoming: upcoming
        )
    }

    func testMusicHasUpNextShuffleAndRepeat() {
        let music = state(.music)
        XCTAssertEqual(music.buttons, [CarButton(.shuffle, selected: true), CarButton(.repeatMode)])
        XCTAssertTrue(music.upNext)
    }

    func testAnAudiobookHasSpeedInPlaceOfShuffleAndRepeatAndChapterButtonsWhenItHasChapters() {
        XCTAssertEqual(state(.audiobook).buttons.map(\.kind), [.speed])
        XCTAssertFalse(state(.audiobook).upNext)
        let chapters = state(.audiobook, chapters: true, next: false)
        XCTAssertEqual(chapters.buttons.map(\.kind), [.previousChapter, .speed, .nextChapter])
        XCTAssertEqual(chapters.buttons.map(\.enabled), [true, true, false])
    }

    func testALockedVaultItemAndAVideoShowNoButtons() {
        XCTAssertEqual(state(.music, visible: false), .hidden)
        XCTAssertEqual(state(.film), .hidden)
        XCTAssertEqual(state(nil), .hidden)
    }

    func testAnAudiobookInTheCarShowsSkipsInPlaceOfPreviousAndNext() {
        XCTAssertFalse(CarNowPlaying.allowsTrackCommands(kind: .audiobook, inCar: true))
        XCTAssertTrue(CarNowPlaying.allowsTrackCommands(kind: .audiobook, inCar: false))
        XCTAssertTrue(CarNowPlaying.allowsTrackCommands(kind: .music, inCar: true))
    }

    func testASongShowsArtistAndAlbumApartAndABookKeepsItsChapterLine() {
        let lines = CarNowPlaying.lines(song("One"), line2: "Maya Ellis · Northern Lights")
        XCTAssertEqual(lines.artist, "Maya Ellis")
        XCTAssertEqual(lines.album, "Northern Lights")
        let book = PlaybackQueueEntry(assetID: UUID(), title: "The Way Beyond", kind: .audiobook, author: "Maya Ellis")
        let chapter = CarNowPlaying.lines(book, line2: "Maya Ellis · Chapter 8")
        XCTAssertEqual(chapter.artist, "Maya Ellis · Chapter 8")
        XCTAssertNil(chapter.album)
    }

    func testSpeedStepsThroughTheContractsPresets() throws {
        XCTAssertEqual(try contractTable("speed-presets").compactMap { Double($0[0]) }, PlaybackSpeed.presets)
        XCTAssertEqual(CarNowPlaying.nextSpeed(0.75), 1)
        XCTAssertEqual(CarNowPlaying.nextSpeed(1.1), 1.25)
        XCTAssertEqual(CarNowPlaying.nextSpeed(2), 0.75)
        XCTAssertEqual(CarNowPlaying.nextSpeed(2.6), 0.75)
    }

    // MARK: Reading

    func testEachListReadsAnExistingRoute() async throws {
        StubURLProtocol.seen = []
        StubURLProtocol.handler = { request in
            let path = request.url?.path ?? ""
            if path.hasPrefix("/api/v1/display/shelves/") { return (404, "{}") }
            if path == "/api/v1/display/continue" || request.url?.query?.contains("grouping=home") == true {
                return (200, "{\"key\":\"listen\",\"title\":\"Listen\",\"shelves\":[]}")
            }
            return (404, "{}")
        }
        let api = try makeClient()
        let continuing = try await api.carRows(.tab(.continueListening))
        let recent = try await api.carRows(.folder(.recentlyPlayed))
        // A shelf the Engine does not have is an empty list, not a failure.
        let artists = try await api.carRows(.folder(.artists))
        let music = try await api.carRows(.tab(.music))
        XCTAssertTrue(continuing.isEmpty && recent.isEmpty && artists.isEmpty)
        XCTAssertEqual(music.count, 4)
        XCTAssertEqual(
            StubURLProtocol.seen.compactMap { $0.url?.path },
            ["/api/v1/display/continue", "/api/v1/display/browse", "/api/v1/display/shelves/artists"]
        )
    }

    func testAnArtistListsOnlyThatArtistsSongs() async throws {
        let cards = [json("Mine", "Music", subtitle: "Maya Ellis"), json("Other", "Music", subtitle: "Maya")]
        StubURLProtocol.handler = { _ in
            (200, "{\"catalog\":[\(cards.joined(separator: ","))],\"shelves\":[],\"totalCount\":2}")
        }
        let rows = try await makeClient().carRows(.artist("Maya Ellis"))
        XCTAssertEqual(rows.map(\.title), ["Mine"])
        XCTAssertTrue(StubURLProtocol.seen.last?.url?.query?.contains("creator=Maya%20Ellis") == true)
    }

    private func makeClient() throws -> TuvimaAPIClient {
        let store = MemoryTokenStore()
        try store.save(
            ClientToken(
                accessToken: "token", refreshToken: "refresh", expiresAt: Date().addingTimeInterval(3600),
                scope: "library.read playback.read", deviceID: UUID(), profileID: UUID()
            ),
            for: origin
        )
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [StubURLProtocol.self]
        return try TuvimaAPIClient(
            serverAddress: origin.absoluteString, clientVersion: "test", deviceName: "Test phone",
            store: store, session: URLSession(configuration: configuration)
        )
    }
}
