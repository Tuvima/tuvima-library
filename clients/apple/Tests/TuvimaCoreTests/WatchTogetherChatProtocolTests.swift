import XCTest
@testable import TuvimaCore

/// The Tuvima Social room protocol (contract 14.5): what the app understands, what it sends, and the limits it keeps to.
final class WatchTogetherChatProtocolTests: XCTestCase {
    func testAJoinedFrameCarriesTheSeatTheServerNameAndWhoIsHere() {
        let frame = ChatFrames.parse(#"{"t":"joined","seat":"s1","room":"r","space":{"name":"Faruqi Library"},"here":[{"seat":"s1","name":"Sam","joined":"x"},{"seat":"s2","name":"Maya"}],"caps":{"people":25,"chars":500}}"#)
        XCTAssertEqual(frame, .joined(seat: "s1", heading: "Faruqi Library", here: [ChatPerson(seat: "s1", name: "Sam"), ChatPerson(seat: "s2", name: "Maya")]))
    }

    func testMessagesReactionsPresenceAndAnswersAreRead() {
        XCTAssertEqual(ChatFrames.parse(#"{"t":"said","id":"m1","seat":"s2","name":"Maya","text":"Hello","at":"x"}"#), .said(id: "m1", seat: "s2", name: "Maya", text: "Hello"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"reacted","seat":"s2","r":"laugh"}"#), .reacted(seat: "s2", code: "laugh"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"typing","seat":"s2"}"#), .typing(seat: "s2"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"here","seat":"s3","name":"Jo"}"#), .here(seat: "s3", name: "Jo"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"left","seat":"s3"}"#), .left(seat: "s3"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"removed"}"#), .removed)
        XCTAssertEqual(ChatFrames.parse(#"{"t":"closed"}"#), .closed)
        XCTAssertEqual(ChatFrames.parse(#"{"t":"unavailable","reason":"full"}"#), .unavailable(reason: "full"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"error","code":"slow_down"}"#), .error(code: "slow_down"))
        XCTAssertEqual(ChatFrames.parse(#"{"t":"ok","for":"report"}"#), .ok(for: "report"))
    }

    func testAnythingThatIsNotAFrameThisAppUnderstandsIsIgnored() {
        XCTAssertNil(ChatFrames.parse(""))
        XCTAssertNil(ChatFrames.parse("not json"))
        XCTAssertNil(ChatFrames.parse(#"{"no":"type"}"#))
        XCTAssertNil(ChatFrames.parse(#"{"t":"something-newer"}"#))
        XCTAssertNil(ChatFrames.parse(#"{"t":"said"}"#))
        XCTAssertNil(ChatFrames.parse(String(repeating: "x", count: ChatLimits.maxIncomingCharacters + 1)))
    }

    func testTheJoinFrameIsTheTicketAndThePassAndNothingElse() throws {
        let text = try XCTUnwrap(ChatFrames.join(ticket: "T", pass: "P"))
        let object = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: String])
        XCTAssertEqual(object, ["t": "join", "ticket": "T", "pass": "P"])
    }

    func testOutgoingFramesUseTheContractsNames() throws {
        XCTAssertEqual(ChatFrames.say("hi"), #"{"t":"say","text":"hi"}"#)
        XCTAssertEqual(ChatFrames.react("heart"), #"{"r":"heart","t":"react"}"#)
        XCTAssertNil(ChatFrames.react("angry"))
        XCTAssertEqual(ChatFrames.moderation("block", seat: "s2"), #"{"t":"block","who":"s2"}"#)
        XCTAssertNil(ChatFrames.moderation("kick", seat: "s2"))
        XCTAssertEqual(ChatFrames.typing, #"{"t":"typing"}"#)
        XCTAssertEqual(ChatFrames.leave, #"{"t":"leave"}"#)
    }

    func testAFrameOverFourKilobytesIsNeverSent() {
        XCTAssertNil(ChatFrames.say(String(repeating: "é", count: 3000)))
    }

    func testAReportNamesTheMessageAndAKnownReasonAndTrimsAnOverlongNoteToFit() throws {
        XCTAssertNil(ChatFrames.report(messageID: "", reason: "illegal_content", note: nil))
        XCTAssertNil(ChatFrames.report(messageID: "m1", reason: "rude", note: nil))
        let plain = try XCTUnwrap(ChatFrames.report(messageID: "m1", reason: "illegal_content", note: "  "))
        XCTAssertFalse(plain.contains("note"))
        let long = try XCTUnwrap(ChatFrames.report(messageID: String(repeating: "m", count: 3000), reason: "child_safety", note: String(repeating: "é", count: 1000)))
        XCTAssertLessThanOrEqual(long.utf8.count, ChatLimits.frameBytes)
        XCTAssertTrue(long.contains("note"))
    }

    func testAMessageIsTrimmedNeverEmptyNeverOver500CharactersAndNeverFasterThanOneASecond() {
        XCTAssertEqual(ChatRules.checkSay("  hello  ", lastSentMs: nil, nowMs: 0), .ok("hello"))
        XCTAssertEqual(ChatRules.checkSay("   ", lastSentMs: nil, nowMs: 0), .empty)
        XCTAssertEqual(ChatRules.checkSay(String(repeating: "a", count: 501), lastSentMs: nil, nowMs: 0), .tooLong)
        XCTAssertEqual(ChatRules.checkSay(String(repeating: "a", count: 500), lastSentMs: nil, nowMs: 0), .ok(String(repeating: "a", count: 500)))
        XCTAssertEqual(ChatRules.checkSay("again", lastSentMs: 1_000, nowMs: 1_900), .slowDown)
        XCTAssertEqual(ChatRules.checkSay("again", lastSentMs: 1_000, nowMs: 2_000), .ok("again"))
    }

    func testABusyChatServiceIsRetriedThreeTimesWithGrowingWaitsAndTheOthersNever() {
        XCTAssertEqual(ChatRules.decideUnavailable("try_later", attempt: 0), ChatRetryDecision(retry: true, delayMs: 1_000, kind: "try_later"))
        XCTAssertEqual(ChatRules.decideUnavailable("try_later", attempt: 1).delayMs, 2_000)
        XCTAssertEqual(ChatRules.decideUnavailable("try_later", attempt: 2).delayMs, 4_000)
        XCTAssertFalse(ChatRules.decideUnavailable("try_later", attempt: 3).retry)
        XCTAssertEqual(ChatRules.retryDelayMs(9), 8_000)
        for reason in ["server_off", "full", "not_allowed"] {
            let decision = ChatRules.decideUnavailable(reason, attempt: 0)
            XCTAssertFalse(decision.retry)
            XCTAssertEqual(decision.kind, reason)
        }
        XCTAssertEqual(ChatRules.decideUnavailable("something-new", attempt: 0).kind, "try_later")
    }

    func testOnlyAWebSocketAddressIsEverOpened() {
        XCTAssertNotNil(ChatRules.socketURL("wss://social.example/v1/rooms"))
        XCTAssertNotNil(ChatRules.socketURL("ws://localhost:5230/v1/rooms"))
        XCTAssertNil(ChatRules.socketURL("https://social.example/v1/rooms"))
        XCTAssertNil(ChatRules.socketURL("file:///etc/passwd"))
        XCTAssertNil(ChatRules.socketURL("wss://bad host/rooms"))
        XCTAssertNil(ChatRules.socketURL(""))
    }

    func testAThrottleLetsOneCallThroughEveryInterval() {
        var gate = ChatThrottle(intervalMs: 200)
        XCTAssertTrue(gate.allow(nowMs: 0))
        XCTAssertFalse(gate.allow(nowMs: 199))
        XCTAssertTrue(gate.allow(nowMs: 200))
    }

    func testTheListKeepsTheLast200AndHidesAMutedSeatsMessagesInPlace() {
        var log = ChatRoomLog()
        log.addSaid(id: "m1", seat: "s2", name: "Maya", text: "a", own: false)
        log.addSaid(id: "m2", seat: "s3", name: "Jo", text: "b", own: false)
        log.setSeatHidden("s2", hidden: true)
        XCTAssertEqual(log.visible.map(\.text), ["b"])
        log.setSeatHidden("s2", hidden: false)
        XCTAssertEqual(log.visible.map(\.text), ["a", "b"])
        for index in 0..<250 { log.addNote("n\(index)") }
        XCTAssertEqual(log.rows.count, ChatLimits.maxRows)
        XCTAssertEqual(log.rows.last?.text, "n249")
        log.clear()
        XCTAssertTrue(log.rows.isEmpty)
    }

    func testAReactionReadsLikeTheDashboards() {
        var log = ChatRoomLog()
        log.addReaction(name: "Maya", label: "Laugh")
        XCTAssertEqual(log.rows.first?.text, "Maya reacted: Laugh")
    }
}
