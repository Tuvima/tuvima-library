import XCTest
@testable import TuvimaCore

/// The room the app is in and the invitations waiting, against a hand-written stand-in for the Engine.
@MainActor
final class WatchTogetherRoomTests: XCTestCase {
    private var clock: Int64 = 0
    private var profile: UUID? = TogetherIDs.profile1

    private func newRoom(_ engine: FakeWatchTogetherEngine) -> WatchTogetherRoom {
        WatchTogetherRoom(api: engine, activeProfileID: { self.profile }, nowMs: { self.clock })
    }

    private func joined(_ engine: FakeWatchTogetherEngine) async -> WatchTogetherRoom {
        engine.room = engine.room ?? roomSession()
        let room = newRoom(engine)
        await room.join(togetherInvite())
        return room
    }

    func testWaitingInvitationsAreReadNewestFirst() async {
        let engine = FakeWatchTogetherEngine()
        engine.waiting = [togetherInvite(TogetherIDs.id(10), invitedAtMs: 1_000), togetherInvite(TogetherIDs.id(11), invitedAtMs: 9_000)]
        let room = newRoom(engine)
        await room.refreshInvites()
        XCTAssertEqual(room.state.invites.map(\.sessionID), [TogetherIDs.id(11), TogetherIDs.id(10)])
    }

    func testAnInvitationThatWasTurnedDownGoesAtOnceAndTheEngineIsToldOnce() async {
        let engine = FakeWatchTogetherEngine()
        engine.waiting = [togetherInvite()]
        let room = newRoom(engine)
        await room.refreshInvites()
        await room.decline(room.state.invites[0])
        XCTAssertTrue(room.state.invites.isEmpty)
        XCTAssertEqual(engine.count("decline"), 1)
        await room.refreshInvites()
        XCTAssertTrue(room.state.invites.isEmpty)
    }

    func testJoiningEntersTheRoomAndRemovesTheInvitation() async {
        let engine = FakeWatchTogetherEngine()
        engine.room = roomSession()
        engine.waiting = [togetherInvite()]
        let room = newRoom(engine)
        await room.refreshInvites()
        let call = await room.join(room.state.invites[0])
        XCTAssertNotNil(call.value)
        XCTAssertEqual(room.state.session?.sessionID, TogetherIDs.session)
        XCTAssertTrue(room.state.invites.isEmpty)
        XCTAssertNil(room.state.notice)
    }

    func testARefusedJoinSaysTheEnginesSentenceAndStaysOutOfTheRoom() async {
        let engine = FakeWatchTogetherEngine()
        engine.room = roomSession()
        engine.joinRefusal = (WatchTogetherRefusals.kidNotAllowed, "Ask a parent to let this profile join.")
        engine.waiting = [togetherInvite()]
        let room = newRoom(engine)
        await room.refreshInvites()
        await room.join(room.state.invites[0])
        XCTAssertNil(room.state.session)
        XCTAssertEqual(room.state.notice, "Ask a parent to let this profile join.")
        // The invitation stays so the person can try again after a parent says yes.
        XCTAssertEqual(room.state.invites.count, 1)
    }

    func testAJoinToARoomThatIsGoneDropsTheInvitation() async {
        let engine = FakeWatchTogetherEngine()
        engine.joinRefusal = (WatchTogetherRefusals.notFound, "That session is not available.")
        engine.waiting = [togetherInvite()]
        let room = newRoom(engine)
        await room.refreshInvites()
        await room.join(room.state.invites[0])
        XCTAssertTrue(room.state.invites.isEmpty)
    }

    func testAJoinWhenTheEngineCannotBeReachedSaysSo() async {
        let engine = FakeWatchTogetherEngine()
        engine.down = true
        let room = newRoom(engine)
        await room.join(togetherInvite())
        XCTAssertEqual(room.state.notice, WatchTogetherWording.unreachable)
    }

    func testInvitationsToTheRoomWeAreInAreNotOfferedAgain() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.waiting = [togetherInvite(TogetherIDs.session), togetherInvite(TogetherIDs.id(10))]
        await room.refreshInvites()
        XCTAssertEqual(room.state.invites.map(\.sessionID), [TogetherIDs.id(10)])
    }

    func testAReportThatShowsANewerVersionReadsTheRoomAgain() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.change { $0.copy(assetID: TogetherIDs.assetB) }
        let advice = await room.report(positionSeconds: 10, isBuffering: false)
        XCTAssertNotNil(advice)
        XCTAssertEqual(room.state.session?.assetID, TogetherIDs.assetB)
        XCTAssertEqual(engine.count("session"), 1)
    }

    func testAReportWithNothingNewDoesNotReadTheRoomAgain() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        _ = await room.report(positionSeconds: 10, isBuffering: false)
        XCTAssertEqual(engine.count("session"), 0)
    }

    func testAnOlderReadingNeverReplacesANewerOne() async {
        let engine = FakeWatchTogetherEngine()
        engine.room = roomSession(assetID: TogetherIDs.assetB, version: 5)
        let room = await joined(engine)
        engine.room = roomSession(assetID: TogetherIDs.assetA, version: 3)
        await room.refreshSession()
        XCTAssertEqual(room.state.session?.assetID, TogetherIDs.assetB)
    }

    func testARoomThatNoLongerKnowsThePersonIsOverForThem() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.roomGone = true
        await room.refreshSession()
        XCTAssertNil(room.state.session)
        XCTAssertEqual(room.state.notice, WatchTogetherWording.sessionEnded)
    }

    func testAHostOnlyRefusalKeepsThePersonInTheRoomWithTheEnginesSentence() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.controlRefusal = (WatchTogetherRefusals.hostOnly, "Only the host can pause.")
        await room.control(WatchTogetherControl(WatchTogetherControlActions.pause))
        XCTAssertNotNil(room.state.session)
        XCTAssertEqual(room.state.notice, "Only the host can pause.")
        room.clearNotice()
        XCTAssertNil(room.state.notice)
    }

    func testAnUnreachableEngineLeavesThePersonInTheRoom() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.down = true
        await room.refreshSession()
        _ = await room.report(positionSeconds: 5, isBuffering: false)
        XCTAssertNotNil(room.state.session)
        XCTAssertNil(room.state.notice)
    }

    func testLeavingClearsTheRoomHereAndTellsTheEngineOnce() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        await room.leave()
        XCTAssertNil(room.state.session)
        XCTAssertEqual(engine.count("leave"), 1)
        // Leaving twice tells the Engine once.
        await room.leave()
        XCTAssertEqual(engine.count("leave"), 1)
    }

    func testWhoPausedIsShownForThreeSecondsThenGoes() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        clock = 10_000
        engine.change { $0.copy(lastAction: WatchTogetherLastAction(profileID: "p1", displayName: "Maya", action: WatchTogetherControlActions.pause, atText: "t1")) }
        await room.refreshSession()
        XCTAssertEqual(room.state.actionLabel, "Maya paused")
        clock = 12_900
        room.expireActionLabel(now: clock)
        XCTAssertEqual(room.state.actionLabel, "Maya paused")
        clock = 13_000
        room.expireActionLabel(now: clock)
        XCTAssertNil(room.state.actionLabel)
    }

    func testTheSameActionReadTwiceIsNotShownAgain() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        clock = 10_000
        engine.change { $0.copy(lastAction: WatchTogetherLastAction(profileID: "p1", displayName: "Maya", action: WatchTogetherControlActions.pause, atText: "t1")) }
        await room.refreshSession()
        clock = 14_000
        room.expireActionLabel(now: clock)
        engine.change { $0 }
        await room.refreshSession()
        XCTAssertNil(room.state.actionLabel)
    }

    func testSwitchingProfileLetsGoOfTheRoom() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        profile = TogetherIDs.profile2
        await room.ensureSameProfile()
        XCTAssertFalse(room.state.inSession)
    }

    func testTheCatchingUpAndSlowConnectionNotesFollowEachAnswer() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.showCatchingUp = true
        engine.suggestLowerQuality = true
        _ = await room.report(positionSeconds: 500, isBuffering: false)
        XCTAssertTrue(room.state.catchingUp)
        XCTAssertTrue(room.state.suggestLowerQuality)
        engine.showCatchingUp = false
        engine.suggestLowerQuality = false
        _ = await room.report(positionSeconds: 600, isBuffering: false)
        XCTAssertFalse(room.state.catchingUp)
        XCTAssertFalse(room.state.suggestLowerQuality)
    }

    func testResetForgetsTheRoomAndTheInvitationsWithoutTellingTheEngine() async {
        let engine = FakeWatchTogetherEngine()
        let room = await joined(engine)
        engine.waiting = [togetherInvite(TogetherIDs.id(10))]
        await room.refreshInvites()
        room.reset()
        XCTAssertEqual(room.state, WatchTogetherRoomState())
        XCTAssertEqual(engine.count("leave"), 0)
    }
}
