import XCTest
@testable import TuvimaCore

/// The Watch Together wire shapes, written the way the Engine's contract (WatchTogetherContracts.cs) serializes them, and the routes.
final class WatchTogetherModelsTests: XCTestCase {
    private let sessionJSON = """
    {
      "sessionId": "5f1d2c3b-0000-4000-8000-000000000001",
      "assetId": "5f1d2c3b-0000-4000-8000-0000000000a1",
      "workId": "5f1d2c3b-0000-4000-8000-0000000000b1",
      "state": "playing",
      "positionSeconds": 61.5,
      "rate": 1.25,
      "serverTimeUtc": "2026-12-10T10:00:00+00:00",
      "version": 7,
      "hostOnlyControl": true,
      "waitingForProfileId": null,
      "members": [
        { "profileId": "p-1", "displayName": "Maya", "avatarColor": "#8852FC", "isHost": true, "isBuffering": false, "isBehind": false },
        { "profileId": "p-2", "displayName": "Jordan", "avatarColor": null, "isHost": false, "isBuffering": true, "isBehind": true }
      ],
      "lastAction": { "profileId": "p-1", "displayName": "Maya", "action": "pause", "atUtc": "2026-12-10T10:00:00+00:00" },
      "extraFieldFromANewerEngine": 1
    }
    """

    private func decode<T: Decodable>(_ text: String) throws -> T {
        try JSONDecoder().decode(T.self, from: Data(text.utf8))
    }

    func testASessionReadsEveryFieldTheAppUses() throws {
        let room: WatchTogetherSession = try decode(sessionJSON)
        XCTAssertEqual(room.sessionID, UUID(uuidString: "5f1d2c3b-0000-4000-8000-000000000001"))
        XCTAssertEqual(room.assetID, UUID(uuidString: "5f1d2c3b-0000-4000-8000-0000000000a1"))
        XCTAssertEqual(room.workID, UUID(uuidString: "5f1d2c3b-0000-4000-8000-0000000000b1"))
        XCTAssertEqual(room.state, WatchTogetherPlayStates.playing)
        XCTAssertEqual(room.positionSeconds, 61.5)
        XCTAssertEqual(room.rate, 1.25)
        XCTAssertEqual(room.version, 7)
        XCTAssertTrue(room.hostOnlyControl)
        XCTAssertNil(room.waitingForProfileID)
        XCTAssertEqual(room.members.map(\.displayName), ["Maya", "Jordan"])
        XCTAssertTrue(room.members[0].isHost)
        XCTAssertTrue(room.members[1].isBehind)
        XCTAssertEqual(room.lastAction?.action, "pause")
    }

    func testASessionWithNoWorkIDOrTheEmptyGuidHasNoWorkID() throws {
        let empty = sessionJSON.replacingOccurrences(
            of: "5f1d2c3b-0000-4000-8000-0000000000b1", with: "00000000-0000-0000-0000-000000000000"
        )
        XCTAssertNil((try decode(empty) as WatchTogetherSession).workID)
        let missing = """
        { "sessionId": "5f1d2c3b-0000-4000-8000-000000000001", "assetId": "5f1d2c3b-0000-4000-8000-0000000000a1" }
        """
        XCTAssertNil((try decode(missing) as WatchTogetherSession).workID)
    }

    func testASessionMissingItsOptionalPartsStillReadsWithTheEnginesDefaults() throws {
        let room: WatchTogetherSession = try decode(
            """
            { "sessionId": "5f1d2c3b-0000-4000-8000-000000000001", "assetId": "5f1d2c3b-0000-4000-8000-0000000000a1" }
            """
        )
        XCTAssertEqual(room.state, WatchTogetherPlayStates.paused)
        XCTAssertEqual(room.rate, 1)
        XCTAssertTrue(room.members.isEmpty)
        XCTAssertNil(room.lastAction)
    }

    func testASessionWithoutAnIDDoesNotRead() {
        XCTAssertThrowsError(try decode("""
        { "assetId": "5f1d2c3b-0000-4000-8000-0000000000a1" }
        """) as WatchTogetherSession)
    }

    func testInvitationsReadTheirHostAndTime() throws {
        let list: WatchTogetherInviteList = try decode(
            """
            { "invites": [ { "sessionId": "5f1d2c3b-0000-4000-8000-000000000001", "assetId": "5f1d2c3b-0000-4000-8000-0000000000a1",
              "workId": null, "hostDisplayName": "Maya", "invitedAtUtc": "2026-12-10T10:00:00Z" } ] }
            """
        )
        XCTAssertEqual(list.invites.count, 1)
        XCTAssertEqual(list.invites[0].hostDisplayName, "Maya")
        XCTAssertNil(list.invites[0].workID)
        let expected = OfflineLogic.parseIso("2026-12-10T10:00:00Z").map { Int64($0.timeIntervalSince1970 * 1000) } ?? -1
        XCTAssertEqual(list.invites[0].invitedAtMs, expected)
    }

    func testNoInvitationsReadsAsAnEmptyList() throws {
        XCTAssertTrue((try decode("{}") as WatchTogetherInviteList).invites.isEmpty)
    }

    func testAdviceReadsItsActionTargetAndVersion() throws {
        let advice: WatchTogetherSyncAdvice = try decode(
            """
            { "action": "seek", "targetPositionSeconds": 100.25, "speedFactor": 1.05, "driftSeconds": -4.5, "showCatchingUp": true,
              "suggestLowerQuality": false, "state": "playing", "rate": 1.0, "version": 12 }
            """
        )
        XCTAssertEqual(advice.action, WatchTogetherAdviceKinds.seek)
        XCTAssertEqual(advice.targetPositionSeconds, 100.25)
        XCTAssertEqual(advice.driftSeconds, -4.5)
        XCTAssertTrue(advice.showCatchingUp)
        XCTAssertFalse(advice.suggestLowerQuality)
        XCTAssertEqual(advice.version, 12)
    }

    func testAControlRequestSendsOnlyWhatTheActionNeeds() {
        let seek = WatchTogetherControl(WatchTogetherControlActions.seek, positionSeconds: 90.5).body
        XCTAssertEqual(seek["action"] as? String, "seek")
        XCTAssertEqual(seek["positionSeconds"] as? Double, 90.5)
        XCTAssertNil(seek["rate"])
        XCTAssertNil(seek["assetId"])

        let pause = WatchTogetherControl(WatchTogetherControlActions.pause).body
        XCTAssertEqual(Set(pause.keys), ["action"])
    }

    func testATitleChangeSendsTheFileAndThePageAsLowerCaseGuids() {
        let change = WatchTogetherControl(
            WatchTogetherControlActions.changeTitle, assetID: TogetherIDs.assetB, workID: TogetherIDs.workB
        ).body
        XCTAssertEqual(change["assetId"] as? String, TogetherIDs.assetB.uuidString.lowercased())
        XCTAssertEqual(change["workId"] as? String, TogetherIDs.workB.uuidString.lowercased())

        let noPage = WatchTogetherControl(WatchTogetherControlActions.changeTitle, assetID: TogetherIDs.assetB).body
        XCTAssertNil(noPage["workId"])
    }

    func testAReportNeverSendsANegativePosition() {
        let body = WatchTogetherReport.body(positionSeconds: -3, isBuffering: true)
        XCTAssertEqual(body["positionSeconds"] as? Double, 0)
        XCTAssertEqual(body["isBuffering"] as? Bool, true)
    }

    func testIDsAreComparedWithoutCase() {
        XCTAssertEqual(
            UUID(uuidString: "ABCDEF00-0000-4000-8000-000000000001"), UUID(uuidString: "abcdef00-0000-4000-8000-000000000001")
        )
        XCTAssertNil(WatchTogetherIDs.real("00000000-0000-0000-0000-000000000000"))
        XCTAssertNil(WatchTogetherIDs.real("not a guid"))
        XCTAssertNotNil(WatchTogetherIDs.real(" 5f1d2c3b-0000-4000-8000-000000000001 "))
    }

    func testARefusalKeepsTheEnginesCodeAndSentence() {
        let call: WatchTogetherCall<Int> = WatchTogetherCalls.fromHTTP(
            status: 403,
            body: #"{ "title": "Access denied.", "status": 403, "detail": "Ask a parent to let this profile join.", "code": "kid-not-allowed" }"#
        )
        XCTAssertEqual(call, .refused(code: WatchTogetherRefusals.kidNotAllowed, message: "Ask a parent to let this profile join."))
    }

    func testARefusalWithNoCodeStillSaysWhichOfTheTwoItWas() {
        let notFound: WatchTogetherCall<Int> = WatchTogetherCalls.fromHTTP(status: 404, body: "{}")
        XCTAssertEqual(notFound, .refused(code: WatchTogetherRefusals.notFound, message: WatchTogetherCalls.unavailableMessage))
        let full: WatchTogetherCall<Int> = WatchTogetherCalls.fromHTTP(status: 409, body: "")
        XCTAssertEqual(full, .refused(code: WatchTogetherRefusals.full, message: WatchTogetherCalls.unavailableMessage))
        let bad: WatchTogetherCall<Int> = WatchTogetherCalls.fromHTTP(status: 400, body: "not json")
        XCTAssertEqual(bad, .refused(code: WatchTogetherRefusals.unavailable, message: WatchTogetherCalls.unavailableMessage))
    }

    func testAServerErrorIsTheEngineBeingDownNotARefusal() {
        let broken: WatchTogetherCall<Int> = WatchTogetherCalls.fromHTTP(status: 500, body: "")
        XCTAssertEqual(broken, .down("HTTP 500"))
        let signedOut: WatchTogetherCall<Int> = WatchTogetherCalls.fromHTTP(status: 401, body: "")
        XCTAssertEqual(signedOut, .down("HTTP 401"))
    }

    func testTheRoutesStayInsideAPIV1() {
        let id = UUID(uuidString: "5F1D2C3B-0000-4000-8000-000000000001")!
        XCTAssertEqual(ClientRoutes.watchTogetherInvites, "/api/v1/watch-together/invites")
        XCTAssertEqual(ClientRoutes.watchTogetherSession(id), "/api/v1/watch-together/sessions/5f1d2c3b-0000-4000-8000-000000000001")
        XCTAssertEqual(ClientRoutes.watchTogetherJoin(id), "/api/v1/watch-together/sessions/5f1d2c3b-0000-4000-8000-000000000001/join")
        XCTAssertEqual(ClientRoutes.watchTogetherDecline(id), "/api/v1/watch-together/sessions/5f1d2c3b-0000-4000-8000-000000000001/decline")
        XCTAssertEqual(ClientRoutes.watchTogetherLeave(id), "/api/v1/watch-together/sessions/5f1d2c3b-0000-4000-8000-000000000001/leave")
        XCTAssertEqual(ClientRoutes.watchTogetherControl(id), "/api/v1/watch-together/sessions/5f1d2c3b-0000-4000-8000-000000000001/control")
        XCTAssertEqual(ClientRoutes.watchTogetherReport(id), "/api/v1/watch-together/sessions/5f1d2c3b-0000-4000-8000-000000000001/report")
    }
}
