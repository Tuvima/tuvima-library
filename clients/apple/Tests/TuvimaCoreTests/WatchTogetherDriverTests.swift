import XCTest
@testable import TuvimaCore

/// Drives the player loop against a stand-in Engine and a hand-written player, one look every half second on a fake clock (nothing
/// waits). The done-when of the packet: an invitation shows, joining puts the player in step, and the player stays in step through
/// pause, seek and episode change, both ways.
@MainActor
final class WatchTogetherDriverTests: XCTestCase {
    private let engine = FakeWatchTogetherEngine()
    private let player = FakeWatchTogetherPlayer()
    private var clock: Int64 = 0
    private var room: WatchTogetherRoom!
    private var driver: WatchTogetherDriver!

    private func join(_ start: WatchTogetherSession = roomSession(positionSeconds: 100)) async {
        engine.room = start
        engine.waiting = [togetherInvite()]
        room = WatchTogetherRoom(api: engine, nowMs: { self.clock })
        driver = WatchTogetherDriver(room: room, player: player)
        await room.refreshInvites()
        await room.join(room.state.invites[0])
    }

    /// Lets `ms` of the fake clock pass, one look every half second; the player keeps playing in real time if `advance` is set.
    private func tickFor(_ ms: Int64, advance: Bool = true) async {
        var left = ms
        while left > 0 {
            clock += WatchTogetherDriver.tickMs
            left -= WatchTogetherDriver.tickMs
            if advance && player.playing && !player.buffering { player.position += Double(WatchTogetherDriver.tickMs) / 1000 * player.rate }
            // The room's own clock runs on while it plays.
            if let current = engine.room, current.state == WatchTogetherPlayStates.playing {
                engine.room = current.copy(positionSeconds: current.positionSeconds + Double(WatchTogetherDriver.tickMs) / 1000 * current.rate)
            }
            await driver.tick(nowMs: clock)
        }
    }

    func testAnInvitationIsFoundJoinedAndThePlayerIsMovedIntoStepWithoutEchoingItBack() async {
        await join()
        player.position = 0
        await driver.tick(nowMs: clock)
        XCTAssertEqual(player.seeks, [100])
        await tickFor(10_000)
        XCTAssertTrue(engine.controls.isEmpty, "What the room made the player do must never be sent back")
        XCTAssertLessThan(abs(player.position - (engine.room?.positionSeconds ?? -1000)), 2.5)
    }

    func testAJoinerWhoStartsPlayingIntoAPausedRoomIsHeldNotUnpausingTheOthers() async {
        await join(roomSession(state: WatchTogetherPlayStates.paused, positionSeconds: 50))
        player.position = 0
        player.playing = true
        await tickFor(5_000)
        XCTAssertTrue(engine.controls.isEmpty)
        XCTAssertFalse(player.playing)
        XCTAssertEqual(player.position, 50, accuracy: 0.5)
    }

    func testWhenAnotherMemberPausesThePlayerPausesAtTheRoomsPlace() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        engine.change { $0.copy(state: WatchTogetherPlayStates.paused, positionSeconds: 130) }
        await tickFor(4_000, advance: false)
        XCTAssertFalse(player.playing)
        XCTAssertEqual(player.position, 130, accuracy: 0.5)
        XCTAssertTrue(engine.controls.isEmpty)
    }

    func testWhenTheRoomResumesThePausedPlayerPlaysAgain() async {
        await join(roomSession(state: WatchTogetherPlayStates.paused, positionSeconds: 50))
        player.position = 50
        await tickFor(3_000, advance: false)
        XCTAssertFalse(player.playing)
        engine.change { $0.copy(state: WatchTogetherPlayStates.playing) }
        await tickFor(4_000)
        XCTAssertTrue(player.playing)
        XCTAssertTrue(engine.controls.isEmpty)
    }

    func testAPersonPausingTheirOwnPlayerPausesTheRoom() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        player.playing = false
        await tickFor(1_000, advance: false)
        XCTAssertEqual(engine.controls.map(\.action), [WatchTogetherControlActions.pause])
        XCTAssertEqual(engine.room?.state, WatchTogetherPlayStates.paused)
    }

    func testAPersonSeekingTheirOwnPlayerMovesTheRoom() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        player.position = 600
        await tickFor(1_000)
        XCTAssertEqual(engine.controls.count, 1)
        XCTAssertEqual(engine.controls.first?.action, WatchTogetherControlActions.seek)
        XCTAssertEqual(engine.controls.first?.positionSeconds ?? -1, 600, accuracy: 1.5)
    }

    func testAStallWhileBufferingIsNeitherAPauseNorASeek() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        // The picture stalls for six seconds: the position stops while the person still wants it playing.
        player.buffering = true
        await tickFor(6_000, advance: false)
        player.buffering = false
        await tickFor(1_000)
        XCTAssertTrue(engine.controls.isEmpty)
        XCTAssertTrue(engine.reports.contains { $0.buffering })
    }

    func testAPlayerThatFellFarBehindAfterALongStallIsSoughtBackToTheRoomWithoutTellingTheRoom() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        // The picture stalls for half a minute while the room plays on, then the device is a long way behind.
        player.buffering = true
        await tickFor(30_000, advance: false)
        player.buffering = false
        await tickFor(3_000)
        XCTAssertFalse(player.seeks.isEmpty)
        XCTAssertEqual(player.position, engine.room?.positionSeconds ?? -1000, accuracy: 3)
        XCTAssertTrue(engine.controls.isEmpty)
    }

    func testWhenTheRoomChangesEpisodeThePlayerIsMovedOnceAndTheChangeIsNotSentBack() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        engine.change { $0.copy(assetID: TogetherIDs.assetB, workID: TogetherIDs.workB, positionSeconds: 0) }
        await tickFor(6_000)
        XCTAssertEqual(player.opened, [TogetherIDs.assetB])
        XCTAssertTrue(engine.controls.isEmpty)
        // The player now shows the new episode and settles into step with it.
        player.assetID = TogetherIDs.assetB
        player.position = 0
        player.clearSeeks()
        await tickFor(6_000)
        XCTAssertEqual(player.opened, [TogetherIDs.assetB])
        XCTAssertTrue(engine.controls.isEmpty)
    }

    func testATitleThePlayerCannotOpenRightNowIsAskedAgainLater() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        player.openAccepted = false
        engine.change { $0.copy(assetID: TogetherIDs.assetB) }
        await tickFor(4_000)
        XCTAssertGreaterThan(player.opened.count, 1)
        player.openAccepted = true
        let before = player.opened.count
        await tickFor(3_000)
        XCTAssertEqual(player.opened.count, before + 1)
        await tickFor(3_000)
        XCTAssertEqual(player.opened.count, before + 1)
    }

    func testAPersonChoosingAnotherEpisodeTellsTheRoom() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        player.assetID = TogetherIDs.assetB
        player.workID = TogetherIDs.workB
        player.position = 0
        await tickFor(2_000)
        XCTAssertEqual(engine.controls.count, 1)
        XCTAssertEqual(engine.controls.first?.action, WatchTogetherControlActions.changeTitle)
        XCTAssertEqual(engine.controls.first?.assetID, TogetherIDs.assetB)
        XCTAssertEqual(room.state.session?.assetID, TogetherIDs.assetB)
        XCTAssertTrue(player.opened.isEmpty, "The player is already on the new episode, so nothing is opened")
    }

    func testAChangeOfTitleTheRoomRefusesBringsThePlayerBackToTheRoomsTitle() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        engine.controlRefusal = (WatchTogetherRefusals.hostOnly, "Only the host can choose another episode.")
        player.assetID = TogetherIDs.assetB
        await tickFor(2_000)
        XCTAssertEqual(Set(player.opened), [TogetherIDs.assetA])
        XCTAssertEqual(room.state.notice, "Only the host can choose another episode.")
        // The refused request is not repeated every half second.
        XCTAssertLessThanOrEqual(engine.count("control"), 1)
    }

    func testAPersonsSpeedChangeReachesTheRoomAndTheRoomsNudgeDoesNot() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        player.rate = 1.5
        await tickFor(1_000)
        XCTAssertEqual(engine.controls.count, 1)
        XCTAssertEqual(engine.controls.first?.action, WatchTogetherControlActions.speed)
        XCTAssertEqual(engine.controls.first?.rate ?? 0, 1.5, accuracy: 0.0001)
    }

    func testARoomThatEndedIsNoticedWhileThePlayerIsStillConnecting() async {
        await join()
        player.available = false
        await tickFor(1_000)
        engine.roomGone = true
        await tickFor(3_000)
        XCTAssertNil(room.state.session)
        XCTAssertEqual(room.state.notice, WatchTogetherWording.sessionEnded)
    }

    func testLeavingTheRoomPutsTheSpeedBackToTheRoomsAndStopsAllCalls() async {
        await join(roomSession(positionSeconds: 100, rate: 1))
        player.position = 100
        await tickFor(3_000)
        player.rate = 1.05
        await driver.tick(nowMs: clock)
        await room.leave()
        await driver.tick(nowMs: clock + 500)
        XCTAssertEqual(player.rate, 1, accuracy: 0.0001)
        let calls = engine.calls.count
        await tickFor(10_000)
        XCTAssertEqual(engine.calls.count, calls)
    }

    func testWithNoPlayerYetTheRoomIsStillReadAboutEveryTwoSeconds() async {
        await join()
        player.available = false
        await tickFor(10_000)
        let reads = engine.count("session")
        XCTAssertTrue((4...6).contains(reads), "expected about 5 reads, got \(reads)")
        XCTAssertEqual(engine.reports.count, 0)
    }

    func testWithAPlayerTheRoomIsReportedToAboutEveryTwoSecondsAndNotReadSeparately() async {
        await join()
        player.position = 100
        await tickFor(10_000)
        XCTAssertTrue((4...6).contains(engine.reports.count), "expected about 5 reports, got \(engine.reports.count)")
        XCTAssertEqual(engine.count("session"), 0)
    }

    func testAPlayerPausedWhileTheScreenWasAwayIsPutBackInStepNotTakenForAPersonPausing() async {
        await join()
        player.position = 100
        await tickFor(4_000)
        // The screen stops looking, the device pauses the video with it, and the screen comes back later.
        driver.settle()
        player.playing = false
        await tickFor(6_000, advance: false)
        XCTAssertTrue(engine.controls.isEmpty, "Being paused by the device must not pause the room")
        XCTAssertTrue(player.playing)
        XCTAssertEqual(engine.room?.state, WatchTogetherPlayStates.playing)
    }

    func testTheLookEndsByItselfWhenTheRoomIsOver() async {
        await join()
        player.position = 100
        await room.leave()
        // The loop returns once the room is over for the person; a cancelled task would otherwise run for ever.
        await driver.run(isLooking: { true }, nowMs: { self.clock })
        XCTAssertNil(room.state.session)
    }
}
