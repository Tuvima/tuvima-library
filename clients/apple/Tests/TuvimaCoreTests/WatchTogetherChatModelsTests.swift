import XCTest
@testable import TuvimaCore

/// The chat's wire shapes, written the way the Engine's contract (WatchTogetherChatContracts.cs) serializes them, its refusals, and the wording.
final class WatchTogetherChatModelsTests: XCTestCase {
    private func decode<T: Decodable>(_ text: String) throws -> T { try JSONDecoder().decode(T.self, from: Data(text.utf8)) }

    func testTheStatusReadsEveryFieldTheAppUses() throws {
        let status: WatchTogetherChatStatus = try decode(#"{"sessionId":"00000000-0000-4000-8000-000000000001","available":true,"on":true,"reason":null,"heading":"Faruqi Library","caps":{"people":25,"chars":500,"rooms":3},"future":1}"#)
        XCTAssertEqual(status.sessionID, TogetherIDs.session)
        XCTAssertTrue(status.available)
        XCTAssertTrue(status.on)
        XCTAssertNil(status.reason)
        XCTAssertEqual(status.heading, "Faruqi Library")
        XCTAssertEqual(status.caps, WatchTogetherChatCaps(people: 25, chars: 500, rooms: 3))
    }

    func testTheStatusReadsWhereTuvimaIDIsAndWhichAppTheCodeIsFor() throws {
        let status: WatchTogetherChatStatus = try decode(#"{"available":true,"on":true,"tuvimaIdAddress":"https://id.example","tuvimaIdClientId":"library-app"}"#)
        XCTAssertEqual(status.tuvimaIDConfiguration, TuvimaIDChatConfiguration(idBase: URL(string: "https://id.example/")!, clientID: "library-app"))
    }

    func testAnAddressThatIsMissingHalfGivenOrNotHTTPSGivesNoSignInAddress() throws {
        let none: WatchTogetherChatStatus = try decode(#"{"available":true,"tuvimaIdAddress":null,"tuvimaIdClientId":null}"#)
        XCTAssertNil(none.tuvimaIDConfiguration)
        let half: WatchTogetherChatStatus = try decode(#"{"available":true,"tuvimaIdAddress":"https://id.example/"}"#)
        XCTAssertNil(half.tuvimaIDConfiguration)
        let plain: WatchTogetherChatStatus = try decode(#"{"available":true,"tuvimaIdAddress":"http://id.example/","tuvimaIdClientId":"library-app"}"#)
        XCTAssertNil(plain.tuvimaIDConfiguration)
    }

    func testAMissingFieldBecomesTheEnginesOwnDefault() throws {
        let status: WatchTogetherChatStatus = try decode(#"{"reason":"hidden"}"#)
        XCTAssertFalse(status.available)
        XCTAssertFalse(status.on)
        XCTAssertEqual(status.reason, WatchTogetherChatReasons.hidden)
        XCTAssertEqual(status.caps, WatchTogetherChatCaps())
    }

    func testTheSeatCarriesTheTicketTheAddressAndTheCallersOwnSeat() throws {
        let seat: WatchTogetherChatSeat = try decode(#"{"ticket":"T","address":"wss://social.example/v1/rooms","heading":"Faruqi Library","seat":"s9","expiresAtUtc":"2026-12-10T10:02:00+00:00","caps":{"people":25,"chars":500,"rooms":3}}"#)
        XCTAssertEqual(seat.ticket, "T")
        XCTAssertEqual(seat.address, "wss://social.example/v1/rooms")
        XCTAssertEqual(seat.seat, "s9")
    }

    func testTheCardCarriesTheEnginesWordingAndThisProfilesAnswer() throws {
        let card: WatchTogetherChatCard = try decode(#"{"title":"Before you chat","points":["a","b"],"accept":"Chat","decline":"Not now","agreed":true}"#)
        XCTAssertEqual(card.title, "Before you chat")
        XCTAssertEqual(card.points, ["a", "b"])
        XCTAssertEqual(card.accept, "Chat")
        XCTAssertEqual(card.decline, "Not now")
        XCTAssertTrue(card.agreed)
        XCTAssertFalse(card.with(agreed: false).agreed)
    }

    func testTheRoutesAreTheEnginesOwn() {
        let id = TogetherIDs.session
        XCTAssertEqual(ClientRoutes.watchTogetherChat(id), "/api/v1/watch-together/sessions/00000000-0000-4000-8000-000000000001/chat")
        XCTAssertEqual(ClientRoutes.watchTogetherChatSeat(id), "/api/v1/watch-together/sessions/00000000-0000-4000-8000-000000000001/chat/seat")
        XCTAssertEqual(ClientRoutes.watchTogetherChatCard, "/api/v1/watch-together/chat/card")
    }

    func testABusyChatServiceIsARefusalToSayQuietlyNotABrokenEngine() {
        let busy: WatchTogetherCall<Int> = WatchTogetherCalls.fromChatHTTP(status: 503, body: #"{"code":"chat_unavailable"}"#)
        XCTAssertEqual(busy, .refused(code: WatchTogetherChatErrors.unavailable, message: "Chat is unavailable"))
        let hidden: WatchTogetherCall<Int> = WatchTogetherCalls.fromChatHTTP(status: 403, body: #"{"code":"chat_hidden","detail":"Chat is not available."}"#)
        XCTAssertEqual(hidden, .refused(code: WatchTogetherChatErrors.hidden, message: "Chat is not available."))
        let broken: WatchTogetherCall<Int> = WatchTogetherCalls.fromChatHTTP(status: 500, body: "")
        XCTAssertEqual(broken, .down("HTTP 500"))
    }

    func testNothingIsSaidAboutTuvimaIDForARefusalThatMeansNotSignedInOrNoPlan() {
        let caps = WatchTogetherChatCaps()
        XCTAssertNil(WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.hidden, caps: caps))
        XCTAssertNil(WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.notInPlan, caps: caps))
        XCTAssertEqual(WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.chatOff, caps: caps), "Chat is off for this session.")
        XCTAssertEqual(WatchTogetherChatWording.noteForRefusal(WatchTogetherChatErrors.roomLimit, caps: caps), "This server can have 3 chat rooms open at once, and they are all in use.")
        XCTAssertEqual(WatchTogetherChatWording.noteForRefusal("anything-else", caps: caps), "Chat is unavailable")
    }

    func testTheCapsNotesCarryTheServersNumbers() {
        let caps = WatchTogetherChatCaps(people: 25, chars: 500, rooms: 3)
        XCTAssertEqual(WatchTogetherChatWording.noteForUnavailable("full", caps: caps), "A chat room has 25 seats, and all of them are taken.")
        XCTAssertEqual(WatchTogetherChatWording.noteForError("too_long", caps: caps), "A message can be up to 500 characters.")
        XCTAssertNil(WatchTogetherChatWording.noteForError("slow_down", caps: caps))
        XCTAssertEqual(WatchTogetherChatWording.noteForUnavailable("server_off", caps: caps), "Chat is not switched on for this server right now.")
    }
}
