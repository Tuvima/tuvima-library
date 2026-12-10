import XCTest
@testable import TuvimaCore

/// The advice plan and the local-action detector, which keep a player in step with the room (the Dashboard reads the same rules).
final class WatchTogetherSyncTests: XCTestCase {
    private func advice(_ action: String, target: Double = 0, speed: Double = 1, rate: Double = 1) -> WatchTogetherSyncAdvice {
        WatchTogetherSyncAdvice(action: action, targetPositionSeconds: target, speedFactor: speed, rate: rate)
    }

    private func view(playing: Bool = true, position: Double = 10, rate: Double = 1) -> WatchTogetherPlayerView {
        WatchTogetherPlayerView(isPlaying: playing, positionSeconds: position, rate: rate)
    }

    func testAPlayerInStepIsLeftAlone() {
        XCTAssertTrue(WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.none, target: 10), player: view()).isEmpty)
    }

    func testAPausedPlayerInAPlayingRoomIsToldToPlay() {
        XCTAssertEqual(
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.none), player: view(playing: false)), [.play]
        )
    }

    func testAPlayerWellOutIsSoughtToTheRoomsPlaceAndPlays() {
        XCTAssertEqual(
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.seek, target: 120), player: view(playing: false, position: 5)),
            [.seekTo(120), .play]
        )
    }

    func testASlightlyOutPlayerIsNudgedToTheAdvisedSpeedAndBackToTheRoomsSpeedLater() {
        XCTAssertEqual(WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.nudge, speed: 1.05), player: view()), [.setRate(1.05)])
        XCTAssertEqual(
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.none, rate: 1), player: view(rate: 1.05)), [.setRate(1)]
        )
    }

    func testAHeldRoomPausesThePlayerAndMovesItOnlyWhenItIsMoreThanHalfASecondOut() {
        XCTAssertEqual(
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.hold, target: 10.2), player: view(playing: true, position: 10)),
            [.pause]
        )
        XCTAssertEqual(
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.hold, target: 30), player: view(playing: true, position: 10)),
            [.pause, .seekTo(30)]
        )
        XCTAssertTrue(
            WatchTogetherAdvicePlan.plan(advice(WatchTogetherAdviceKinds.hold, target: 10.1), player: view(playing: false, position: 10)).isEmpty
        )
    }

    private func sample(_ playing: Bool, _ position: Double, _ atMs: Int64, rate: Double = 1) -> WatchTogetherPlayerSample {
        WatchTogetherPlayerSample(isPlaying: playing, positionSeconds: position, rate: rate, atMs: atMs)
    }

    func testTheFirstLookOnlyRemembersWhereThePlayerIs() {
        var detector = WatchTogetherLocalActionDetector()
        XCTAssertNil(detector.observe(sample(true, 5, 0)))
    }

    func testAPlayerThatKeepsPlayingNormallyIsNotAnAction() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(true, 5, 0))
        XCTAssertNil(detector.observe(sample(true, 5.5, 500)))
        XCTAssertNil(detector.observe(sample(true, 6, 1000)))
    }

    func testAPersonPausingAndPlayingAreActions() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(true, 5, 0))
        XCTAssertEqual(
            detector.observe(sample(false, 5.5, 500)),
            WatchTogetherLocalAction(action: WatchTogetherControlActions.pause, positionSeconds: 5.5, rate: 1)
        )
        XCTAssertEqual(
            detector.observe(sample(true, 5.5, 1000)),
            WatchTogetherLocalAction(action: WatchTogetherControlActions.play, positionSeconds: 5.5, rate: 1)
        )
    }

    func testAJumpOfMoreThanTwoAndAHalfSecondsIsASeekAndAShorterOneIsNot() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(true, 5, 0))
        XCTAssertNil(detector.observe(sample(true, 7, 500)))
        XCTAssertEqual(
            detector.observe(sample(true, 300, 1000)),
            WatchTogetherLocalAction(action: WatchTogetherControlActions.seek, positionSeconds: 300, rate: 1)
        )
    }

    func testAPausedPlayerThatStaysPausedIsNotASeekEvenAfterALongTime() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(false, 50, 0))
        XCTAssertNil(detector.observe(sample(false, 50, 60_000)))
    }

    func testAChangeOfSpeedIsAnAction() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(true, 5, 0))
        XCTAssertEqual(
            detector.observe(sample(true, 5.5, 500, rate: 1.5)),
            WatchTogetherLocalAction(action: WatchTogetherControlActions.speed, positionSeconds: 5.5, rate: 1.5)
        )
    }

    func testWhatTheRoomMadeThePlayerDoNeverEchoesBackDuringTheQuietTime() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(true, 5, 0))
        // The app paused and jumped the player because the room told it to.
        detector.applied(sample(false, 100, 1000))
        XCTAssertNil(detector.observe(sample(false, 100, 1500)))
        XCTAssertNil(detector.observe(sample(true, 100, 2999)))
        // Once the quiet time is over the person's own press counts again.
        XCTAssertEqual(detector.observe(sample(false, 100, 3500))?.action, WatchTogetherControlActions.pause)
    }

    func testResetForgetsTheLastLook() {
        var detector = WatchTogetherLocalActionDetector()
        _ = detector.observe(sample(true, 5, 0))
        detector.reset()
        XCTAssertNil(detector.observe(sample(false, 900, 500)))
    }

    func testTheWordsMatchTheDashboardsOwn() {
        XCTAssertEqual(WatchTogetherWording.inviteLine("Maya"), "Maya invited you to watch together")
        XCTAssertEqual(WatchTogetherWording.inviteLine("  "), "Someone invited you to watch together")
        let paused = WatchTogetherLastAction(profileID: "p", displayName: "Maya", action: WatchTogetherControlActions.pause, atText: "t")
        XCTAssertEqual(WatchTogetherWording.actionLabel(paused), "Maya paused")
        let jumped = WatchTogetherLastAction(profileID: "p", displayName: "Maya", action: WatchTogetherControlActions.seek, atText: "t")
        XCTAssertEqual(WatchTogetherWording.actionLabel(jumped), "Maya jumped to another place")
        let odd = WatchTogetherLastAction(profileID: "p", displayName: "Maya", action: "mystery", atText: "t")
        XCTAssertNil(WatchTogetherWording.actionLabel(odd))
        XCTAssertEqual(WatchTogetherWording.fallbackTitle, "A film or episode from this Library")
    }

    func testTheStripShowsTheRoomItsNotesAndTheNoticeAndNothingWhenThereIsNone() {
        XCTAssertNil(WatchTogetherStripLogic.strip(WatchTogetherRoomState()))

        let inRoom = WatchTogetherRoomState(
            session: roomSession(), actionLabel: "Maya paused", catchingUp: true, suggestLowerQuality: true
        )
        let strip = WatchTogetherStripLogic.strip(inRoom)
        XCTAssertEqual(strip?.inRoom, true)
        XCTAssertEqual(strip?.membersLine, "Maya")
        XCTAssertEqual(strip?.notes, ["Maya paused", WatchTogetherWording.catchingUp, WatchTogetherWording.slowConnection])

        let ended = WatchTogetherStripLogic.strip(
            WatchTogetherRoomState(session: nil, notice: WatchTogetherWording.sessionEnded, actionLabel: "Maya paused", catchingUp: true)
        )
        XCTAssertEqual(ended?.inRoom, false)
        XCTAssertEqual(ended?.notice, WatchTogetherWording.sessionEnded)
        XCTAssertEqual(ended?.notes, [])
        XCTAssertEqual(ended?.members, [])
    }

    func testTheStripNamesAtMostSixPeople() {
        let members = (1...9).map { WatchTogetherMember(profileID: "p\($0)", displayName: "Person \($0)") }
        let room = WatchTogetherSession(sessionID: TogetherIDs.session, assetID: TogetherIDs.assetA, members: members)
        XCTAssertEqual(WatchTogetherStripLogic.strip(WatchTogetherRoomState(session: room))?.members.count, 6)
    }

    func testAMembersRoundLetterIsSaidWithTheirNameAndHostRole() {
        XCTAssertEqual(
            WatchTogetherStripLogic.memberLabel(WatchTogetherMember(profileID: "p", displayName: "Maya", isHost: true)), "Maya, host"
        )
        XCTAssertEqual(WatchTogetherStripLogic.memberLabel(WatchTogetherMember(profileID: "p", displayName: "Jordan")), "Jordan")
    }

    func testAnAvatarColourReadsAsHexOrFallsBack() {
        let purple = WatchTogetherAvatar.rgb("#8852FC")
        XCTAssertEqual(purple?.red ?? -1, 0x88 / 255.0, accuracy: 0.0001)
        XCTAssertEqual(purple?.green ?? -1, 0x52 / 255.0, accuracy: 0.0001)
        XCTAssertEqual(purple?.blue ?? -1, 0xFC / 255.0, accuracy: 0.0001)
        XCTAssertNotNil(WatchTogetherAvatar.rgb("8852fc"))
        XCTAssertNil(WatchTogetherAvatar.rgb("purple"))
        XCTAssertNil(WatchTogetherAvatar.rgb("#12345"))
        XCTAssertNil(WatchTogetherAvatar.rgb(nil))
    }

    func testTheTelevisionsToolRowInsideARoomHasNoEpisodesAndEndsWithLeave() {
        func tools(_ kind: PlaybackKind, inRoom: Bool) -> [String] {
            TVPlayerLogic.tools(kind: kind, hasEpisodes: true, canBookmark: true, hasChapters: true, inRoom: inRoom).map(\.label)
        }
        XCTAssertEqual(tools(.episode, inRoom: false), ["Episodes", "Audio & subtitles", "Bookmarks", "Playback settings"])
        XCTAssertEqual(tools(.episode, inRoom: true), ["Audio & subtitles", "Bookmarks", "Playback settings", "Leave Watch together"])
        XCTAssertEqual(tools(.film, inRoom: true).last, "Leave Watch together")
        let keys = TVPlayerLogic.tools(kind: .episode, hasEpisodes: true, canBookmark: false, hasChapters: false, inRoom: true).map(\.key)
        XCTAssertEqual(keys.last, TVPlayerLogic.leaveTogetherTool)
        XCTAssertNil(TVPanelID.of(tool: TVPlayerLogic.leaveTogetherTool))
    }
}
