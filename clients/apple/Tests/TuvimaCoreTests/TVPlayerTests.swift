import XCTest
@testable import TuvimaCore

private let first = UUID(uuidString: "11111111-1111-1111-1111-111111111111")!
private let second = UUID(uuidString: "22222222-2222-2222-2222-222222222222")!
private let third = UUID(uuidString: "33333333-3333-3333-3333-333333333333")!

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

private func rows(_ panel: TVPanel) -> [TVRow] {
    (panel.body + panel.footer).compactMap { if case .row(let row) = $0 { return row } else { return nil } }
}

private let show = ShowEpisodes(showTitle: "Shimmer and Shine", seasons: [
    ShowSeason(id: "1", title: "Season 1", episodes: [
        ShowEpisode(assetID: first, workID: second, season: 1, number: 1, title: "The First Wish", duration: "22 min"),
        ShowEpisode(assetID: second, season: 1, number: 2, title: "Pet Show", description: "A spell.", duration: "22 min"),
    ]),
    ShowSeason(id: "2", title: "Season 2", episodes: [ShowEpisode(assetID: third, season: 2, number: 1, title: "Later")]),
])

final class TVKeyMapTests: XCTestCase {
    func testFinishTimeUsesActualRateAndResumeClock() {
        let now = Date(timeIntervalSince1970: 86340)
        func finish(_ rate: Double, _ duration: Double? = 130, playing: Bool = true) -> Date? {
            TVPlayerLogic.finishTime(position: 10, duration: duration, rate: rate, playing: playing, now: now)
        }
        XCTAssertEqual(finish(1), now.addingTimeInterval(120))
        XCTAssertEqual(finish(2), now.addingTimeInterval(60))
        XCTAssertNil(finish(1, playing: false))
        XCTAssertNil(finish(0))
        XCTAssertNil(finish(.nan))
        XCTAssertNil(finish(1, nil))
        XCTAssertNil(finish(1, .infinity))
        XCTAssertNil(finish(1, 10))
        XCTAssertEqual(TVPlayerLogic.finishTime(position: 100, duration: 130, rate: 0.5, playing: true,
                                              now: now.addingTimeInterval(30)), now.addingTimeInterval(90))
    }

    func testPlaybackInformationSeparatesSourceFromDeliveredVideo() throws {
        func manifest(_ rung: String) throws -> PlayerManifest {
            let json = """
            {"assetId":"\(first)","recommendedDelivery":"hls","technical":{"height":1080,"audioCodec":"aac"},
             "playbackPath":{"rung":"\(rung)"}}
            """
            return try JSONDecoder().decode(PlayerManifest.self, from: Data(json.utf8))
        }
        let stream = try manifest("repackage")
        let source = ["Source video: 1080p", "Source audio: AAC"]
        XCTAssertEqual(stream.informationLines(isDownload: false, deliveredHeight: 720).map { "\($0.0): \($0.1)" },
                       source + ["Delivery: Repackaged", "Delivered video: 720p"])
        XCTAssertEqual(stream.informationLines(isDownload: true).map { "\($0.0): \($0.1)" }, source)
        XCTAssertEqual(try manifest("unknown").informationLines(isDownload: false).map { "\($0.0): \($0.1)" }, source)
    }

    private func effect(_ action: TVKeyAction, _ state: TVKeyState = TVKeyState(overlayVisible: true)) -> TVKeyEffect {
        TVKeyMap.effect(state, action)
    }

    func testEveryRowOfTheContractKeyTableActs() throws {
        let table = try contractTable("tv-keys").map { $0[0] }
        XCTAssertEqual(table, [
            "Any key", "Left and Right with the timeline focused", "Left and Right elsewhere", "Up and Down",
            "Select", "Play/Pause", "Rewind", "Fast-forward", "Back",
        ])
        let hidden = TVKeyState(overlayVisible: false)
        for key in [TVKeyAction.up, .down, .left, .right, .select] { XCTAssertEqual(effect(key, hidden), .showOverlay) }
        let timeline = TVKeyState(overlayVisible: true, zone: .timeline)
        XCTAssertEqual(effect(.left, timeline), .skipBack)
        XCTAssertEqual(effect(.right, timeline), .skipForward)
        for key in [TVKeyAction.left, .right, .up, .down, .select] { XCTAssertEqual(effect(key), .move) }
        XCTAssertEqual(effect(.playPause), .togglePlay)
        XCTAssertEqual(effect(.rewind, hidden), .skipBack)
        XCTAssertEqual(effect(.fastForward), .skipForward)
    }

    func testBackClosesAPanelThenTheOverlayThenLeaves() {
        XCTAssertEqual(effect(.back, TVKeyState(overlayVisible: true, panelOpen: true, panelNested: true)), .panelBack)
        XCTAssertEqual(effect(.back, TVKeyState(overlayVisible: true, panelOpen: true)), .closePanel)
        XCTAssertEqual(effect(.back), .hideOverlay)
        XCTAssertEqual(effect(.back, TVKeyState(overlayVisible: false)), .closePlayer)
    }

    func testTheEndCardOwnsBackAndTheArrowsButNotPlayback() {
        let card = TVKeyState(overlayVisible: false, endCard: true)
        XCTAssertEqual(effect(.back, card), .cancelEndCard)
        XCTAssertEqual(effect(.left, card), .move)
        XCTAssertEqual(effect(.playPause, card), .togglePlay)
        XCTAssertEqual(effect(.back, TVKeyState(overlayVisible: true, panelOpen: true, endCard: true)), .closePanel)
        XCTAssertEqual(TVPlayerLogic.endCardPlayNow, 1)
        XCTAssertEqual(TVPlayerLogic.endCardFocus(1, .left), 0)
        XCTAssertEqual(TVPlayerLogic.endCardFocus(0, .right), 1)
        XCTAssertEqual(TVPlayerLogic.endCardFocus(0, .down), 0)
    }

    func testFocusStartsOnPlayAndMovesBetweenTheRows() {
        var focus = TVFocus()
        XCTAssertEqual(focus.zone, .transport)
        XCTAssertEqual(focus.transportIndex, 2)
        focus = TVControlsFocus.move(focus, .up, transportCount: 5, toolCount: 4)
        XCTAssertEqual(focus.zone, .timeline)
        focus = TVControlsFocus.move(focus, .down, transportCount: 5, toolCount: 4)
        focus = TVControlsFocus.move(focus, .down, transportCount: 5, toolCount: 4)
        XCTAssertEqual(focus.zone, .tools)
        for _ in 0..<6 { focus = TVControlsFocus.move(focus, .right, transportCount: 5, toolCount: 4) }
        XCTAssertEqual(focus.toolIndex, 3)
        XCTAssertEqual(focus.zone, .tools, "without a panel Right stops at the last tool")
        focus.panelOpen = true
        focus = TVControlsFocus.move(focus, .right, transportCount: 5, toolCount: 4)
        XCTAssertEqual(focus.zone, .panel)
        let tools = TVPlayerLogic.tools(kind: .episode, hasEpisodes: true, canBookmark: true, hasChapters: false)
        let left = TVControlsFocus.leavePanel(focus, panel: .subtitleAppearance, tools: tools)
        XCTAssertEqual(left.zone, .tools)
        XCTAssertTrue(left.panelOpen)
        XCTAssertEqual(tools[left.toolIndex].key, "audio-subtitles")
    }

    func testEpisodesArrivingDoesNotChangeSelectOrWhereBackReturns() {
        let old = TVPlayerLogic.tools(kind: .episode, hasEpisodes: false, canBookmark: true, hasChapters: false)
        let loaded = TVPlayerLogic.tools(kind: .episode, hasEpisodes: true, canBookmark: true, hasChapters: false)
        let down = TVControlsFocus.move(TVFocus(), .down, transportCount: 5, toolCount: old.count)
        let held = down.kept(transportCount: 5, previousTools: old, tools: loaded, panelOpen: false)
        XCTAssertEqual(held.zone, .tools)
        XCTAssertEqual(loaded[held.toolIndex].key, "audio-subtitles")

        var panel = down
        panel.zone = .panel
        panel = panel.kept(transportCount: 5, previousTools: old, tools: loaded, panelOpen: true)
        XCTAssertEqual(panel.zone, .panel)
        let back = TVControlsFocus.leavePanel(panel, panel: .audioSubtitles, tools: loaded, closing: true)
        XCTAssertEqual(held, back)
        XCTAssertEqual(back.kept(transportCount: 5, previousTools: loaded, tools: old, panelOpen: false), down)
    }

    func testAMissingToolReturnsToPlayAndNeverSelectsLeave() {
        let old = TVPlayerLogic.tools(kind: .film, hasEpisodes: false, canBookmark: false, hasChapters: false, inRoom: true, chat: true)
        let tools = TVPlayerLogic.tools(kind: .film, hasEpisodes: false, canBookmark: false, hasChapters: false, inRoom: true)
        let focus = TVFocus(zone: .tools, transportIndex: 4, toolIndex: old.count - 2)
        XCTAssertEqual(focus.kept(transportCount: 5, previousTools: old, tools: tools, panelOpen: false), TVFocus())
        XCTAssertEqual(TVControlsFocus.leavePanel(focus, panel: .chat, tools: tools, closing: true), TVFocus())
        let book = TVPlayerLogic.tools(kind: .audiobook, hasEpisodes: false, canBookmark: false, hasChapters: true)
        XCTAssertEqual(book.map { TVPanelID.of(tool: $0.key) }, [.chapters])
        XCTAssertTrue(TVPlayerLogic.tools(kind: .audiobook, hasEpisodes: false, canBookmark: false, hasChapters: false).isEmpty)
    }

    func testFocusNeverRestsOnAToolThatIsGone() {
        let focus = TVFocus(zone: .tools, toolIndex: 3).kept(transportCount: 5, previousTools: [], tools: [], panelOpen: false)
        XCTAssertEqual(focus.zone, .transport)
        XCTAssertEqual(focus.toolIndex, 0)
    }

    func testTheToolRowIsTheTelevisionOne() {
        func tools(_ kind: PlaybackKind, episodes: Bool = true) -> [String] {
            TVPlayerLogic.tools(kind: kind, hasEpisodes: episodes, canBookmark: true, hasChapters: true).map(\.label)
        }
        XCTAssertEqual(tools(.episode), ["Episodes", "Audio & subtitles", "Bookmarks", "Playback settings"])
        XCTAssertEqual(tools(.film), ["Audio & subtitles", "Bookmarks", "Playback settings"])
        XCTAssertEqual(tools(.lesson), ["Lessons", "Audio & subtitles", "Bookmarks", "Playback settings"])
        XCTAssertEqual(tools(.lesson, episodes: false).first, "Audio & subtitles")
        XCTAssertEqual(tools(.music), ["Lyrics"])
        XCTAssertEqual(tools(.audiobook), ["Chapters"])
    }

    func testTheOverlayStaysWhileSomethingNeedsIt() {
        XCTAssertTrue(TVPlayerLogic.overlayMayHide(kind: .film, paused: false, panelOpen: false, finderOpen: false, endCard: false))
        XCTAssertFalse(TVPlayerLogic.overlayMayHide(kind: .film, paused: false, panelOpen: true, finderOpen: false, endCard: false))
        XCTAssertFalse(TVPlayerLogic.overlayMayHide(kind: .film, paused: true, panelOpen: false, finderOpen: false, endCard: false))
        XCTAssertFalse(TVPlayerLogic.overlayMayHide(kind: .music, paused: false, panelOpen: false, finderOpen: false, endCard: false))
        XCTAssertEqual(TVPlayerLogic.overlayHideSeconds, 5)
        XCTAssertFalse(TVPlayerLogic.pausedDetailsVisible(paused: true, panelOpen: true, endCard: false))
    }

    func testAPlayPausePressSeenTwiceActsOnce() {
        var debounce = TVRemoteDebounce()
        XCTAssertTrue(debounce.accept(source: "press", at: 10))
        XCTAssertFalse(debounce.accept(source: "command", at: 10.1))
        XCTAssertTrue(debounce.accept(source: "press", at: 10.2), "two real presses both count")
        XCTAssertTrue(debounce.accept(source: "command", at: 12))
    }
}

final class TVPanelTests: XCTestCase {
    private let now = TVPlayingNow(assetID: first, playing: true, position: 143, duration: 1361)

    func testEpisodesOpenOnTheCurrentRowWithUpNextAndAutoplay() {
        let panel = TVPanels.episodes(show, season: 0, lessons: false, now: now, autoplay: true)
        XCTAssertEqual(panel.title, "Episodes")
        XCTAssertEqual(panel.focusedKey(TVPanelFocus(panel.initialIndex)), "ep:\(first.uuidString)")
        XCTAssertEqual(rows(panel)[0].trailing, "2 episodes")
        XCTAssertEqual(rows(panel)[1].title, "1 · The First Wish")
        XCTAssertEqual(rows(panel)[1].detail, "Playing · 2:23 of 22:41")
        XCTAssertEqual(rows(panel)[2].chip, "Up next")
        XCTAssertEqual(panel.footer, [.toggle(key: "autoplay", label: "Autoplay next episode", on: true)])
    }

    func testAudioSubtitlesStartWithOffAndOfferFindOnlyWhenReady() {
        let tracks = [
            PlayerSubtitleTrack(language: "English", deliveryUrl: "/stream/a"),
            PlayerSubtitleTrack(language: "Picture", deliveryUrl: nil),
        ]
        let audio = [
            TVAudioTrack(id: 0, name: "English", codec: "eac3", channels: 6, selected: true),
            TVAudioTrack(id: 1, name: "Commentary", commentary: true),
            TVAudioTrack(id: 2, name: "Spanish"),
        ]
        let panel = TVPanels.audioSubtitles(audio: audio, subtitles: tracks, selectedSubtitle: nil, canFind: false)
        XCTAssertEqual(rows(panel).map(\.key), ["audio:0", "audio:2", "audio:1", "sub:off", "sub:0", "appearance"])
        XCTAssertEqual(rows(panel)[0].detail, "Dolby Digital Plus · 5.1")
        XCTAssertEqual(rows(panel)[2].title, "Commentary · Director commentary")
        XCTAssertEqual(panel.focusKey, "sub:off")
        let ready = TVPanels.audioSubtitles(audio: [], subtitles: tracks, selectedSubtitle: 0, canFind: true)
        XCTAssertEqual(rows(ready).last?.title, "Find subtitles…")
        XCTAssertEqual(ready.focusKey, "sub:0")
    }

    func testBookmarksAreMineFirstWithTheChoiceOnlyWhenThereIsAGlobalSet() {
        let mine = PlayerBookmark(id: first, positionSeconds: 130, label: "Genie bottle")
        let panel = TVPanels.bookmarks(
            [mine], tab: .mine, position: 462, loaded: true, failed: false, confirmDelete: nil, ticksOn: true
        )
        XCTAssertEqual(panel.focusedKey(TVPanelFocus(panel.initialIndex)), "add")
        XCTAssertEqual(rows(panel)[0].title, "Bookmark at 7:42")
        XCTAssertEqual(rows(panel)[1].actions.map(\.label), ["Edit", "Delete"])
        XCTAssertFalse(panel.body.contains { if case .segment = $0 { return true } else { return false } })

        let global = PlayerBookmark(id: second, positionSeconds: 10, ownerName: "Ann", isYours: false, inEveryone: true)
        let both = TVPanels.bookmarks(
            [mine, global], tab: .mine, position: 0, loaded: true, failed: false, confirmDelete: first, ticksOn: false
        )
        XCTAssertEqual(
            both.body.first,
            .segment(key: "tab", options: [TVChoice("mine", "Mine · 1"), TVChoice("global", "Global · 1")], selected: "mine")
        )
        XCTAssertEqual(rows(both)[1].actions.map(\.label), ["Delete", "Keep"])
        let shown = TVPanels.bookmarks(
            [mine, global], tab: .global, position: 0, loaded: true, failed: false, confirmDelete: nil, ticksOn: false
        )
        XCTAssertEqual(rows(shown)[1].actions, [])
        XCTAssertEqual(rows(shown)[1].detail, "Bookmark at 0:10 · Ann")
    }

    func testSpeedTicksOnlyAnEqualPresetAndStepsFinely() {
        let panel = TVPanels.speed(1.25)
        XCTAssertEqual(rows(panel).filter(\.checked).map(\.title), ["1.25×"])
        XCTAssertTrue(rows(TVPanels.speed(1.3)).filter(\.checked).isEmpty)
        let (_, effect) = TVPanelKeys.reduce(panel, TVPanelFocus(panel.initialIndex), .right)
        XCTAssertEqual(effect, .adjust("speed-fine", 1))
        XCTAssertEqual(TVPlayerLogic.steppedSpeed(1.25, by: 1), 1.3)
        XCTAssertEqual(TVPlayerLogic.steppedSpeed(3, by: 1), 3)
    }

    func testPanelKeysReachTheHeaderTheRowButtonsAndLeaveToTheLeft() {
        let panel = TVPanel(id: .speed, title: "Speed", back: true, body: [
            .row(TVRow("a", "A", actions: [TVChoice("delete", "Delete")])),
            .segment(key: "s", options: [TVChoice("x", "X"), TVChoice("y", "Y")], selected: "x"),
        ])
        var (focus, effect) = TVPanelKeys.reduce(panel, TVPanelFocus(0), .up)
        XCTAssertEqual(focus.index, -1)
        XCTAssertEqual(TVPanelKeys.reduce(panel, focus, .select).1, .activate(TVPanelKeys.headerBack))
        XCTAssertEqual(
            TVPanelKeys.reduce(panel, TVPanelFocus(-1, 1), .select).1, .activate(TVPanelKeys.headerClose)
        )
        (focus, effect) = TVPanelKeys.reduce(panel, TVPanelFocus(0), .right)
        XCTAssertEqual(focus, TVPanelFocus(0, 1))
        XCTAssertEqual(TVPanelKeys.reduce(panel, focus, .select).1, .activate("a", action: "delete"))
        XCTAssertEqual(TVPanelKeys.reduce(panel, TVPanelFocus(0), .left).1, .leave)
        XCTAssertEqual(TVPanelKeys.reduce(panel, TVPanelFocus(1), .right).1, .choose("s", option: "y"))
        XCTAssertEqual(TVPanelKeys.reduce(panel, TVPanelFocus(1), .left).1, .leave)
        XCTAssertEqual(effect, .none)
        let empty = TVPanels.playbackInformation([("Video", "1080p")])
        XCTAssertEqual(empty.initialIndex, -1)
    }

    func testSettingsChaptersAndLyricsUseTheContractWords() {
        let settings = TVPanels.playbackSettings(speed: 1, skip: SkipSeconds(back: 10, forward: 30))
        XCTAssertEqual(
            rows(settings).map(\.title),
            ["Playback speed", "Skip back", "Skip forward", "Playback information", "Reset playback preferences"]
        )
        XCTAssertEqual(rows(TVPanels.skipChoices(forward: true, current: 30)).map(\.title), ["10 s", "15 s", "30 s", "60 s"])
        let chapters = [PlayerChapter(title: "One", startSeconds: 0), PlayerChapter(title: "Two", startSeconds: 60)]
        let panel = TVPanels.chapters(chapters, position: 70, duration: 120, wholeBook: false)
        XCTAssertEqual(panel.body.first, .label("Chapter 2 of 2"))
        XCTAssertEqual(panel.focusKey, "ch:1")
        XCTAssertEqual(rows(panel)[0].detail, "Finished")
        XCTAssertEqual(rows(TVPanels.lyrics(hasLyrics: false, canFind: true)).first?.title, "Find lyrics")
        XCTAssertEqual(rows(TVPanels.lyrics(hasLyrics: true, canFind: true)).first?.title, "Find another")
        XCTAssertTrue(TVPanels.lyrics(hasLyrics: true, canFind: false).footer.isEmpty)
    }
}

final class TVFindKeyTests: XCTestCase {
    private func start() -> TVFindKeyState { .initial(rowCount: 3, languageCount: 2, languageAvailable: true) }

    private func after(_ keys: [TVKeyAction], from state: TVFindKeyState) -> (TVFindKeyState, TVFindEffect) {
        keys.reduce((state, TVFindEffect.none)) { TVFindKeys.reduce($0.0, $1) }
    }

    func testTheContractFindAnotherKeys() throws {
        XCTAssertEqual(try contractTable("find-another-keys").count, 7)
        XCTAssertEqual(after([.down], from: start()).1, .rowFocused(1))
        XCTAssertEqual(after([.up], from: start()).0.zone, .language)
        XCTAssertEqual(after([.right], from: start()).0.zone, .pane)
        XCTAssertEqual(after([.right, .right], from: start()).0.zone, .useThis)
        XCTAssertEqual(after([.right, .left], from: start()).0.zone, .list)
        let words = after([.select], from: start())
        XCTAssertEqual(words.1, .openFullWords(0))
        XCTAssertEqual(words.0.zone, .useThis)
        XCTAssertEqual(after([.select], from: words.0).1, .apply(0))
        XCTAssertEqual(after([.up, .select], from: start()).1, .openLanguageList)
        XCTAssertEqual(after([.up, .select, .down, .select], from: start()).1, .chooseLanguage(1))
        // Back closes the language list, then the full words, then the window.
        XCTAssertEqual(after([.up, .select, .back], from: start()).1, .closeLanguageList)
        XCTAssertEqual(after([.back], from: words.0).1, .closeFullWords)
        XCTAssertEqual(after([.back, .back], from: words.0).1, .close)
    }

    func testAnEmptyAnswerFocusesCancel() {
        let empty = TVFindKeyState.initial(rowCount: 0, languageCount: 2, languageAvailable: false)
        XCTAssertEqual(empty.zone, .cancel)
        XCTAssertFalse(empty.languageAvailable)
        XCTAssertEqual(after([.up], from: empty).0.zone, .cancel)
        XCTAssertEqual(after([.select], from: empty).1, .close)
    }
}

private final class DwellService: FindAnotherServing, @unchecked Sendable {
    private let lock = NSLock()
    private var read: [String] = []
    var previews: [String] { lock.lock(); defer { lock.unlock() }; return read }

    func alternatives(language: String?) async throws -> TextTrackAlternativesResponse {
        TextTrackAlternativesResponse(
            assetId: UUID(), kind: "Subtitles", status: "Found",
            items: ["a", "b", "c"].map { TextTrackAlternative(provider: "p", sourceId: $0) }
        )
    }

    func preview(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackAlternativePreviewResponse {
        lock.withLock { read.append(item.sourceId) }
        return TextTrackAlternativePreviewResponse(assetId: UUID(), status: "NotFound")
    }

    func choose(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackChoiceResponse {
        TextTrackChoiceResponse(assetId: UUID(), status: "Updated")
    }
}

@MainActor
final class TVFindFocusTests: XCTestCase {
    func testARowIsReadOnlyAfterFocusRestsOnItForASecond() async throws {
        let service = DwellService()
        let model = FindAnotherModel(service: service, kind: .subtitles, language: "English") { _, _ in }
        await model.search()
        model.focus(1)
        model.focus(2)
        XCTAssertEqual(model.selected, 2)
        try await Task.sleep(for: .milliseconds(300))
        XCTAssertEqual(service.previews, ["a"], "only the best match so far")
        try await Task.sleep(for: .milliseconds(1200))
        XCTAssertEqual(service.previews, ["a", "c"], "the row passed over is not read")
        model.focus(1)
        model.leaveList()
        try await Task.sleep(for: .milliseconds(1300))
        XCTAssertEqual(service.previews, ["a", "c"])
    }
}

final class TVBrowseTests: XCTestCase {
    private func card(_ id: UUID) -> DisplayCard {
        let json = """
        {"id":"\(id.uuidString)","mediaType":"Movies","title":"Film","facts":[],"actions":[]}
        """
        // A literal in the test: it cannot fail to decode.
        return try! JSONDecoder().decode(DisplayCard.self, from: Data(json.utf8))
    }

    func testHomeShowsContinueFirstAndNoEmptyShelf() {
        let home = DisplayPage(testShelves: [
            DisplayShelf(key: "continue", title: "Old", items: [card(first)]),
            DisplayShelf(key: "empty", title: "Empty", items: []),
            DisplayShelf(key: "new", title: "New", items: [card(second)]),
        ])
        let continuing = DisplayPage(testShelves: [DisplayShelf(key: "any", title: "Watching", items: [card(third)])])
        XCTAssertEqual(TVBrowse.homeShelves(home, continuing: continuing).map(\.title), ["Continue", "New"])
        XCTAssertEqual(TVBrowse.homeShelves(home, continuing: nil).map(\.title), ["New"])
    }

    func testSearchListsEachTitleOnce() throws {
        let result = """
        {"id":"\(first.uuidString)","entityType":"Work","title":"Dune","detailRoute":"/details/movie/\(second.uuidString)?context=watch"}
        """
        let json = """
        {"query":"dune","sections":[{"key":"a","title":"A","results":[\(result)]},{"key":"b","title":"B","results":[\(result)]}]}
        """
        let found = TVBrowse.searchRows(try JSONDecoder().decode(SearchResponse.self, from: Data(json.utf8)))
        XCTAssertEqual(found.map(\.entityType), ["movie"])
        XCTAssertEqual(found.first?.entityID, second)
        XCTAssertNil(found.first?.subtitle)
    }

    func testDetailsNameTheShowAndTheUniverse() throws {
        let json = """
        {"title":"Pet Show","episodeContext":{"showWorkId":"\(third.uuidString)"},"universeLink":{"qid":" Q42 "},
         "facts":{"contentRating":"TV-Y","year":"2015"}}
        """
        let detail = try TVDetail.parse(Data(json.utf8))
        XCTAssertEqual(detail.showID, third)
        XCTAssertEqual(detail.universeQID, "Q42")
        let request = TVPlayRequest(assetID: second, title: "Pet Show", entityType: "tvEpisode", entityID: first)
        XCTAssertEqual(TVPlayback.showID(request, detail: detail), third)
        let showRequest = TVPlayRequest(assetID: second, title: "Show", entityType: "tvShow", entityID: first)
        XCTAssertEqual(TVPlayback.showID(showRequest, detail: nil), first)
        XCTAssertNil(TVPlayback.workID(showRequest, episode: nil, hasEpisodes: false))
        XCTAssertEqual(TVPlayback.workID(showRequest, episode: show.find(first), hasEpisodes: true), second)
    }

    func testTheLinesUnderTheTitleAreTheContractOnes() {
        let request = TVPlayRequest(assetID: first, title: "Shimmer and Shine", entityType: "tvShow", entityID: third)
        let entry = TVPlayback.entry(
            request, kind: .episode, detail: nil, show: show, assetID: first, workID: nil, duration: 1320
        )
        XCTAssertEqual(TVPlayback.title(entry), "Shimmer and Shine")
        XCTAssertEqual(TVPlayback.line(entry, duration: 1320), "S1 E1 · The First Wish · 22 min")
        XCTAssertEqual(LockScreen.line2(entry), "Shimmer and Shine · S1 E1")
        XCTAssertEqual(TVPlayback.rating(contentRating: "TV-Y", episodeTitle: "The First Wish"), "TV-Y · The First Wish")
        XCTAssertEqual(TVPlayback.rating(contentRating: nil, episodeTitle: "The First Wish"), "")
        let film = PlaybackQueueEntry(assetID: first, title: "Glass Harbor", kind: .film, year: "2019")
        XCTAssertEqual(TVPlayback.line(film, duration: 6720), "2019 · 1h 52m")
    }

    func testTheSignInOnlyGoesToTheOwnServer() throws {
        let origin = try XCTUnwrap(URL(string: "http://library.local:5016"))
        XCTAssertTrue(TVPlayback.isOwnServer(try XCTUnwrap(URL(string: "http://LIBRARY.local:5016/api/v1/stream/a")), origin: origin))
        for other in ["http://library.local:5017/a", "https://library.local:5016/a", "http://example.com:5016/a"] {
            XCTAssertFalse(TVPlayback.isOwnServer(try XCTUnwrap(URL(string: other)), origin: origin), other)
        }
        XCTAssertNil(ClientRoutes.serverPicturePath("https://example.com/cover.jpg"))
    }

    func testRepeatOnlyReplaysASong() {
        XCTAssertTrue(TVPlayback.replaysAtEnd(kind: .music, repeatChoice: .all))
        XCTAssertFalse(TVPlayback.replaysAtEnd(kind: .music, repeatChoice: .off))
        XCTAssertFalse(TVPlayback.replaysAtEnd(kind: .episode, repeatChoice: .one))
    }
}

private extension DisplayPage {
    init(testShelves: [DisplayShelf]) {
        self.init(key: "page", title: "Page", subtitle: nil, shelves: testShelves)
    }
}

final class TVRowPagingTests: XCTestCase {
    private func card(_ n: Int) -> DisplayCard {
        let json = """
        {"id":"00000000-0000-0000-0000-\(String(format: "%012d", n))","mediaType":"Movies","title":"Film \(n)","facts":[],"actions":[]}
        """
        // A literal in the test: it cannot fail to decode.
        return try! JSONDecoder().decode(DisplayCard.self, from: Data(json.utf8))
    }

    private func page(_ numbers: [Int], hasMore: Bool) -> DisplayShelfPage {
        let items = numbers.map { n in
            """
            {"id":"00000000-0000-0000-0000-\(String(format: "%012d", n))","mediaType":"Movies","title":"Film \(n)","facts":[],"actions":[]}
            """
        }.joined(separator: ",")
        let json = """
        {"shelf":{"key":"new","title":"New","items":[\(items)]},"nextCursor":null,"offset":12,"limit":12,"hasMore":\(hasMore)}
        """
        return try! JSONDecoder().decode(DisplayShelfPage.self, from: Data(json.utf8))
    }

    func testHomeAsksForTwelveCardsARowAndTheNextPageByHowManyTheRowHolds() {
        XCTAssertEqual(TVRowPaging.pageSize, 12)
        XCTAssertEqual(ClientRoutes.home(limit: TVRowPaging.pageSize), "/api/v1/display/home?includeCatalog=false&limit=12")
        XCTAssertEqual(ClientRoutes.home(), "/api/v1/display/home?includeCatalog=false")
        XCTAssertEqual(ClientRoutes.home(limit: 500), "/api/v1/display/home?includeCatalog=false&limit=100")
        XCTAssertEqual(ClientRoutes.homeShelfPage("new", offset: 12, limit: 12), "/api/v1/display/shelves/new?offset=12&limit=12")
    }

    func testARowReadsItsNextPageOnlyWhenACardNearItsEndIsDrawn() {
        XCTAssertFalse(TVRowPaging.shouldLoadMore(index: 6, count: 12, hasMore: true, loading: false))
        XCTAssertTrue(TVRowPaging.shouldLoadMore(index: 7, count: 12, hasMore: true, loading: false))
        XCTAssertTrue(TVRowPaging.shouldLoadMore(index: 11, count: 12, hasMore: true, loading: false))
    }

    func testARowThatIsCompleteOrAlreadyReadingNeverAsksAgain() {
        XCTAssertFalse(TVRowPaging.shouldLoadMore(index: 11, count: 12, hasMore: false, loading: false))
        XCTAssertFalse(TVRowPaging.shouldLoadMore(index: 11, count: 12, hasMore: true, loading: true))
        XCTAssertFalse(TVRowPaging.shouldLoadMore(index: 0, count: 0, hasMore: true, loading: false))
    }

    func testANewPageIsAddedAtTheEndAndTheLastPageClosesTheRow() {
        let shelf = DisplayShelf(key: "new", title: "New", items: (0..<12).map(card), hasMore: true)
        let more = TVRowPaging.merge(shelf, page: page([12, 13], hasMore: true))
        XCTAssertEqual(more.items.count, 14)
        XCTAssertEqual(more.hasMore, true)
        let last = TVRowPaging.merge(more, page: page([14], hasMore: false))
        XCTAssertEqual(last.items.count, 15)
        XCTAssertEqual(last.hasMore, false)
    }

    func testAPageWithNoCardsEndsTheRowSoItNeverAsksForever() {
        let shelf = DisplayShelf(key: "new", title: "New", items: (0..<12).map(card), hasMore: true)
        XCTAssertEqual(TVRowPaging.merge(shelf, page: page([], hasMore: true)).hasMore, false)
    }

    func testAHomeRowTheEngineCutReadsAsHavingMore() throws {
        let json = #"{"key":"new","title":"New","items":[],"hasMore":true}"#
        let shelf = try JSONDecoder().decode(DisplayShelf.self, from: Data(json.utf8))
        XCTAssertEqual(shelf.hasMore, true)
        let whole = try JSONDecoder().decode(DisplayShelf.self, from: Data(#"{"key":"b","title":"B","items":[]}"#.utf8))
        XCTAssertNil(whole.hasMore)
    }
}

final class TVDisplayMatchTests: XCTestCase {
    func testMatchingIsOffUntilThePersonTurnsItOn() {
        XCTAssertNil(TVDisplayMatch.requestedRate(enabled: false, isVideo: true, frameRate: 23.976))
        XCTAssertEqual(TVDisplayMatch.requestedRate(enabled: true, isVideo: true, frameRate: 24), 24)
    }

    func testAFilmAsksForItsOwnFrameRate() throws {
        let rate = try XCTUnwrap(TVDisplayMatch.requestedRate(enabled: true, isVideo: true, frameRate: 23.976))
        XCTAssertEqual(rate, 23.976, accuracy: 0.0001)
    }

    func testASongOrAnUnknownOrImpossibleRateAsksForNothing() {
        XCTAssertNil(TVDisplayMatch.requestedRate(enabled: true, isVideo: false, frameRate: 24))
        XCTAssertNil(TVDisplayMatch.requestedRate(enabled: true, isVideo: true, frameRate: nil))
        XCTAssertNil(TVDisplayMatch.requestedRate(enabled: true, isVideo: true, frameRate: 0))
        XCTAssertNil(TVDisplayMatch.requestedRate(enabled: true, isVideo: true, frameRate: 240))
    }

    func testThePlaybackInformationTheEngineAlreadySendsCarriesTheFrameRate() throws {
        let json = """
        {"assetId":"00000000-0000-0000-0000-000000000001","recommendedDelivery":"hls","technical":{"width":3840,"height":2160,"frameRate":23.976}}
        """
        let manifest = try JSONDecoder().decode(PlayerManifest.self, from: Data(json.utf8))
        XCTAssertEqual(manifest.technical?.frameRate, 23.976)
        XCTAssertEqual(manifest.technical?.height, 2160)
    }
}
