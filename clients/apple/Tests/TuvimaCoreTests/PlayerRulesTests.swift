import XCTest
@testable import TuvimaCore

private func entry(_ kind: PlaybackKind, title: String = "Title", id: UUID = UUID()) -> PlaybackQueueEntry {
    PlaybackQueueEntry(assetID: id, title: title, kind: kind)
}

/// A fixed sequence, so a shuffle is the same every run.
private struct Counter: RandomNumberGenerator {
    var state: UInt64 = 7
    mutating func next() -> UInt64 {
        state = state &* 6_364_136_223_846_793_005 &+ 1
        return state
    }
}

/// The player tables of `clients/contracts/v1/player-controls.md`, read from the contract file itself.
final class PlayerContractTests: XCTestCase {
    private let skip = SkipSeconds(back: 10, forward: 30)

    private func table(_ name: String) throws -> [[String]] {
        var url = URL(fileURLWithPath: #filePath)
        for _ in 0..<5 { url = url.deletingLastPathComponent() }
        url = url.appendingPathComponent("clients/contracts/v1/player-controls.md")
        let text = try String(contentsOf: url, encoding: .utf8).replacingOccurrences(of: "\r\n", with: "\n")
        let after = try XCTUnwrap(text.components(separatedBy: "<!-- contract-table: \(name) -->\n").dropFirst().first)
        return after.components(separatedBy: "\n").prefix { $0.hasPrefix("|") }.dropFirst(2).map { line in
            line.split(separator: "|").map { $0.trimmingCharacters(in: .whitespaces) }
        }
    }

    private func buttons(_ cell: String) -> [String] { cell.components(separatedBy: ", ") }
    private func written(_ controls: [PlayerControl]) -> [String] { controls.map { "\($0.key): \($0.label)" } }

    func testTransportRowsAreTheContractTables() throws {
        for (name, kind) in [("transport-music", PlaybackKind.music), ("transport-audiobook", .audiobook),
                             ("transport-tv", .episode), ("transport-film", .film), ("transport-film", .lesson)] {
            let row = PlayerControls.transport(kind: kind, skip: skip, playing: false, canPrevious: true, canNext: true)
            XCTAssertEqual(written(row), try table(name).map { "\($0[1]): \($0[2])" }, name)
            let stuck = PlayerControls.transport(kind: kind, skip: skip, playing: true, canPrevious: false, canNext: false)
            XCTAssertEqual(stuck.map(\.dimmed), try table(name).map { $0[3] == "yes" }, "\(name) dims in place")
        }
    }

    func testTheMiniPlayerIsThePhoneBarTable() throws {
        let kinds: [String: PlaybackKind] = ["Music": .music, "Audiobook": .audiobook, "Video": .film]
        for row in try table("phone-bar") {
            let bar = PlayerControls.miniBar(kind: try XCTUnwrap(kinds[row[0]]), skip: skip, playing: false, canNext: true)
            XCTAssertEqual(written(bar), buttons(row[1]), row[0])
        }
    }

    func testToolRowsFollowThePhoneToolsTable() throws {
        let rows = Dictionary(uniqueKeysWithValues: try table("phone-tools").map { ($0[0], buttons($0[1])) })
        XCTAssertEqual(
            written(PlayerControls.tools(kind: .audiobook, hasChapters: true, canBookmark: true)), rows["Audiobook"]
        )
        XCTAssertEqual(
            written(PlayerControls.tools(kind: .audiobook, canBookmark: true)), rows["Audiobook without chapters"]
        )
        // Music's Shuffle and Repeat sit in the transport row on iPhone (mock sheet screen 2).
        XCTAssertEqual(
            written(PlayerControls.tools(kind: .music)),
            rows["Music"]?.filter { !$0.hasPrefix("shuffle") && !$0.hasPrefix("repeat") }
        )
        // The phone's video screen is already full screen, so Fullscreen is absent.
        for (name, kind) in [("TV episode", PlaybackKind.episode), ("Film", .film), ("Folder video or lesson", .lesson)] {
            XCTAssertEqual(
                written(PlayerControls.tools(kind: kind, hasEpisodes: true, canBookmark: true)),
                rows[name]?.filter { !$0.hasPrefix("fullscreen") }, name
            )
        }
    }

    func testLockScreenRowsAreTheContractTable() throws {
        let items: [String: (PlaybackQueueEntry, String?, Bool)] = [
            "Music": (PlaybackQueueEntry(assetID: UUID(), title: "Stay a Little Longer", kind: .music, artist: "Maya Ellis", album: "Northern Lights"), nil, true),
            "Audiobook": (PlaybackQueueEntry(assetID: UUID(), title: "The Way Beyond", kind: .audiobook, author: "Maya Ellis"), "Chapter 8", false),
            "TV episode with a next episode": (PlaybackQueueEntry(assetID: UUID(), title: "The First Wish", kind: .episode, showTitle: "Shimmer and Shine", seasonNumber: 1, episodeNumber: 1), nil, true),
            "TV episode, the last one": (PlaybackQueueEntry(assetID: UUID(), title: "The First Wish", kind: .episode, showTitle: "Shimmer and Shine", seasonNumber: 1, episodeNumber: 1), nil, false),
            "Film": (PlaybackQueueEntry(assetID: UUID(), title: "The Glass Harbor", kind: .film, year: "2026"), nil, false),
        ]
        let rows = try table("lock-screen")
        XCTAssertEqual(rows.count, items.count)
        for row in rows {
            let (item, chapter, hasNext) = try XCTUnwrap(items[row[0]], row[0])
            let card = LockScreen.card(item, chapter: chapter, hasNext: hasNext, hasChapters: chapter != nil, isVault: false)
            XCTAssertEqual(card.title, row[1], row[0])
            XCTAssertEqual(card.line2, row[2], row[0])
            XCTAssertEqual(card.actions.map(\.rawValue), buttons(row[3]), row[0])
        }
    }

    func testSpeedSleepAndSkipDefaultsAreTheContractTables() throws {
        XCTAssertEqual(PlaybackSpeed.presets.map(PlaybackSpeed.label), try table("speed-presets").map { $0[1] })
        XCTAssertEqual(
            SleepTimerRules.choices(hasChapters: true).map { "\($0.key): \($0.label)" },
            try table("sleep-timer-presets").map { "\($0[0]): \($0[1])" }
        )
        let rows = try table("skip-defaults")
        func list(_ values: [Int]) -> String { values.map(String.init).joined(separator: ", ") }
        XCTAssertEqual(rows[0], ["Skip back", "\(PlayerSettingsRules.defaultSkip.back)", list(PlayerSettingsRules.videoSkipBack), list(PlayerSettingsRules.audioSkipBack)])
        XCTAssertEqual(rows[1], ["Skip forward", "\(PlayerSettingsRules.defaultSkip.forward)", list(PlayerSettingsRules.videoSkipForward), list(PlayerSettingsRules.audioSkipForward)])
        XCTAssertEqual(rows[2][1], "\(Int(PlayerControls.musicRestartSeconds))")
    }

    func testTheEndCardWordsAreTheContractTable() {
        let card = NextEpisodeRules.card(nextTitle: "Two", kind: .episode, secondsLeft: 8)
        XCTAssertEqual([card.heading, card.countdown, card.kindLine, card.cancel, card.playNow],
                       ["Up next", "Starts in 8 seconds", "Next episode", "Cancel", "Play now"])
        let lesson = NextEpisodeRules.card(nextTitle: "Two", kind: .lesson, secondsLeft: nil)
        XCTAssertNil(lesson.countdown)
        XCTAssertEqual(lesson.kindLine, "Next lesson")
    }
}

final class PlayerRulesTests: XCTestCase {
    func testPreviousRestartsASongAfterThreeSecondsAndOtherwiseGoesBack() {
        XCTAssertEqual(TransportRules.previous(kind: .music, position: 3.5, hasPreviousItem: true, chapters: []), .seek(0))
        XCTAssertEqual(TransportRules.previous(kind: .music, position: 2, hasPreviousItem: true, chapters: []), .previousItem)
        XCTAssertEqual(TransportRules.previous(kind: .music, position: 2, hasPreviousItem: false, chapters: []), .seek(0))
        XCTAssertFalse(TransportRules.canPrevious(kind: .music, position: 1, hasPreviousItem: false, chapters: []))
    }

    func testReplayGainDoesNotBoostOrChangeTheAlbumMix() {
        XCTAssertEqual(TransportRules.volume(mode: "album", track: -2, album: -6.02), 0.5, accuracy: 0.001)
        XCTAssertEqual(TransportRules.volume(mode: "album", track: -9, album: -6.02), 0.5, accuracy: 0.001)
        XCTAssertEqual(TransportRules.volume(mode: "off", track: -9, album: -6.02), 1)
        XCTAssertEqual(TransportRules.volume(mode: "track", track: 2, album: -6.02), 1)
    }

    func testContinuousAlbumSeeksWithinTheSourceBeforeLeavingIt() {
        let tracks = [PlayerChapter(title: "One", startSeconds: 0), PlayerChapter(title: "Two", startSeconds: 100)]
        XCTAssertEqual(TransportRules.next(kind: .music, position: 10, hasNextItem: true, chapters: tracks), .seek(100))
        XCTAssertEqual(TransportRules.previous(kind: .music, position: 150, hasPreviousItem: true, chapters: tracks), .seek(100))
        XCTAssertEqual(TransportRules.next(kind: .music, position: 150, hasNextItem: true, chapters: tracks), .nextItem)
    }

    func testAudiobookPreviousAndNextGoByChapter() {
        let chapters = [PlayerChapter(title: "One", startSeconds: 0), PlayerChapter(title: "", startSeconds: 100)]
        XCTAssertEqual(TransportRules.previous(kind: .audiobook, position: 150, hasPreviousItem: false, chapters: chapters), .seek(100))
        XCTAssertEqual(TransportRules.previous(kind: .audiobook, position: 101, hasPreviousItem: false, chapters: chapters), .seek(0))
        XCTAssertEqual(TransportRules.next(kind: .audiobook, position: 10, hasNextItem: true, chapters: chapters), .seek(100))
        XCTAssertEqual(TransportRules.next(kind: .audiobook, position: 150, hasNextItem: true, chapters: chapters), .nothing)
        XCTAssertEqual(Chapters.name(chapters, at: 150), "Chapter 2")
    }

    func testRepeatDecidesWhatFollows() {
        var queue = PlayQueue([entry(.music), entry(.music)], startIndex: 1)
        XCTAssertNil(queue.indexAfterEnd(repeatChoice: .off))
        XCTAssertEqual(queue.indexAfterEnd(repeatChoice: .all), 0)
        XCTAssertEqual(queue.indexAfterEnd(repeatChoice: .one), 1)
        XCTAssertNil(queue.nextIndex(repeatChoice: .one))
        queue.jump(to: 0)
        XCTAssertEqual(queue.previousIndex(repeatChoice: .all), 1)
        XCTAssertNil(queue.previousIndex(repeatChoice: .off))
    }

    func testShuffleKeepsWhatPlayedAndShuffleOffRestoresTheOrder() {
        let items = (0..<8).map { entry(.music, title: "\($0)") }
        var random = Counter()
        var queue = PlayQueue(items, startIndex: 2)
        queue.setShuffle(true, using: &random)
        XCTAssertEqual(Array(queue.entries.prefix(3)), Array(items.prefix(3)))
        XCTAssertEqual(Set(queue.entries), Set(items))
        XCTAssertNotEqual(queue.entries, items)
        queue.setShuffle(false, using: &random)
        XCTAssertEqual(queue.entries, items)
    }

    func testMusicQueueRestoresShuffledOccurrencesAndRefusesBooks() throws {
        let repeated = entry(.music)
        let entries = [entry(.music), repeated, entry(.music), repeated] + (4..<1001).map { entry(.music, title: "\($0)") }
        var queue = PlayQueue(entries)
        queue.setShuffle(true)
        var restored = try JSONDecoder().decode(PlayQueue.self, from: JSONEncoder().encode(queue))
        XCTAssertEqual(restored, queue)
        XCTAssertTrue(restored.canRestoreMusic)
        let signed = repeated.with(title: "Track", subtitle: nil, artworkPath: "/cover?token=secret", kind: .music, showID: nil)
        XCTAssertNil(PlayQueue([signed]).localCheckpoint.current?.artworkPath)
        XCTAssertEqual(restored.localCheckpoint.index, restored.index)
        restored.setShuffle(false)
        XCTAssertEqual(restored.entries, entries)
        XCTAssertFalse(PlayQueue([entry(.audiobook)]).canRestoreMusic)
        XCTAssertFalse(PlayQueue().canRestoreMusic)
    }

    func testAShuffledStartKeepsTheWholeLongList() {
        var random = Counter()
        let items = (0..<1001).map { entry(.music, title: "\($0)") }
        let shuffled = PlayQueue(items, startIndex: 40, shuffled: true, using: &random)
        XCTAssertEqual(shuffled.index, 0)
        XCTAssertEqual(shuffled.entries.count, items.count)
        let plain = PlayQueue(items, startIndex: 120)
        XCTAssertEqual(plain.current, items[120])
        XCTAssertEqual(plain.entries.count, items.count)
    }

    func testQueueRowActionsAndClear() {
        let items = (0..<4).map { entry(.music, title: "\($0)") }
        var queue = PlayQueue(items)
        XCTAssertEqual(queue.actions(at: 1), [.moveDown, .remove])
        XCTAssertEqual(queue.actions(at: 3), [.playNext, .moveUp, .remove])
        XCTAssertEqual(queue.actions(at: 0), [])
        queue.perform(.playNext, at: 3)
        XCTAssertEqual(queue.entries.map(\.title), ["0", "3", "1", "2"])
        queue.clearUpcoming()
        XCTAssertEqual(queue.entries.map(\.title), ["0"])
        XCTAssertEqual(queue.upNextLabel, "Up next · 0")
    }

    func testAVaultItemHasNoCardAtAll() {
        let card = LockScreen.card(entry(.film), hasNext: false, hasChapters: false, isVault: true)
        XCTAssertEqual(card, .hidden)
        XCTAssertFalse(LockScreen.enabled(.play, card: card, canPrevious: true, canNext: true))
    }

    func testCommandsThatCannotActAreOffAndAChapterlessBookHasNoTrackCommands() {
        let card = LockScreen.card(entry(.music), hasNext: false, hasChapters: false, isVault: false)
        XCTAssertFalse(LockScreen.enabled(.nexttrack, card: card, canPrevious: true, canNext: false))
        XCTAssertTrue(LockScreen.enabled(.previoustrack, card: card, canPrevious: true, canNext: false))
        XCTAssertFalse(LockScreen.enabled(.seekforward, card: card, canPrevious: true, canNext: true))
        XCTAssertFalse(LockScreen.actions(kind: .audiobook, hasNext: false, hasChapters: false).contains(.nexttrack))
    }

    func testAListsOwnSubtitleIsTheSecondLineWhenNothingElseIsKnown() {
        let song = PlaybackQueueEntry(assetID: UUID(), title: "Roads", subtitle: "Portishead · Dummy", kind: .music)
        XCTAssertEqual(LockScreen.line2(song), "Portishead · Dummy")
    }

    func testSleepTimer() {
        let now = Date(timeIntervalSince1970: 1_000)
        let timed = SleepTimerRules.after(minutes: 15, now: now)
        XCTAssertEqual(SleepTimerRules.lead(timed, now: now.addingTimeInterval(28)), "Stopping in 14:32")
        XCTAssertEqual(SleepTimerRules.addingFive(timed, now: now), .after(now.addingTimeInterval(1_200)))
        XCTAssertTrue(SleepTimerRules.isDue(timed, now: now.addingTimeInterval(900), position: 0))
        XCTAssertEqual(SleepTimerRules.after(minutes: 721, now: now), .off)
        let chapters = [PlayerChapter(title: nil, startSeconds: 0, endSeconds: 60)]
        let end = SleepTimerRules.endOfChapter(chapters, position: 5, duration: 60)
        XCTAssertEqual(SleepTimerRules.lead(end, now: now), "Stopping at the end of chapter 1")
        XCTAssertEqual(SleepTimerRules.afterItemChange(end, from: UUID(), to: UUID()), .off)
        XCTAssertEqual(SleepTimerRules.afterItemChange(timed, from: UUID(), to: UUID()), timed)
    }

    func testNextEpisodeOfferAndSkipButtons() {
        XCTAssertEqual(NextEpisodeRules.offer(position: 80, duration: 100, segments: [], autoplay: true, ended: false, cancelled: false), .none)
        XCTAssertEqual(NextEpisodeRules.offer(position: 86, duration: 100, segments: [], autoplay: true, ended: false, cancelled: false), .countdown)
        XCTAssertEqual(NextEpisodeRules.offer(position: 86, duration: 100, segments: [], autoplay: true, ended: false, cancelled: true), .manual)
        let credits = [PlayerSegment(kind: "Credits", startSeconds: 60, endSeconds: 100)]
        XCTAssertEqual(NextEpisodeRules.offer(position: 61, duration: 100, segments: credits, autoplay: false, ended: false, cancelled: false), .manual)
        XCTAssertEqual(SkipSegments.offer(position: 61, segments: credits, duration: 100)?.label, "Skip Credits")
        XCTAssertFalse(NextEpisodeRules.shouldTick(visible: true, playing: false, ended: false))
    }

    func testShowEpisodesKeepOwnedOnesAndFindNeighbours() throws {
        let first = UUID(), second = UUID()
        let json = """
        {"title":"Show","sequencePlacement":{"groups":[
          {"key":"1","title":null,"items":[{"title":"One","episodeContext":{"episodeAssetId":"\(first)","seasonNumber":1,"episodeNumber":1}},
            {"title":"Missing","isOwned":false,"episodeContext":{"episodeAssetId":"\(UUID())"}}]},
          {"key":"2","title":"Season 2","items":[{"title":"Two","episodeContext":{"episodeAssetId":"\(second)"}}]}]}}
        """
        let show = try ShowEpisodes.parse(Data(json.utf8))
        XCTAssertEqual(show.seasons.map(\.title), ["Season 1", "Season 2"])
        XCTAssertEqual(show.all.count, 2)
        XCTAssertEqual(show.neighbours(of: first).next?.assetID, second)
        XCTAssertNil(show.neighbours(of: first).previous)
    }

    func testSkipSecondsAndSpeeds() {
        var device = PlayerDeviceChoices()
        let prefs = PlayerPreferences(skipBackSeconds: 5, skipForwardSeconds: 90, defaultPlaybackSpeed: 1.25)
        XCTAssertEqual(PlayerSettingsRules.skip(prefs, device, audio: false), SkipSeconds(back: 5, forward: 90))
        XCTAssertEqual(PlayerSettingsRules.skip(prefs, device, audio: true), SkipSeconds(back: 10, forward: 60))
        XCTAssertEqual(PlayerSettingsRules.startSpeed(.music, prefs, device), 1)
        XCTAssertEqual(PlayerSettingsRules.startSpeed(.audiobook, prefs, device), 1.25)
        device.audiobookSpeed = 2
        XCTAssertEqual(PlayerSettingsRules.startSpeed(.audiobook, prefs, device), 2)
        XCTAssertEqual(PlaybackSpeed.label(1.05), "1.05×")
    }

    func testLyricsSyncedAndPlain() {
        let synced = Lyrics.parse("[ar:Someone]\n[00:10.50]Second <00:11.00>word\n[00:01]First\n")
        XCTAssertTrue(synced.synced)
        XCTAssertEqual(synced.lines.map(\.text), ["First", "Second word"])
        XCTAssertEqual(synced.currentIndex(at: 10.6), 1)
        XCTAssertNil(synced.currentIndex(at: 0.5))
        let plain = Lyrics.parse("[ti:Song]\nOne\n\nTwo")
        XCTAssertFalse(plain.synced)
        XCTAssertEqual(plain.lines.map(\.text), ["One", "Two"])
        XCTAssertEqual(plain.footer(source: "LRCLIB"), "Unsynced lyrics · LRCLIB")
    }

    func testSubtitleCuesFromWebVttAndSrt() {
        let vtt = "WEBVTT\n\n00:01.000 --> 00:02.500 line:80%\n<i>Hello</i> &amp; welcome\n\n"
        XCTAssertEqual(SubtitleCues.text(SubtitleCues.parse(vtt), at: 1.2), "Hello & welcome")
        let srt = "1\r\n00:00:03,000 --> 00:00:04,000\r\nTwo\r\nlines\r\n"
        let cues = SubtitleCues.parse(srt)
        XCTAssertEqual(SubtitleCues.text(cues, at: 3.5), "Two\nlines")
        XCTAssertNil(SubtitleCues.text(cues, at: 4))
    }

    func testSubtitlesStartFromTheRememberedChoiceNeverAnotherLanguage() {
        let tracks = [
            PlayerSubtitleTrack(language: "fra", isDefault: true, deliveryUrl: "/a"),
            PlayerSubtitleTrack(language: "eng", deliveryUrl: "/b"),
        ]
        let prefs = PlayerPreferences(subtitleLanguage: "English", subtitleMode: "Auto")
        XCTAssertNil(SubtitleChoice.starting(remembered: nil, prefs: prefs, audioLanguage: "en", tracks: tracks))
        XCTAssertEqual(SubtitleChoice.starting(remembered: nil, prefs: prefs, audioLanguage: "ja", tracks: tracks), 1)
        XCTAssertNil(SubtitleChoice.starting(remembered: "off", prefs: prefs, audioLanguage: "ja", tracks: tracks))
        XCTAssertNil(SubtitleChoice.starting(remembered: "German", prefs: prefs, audioLanguage: "ja", tracks: tracks))
        XCTAssertNil(SubtitleChoice.starting(remembered: nil, prefs: nil, audioLanguage: "ja", tracks: tracks))
    }

    func testBookmarksSplitIntoMineAndGlobal() {
        let mine = PlayerBookmark(id: UUID(), positionSeconds: 90, note: "Note")
        let global = PlayerBookmark(id: UUID(), positionSeconds: 30, ownerName: "Admin", isYours: false, inEveryone: true)
        let list = BookmarkRules.list([mine, global], tab: .mine, query: "", loaded: true)
        XCTAssertTrue(list.showChoice)
        XCTAssertEqual(list.rows.map(\.words), ["Note"])
        XCTAssertTrue(list.rows[0].canChange)
        let shared = BookmarkRules.list([mine, global], tab: .global, query: "", loaded: true)
        XCTAssertEqual(shared.rows.map(\.words), ["Bookmark at 0:30"])
        XCTAssertFalse(shared.rows[0].canChange)
        XCTAssertEqual(BookmarkRules.list([], tab: .global, query: "", loaded: true).emptyText, "No bookmarks of yours yet")
    }

    func testPlayStartsCarryTheKindAndContext() {
        let id = UUID()
        XCTAssertEqual(PlaybackStart.kind(entityType: "tvShow"), .episode)
        XCTAssertNil(PlaybackStart.kind(entityType: "work"))
        XCTAssertEqual(PlaybackStart.workID(entityType: "movie", id: id), id)
        XCTAssertNil(PlaybackStart.workID(entityType: "tvShow", id: id))
        let record = DownloadRecord(assetId: UUID(), title: "Two", subtitle: "Season 1, episode 2", entityType: "tvShow", showId: id, profileKey: "p")
        let start = PlaybackStart.download(record)
        XCTAssertEqual(start.entry.kind, .episode)
        XCTAssertEqual(start.entry.showID, id)
        XCTAssertEqual(start.entry.episodeNumber, 2)
    }

    func testTheManifestDecodesAResumePointWithoutACompletedFlag() throws {
        let json = """
        {"assetId":"44444444-4444-4444-4444-444444444444","recommendedDelivery":"direct-stream","directPlaySupported":true,
         "directStreamUrl":"/api/v1/stream/x","offlineVariants":[],"warnings":[],"resume":{"progressPct":10,"positionSeconds":12}}
        """
        let manifest = try JSONDecoder().decode(PlaybackManifest.self, from: Data(json.utf8))
        XCTAssertEqual(manifest.resume?.positionSeconds, 12)
        let player = try JSONDecoder().decode(PlayerManifest.self, from: Data(json.utf8))
        XCTAssertEqual(player.playablePath, "/api/v1/stream/x")
        XCTAssertEqual(ClientRoutes.clientPath("/stream/x/subtitles"), "/api/v1/stream/x/subtitles")
        XCTAssertEqual(ClientRoutes.clientPath("/api/v1/stream/x"), "/api/v1/stream/x")
    }
}

final class PlayerPictureAddressTests: XCTestCase {
    func testOnlyTheServersOwnPicturesAreAskedForWithTheSignIn() {
        XCTAssertEqual(ClientRoutes.serverPicturePath("/stream/a/cover"), "/api/v1/stream/a/cover")
        XCTAssertNil(ClientRoutes.serverPicturePath("https://images.example.com/still.jpg"))
        XCTAssertNil(ClientRoutes.serverPicturePath("//images.example.com/still.jpg"))
        XCTAssertNil(ClientRoutes.serverPicturePath(nil))
    }
}
