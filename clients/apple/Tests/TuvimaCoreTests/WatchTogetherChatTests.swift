import XCTest
@testable import TuvimaCore

/// The chat of one Watch Together room, against a hand-written stand-in for the Engine's chat routes, the chat pass and Tuvima Social's room.
@MainActor
final class WatchTogetherChatTests: XCTestCase {
    private var clock: Int64 = 1_000_000
    private let engine = FakeChatEngine()
    private let sockets = FakeChatSockets()
    private let pass = FakeChatPass(pass: "pass-1")

    private func chat(canWrite: Bool = true) -> WatchTogetherChat {
        WatchTogetherChat(
            api: engine, passes: pass, canWrite: canWrite, sockets: sockets, nowMs: { self.clock },
            // A wait is over at once, so a retry does not slow the test down.
            sleep: { _ in },
            autoRefresh: false
        )
    }

    /// A chat that has read the Engine for this room, with the card already agreed to.
    private func ready(canWrite: Bool = true, agreed: Bool = true) async -> WatchTogetherChat {
        engine.cardAnswer = .ok(chatCard(agreed: agreed))
        let chat = chat(canWrite: canWrite)
        chat.follow(TogetherIDs.session)
        await eventually { chat.state.status != nil && (chat.state.card != nil || chat.state.status?.reason == WatchTogetherChatReasons.hidden) }
        return chat
    }

    /// Opens the panel and plays the room's `joined` frame, so the person is in.
    private func joined(_ chat: WatchTogetherChat) async -> FakeChatSocket {
        chat.openPanel()
        await eventually { self.sockets.last != nil && !(self.sockets.last?.sent.isEmpty ?? true) }
        let socket = sockets.last!
        socket.say(#"{"t":"joined","seat":"seat-me","space":{"name":"Faruqi Library"},"here":[{"seat":"seat-me","name":"Sam"},{"seat":"seat-maya","name":"Maya"}]}"#)
        await eventually { chat.state.phase == .joined }
        return socket
    }

    // MARK: Who is shown chat

    func testALocallySignedInAppDrawsNothingAndAsksNothingMore() async {
        engine.statusAnswer = .ok(chatStatus(available: false, on: false, reason: WatchTogetherChatReasons.hidden))
        let chat = chat()
        chat.follow(TogetherIDs.session)
        await eventually { chat.state.status != nil }
        XCTAssertEqual(chat.state.surface, .nothing)
        XCTAssertEqual(engine.count("card"), 0, "nothing about the card is asked of a person chat is not for")
        chat.openPanel()
        XCTAssertFalse(chat.state.panelOpen)
        XCTAssertNil(sockets.last)
    }

    func testAProfileWithoutATuvimaIDIsHiddenEvenWhenTheServerCanOfferChat() async {
        engine.statusAnswer = .ok(chatStatus(available: true, on: false, reason: WatchTogetherChatReasons.hidden))
        let chat = chat()
        chat.follow(TogetherIDs.session)
        await eventually { chat.state.status != nil }
        XCTAssertEqual(chat.state.surface, .nothing)
    }

    func testNoPlanAndNoAgreementDrawsNothingNotEvenASentence() async {
        engine.statusAnswer = .ok(chatStatus(available: false, on: false, reason: WatchTogetherChatReasons.notInPlan))
        let chat = await ready(agreed: false)
        XCTAssertEqual(chat.state.surface, .nothing)
    }

    func testAPlanThatLapsedAfterTheyAgreedShowsTheQuietPausedCard() async {
        engine.statusAnswer = .ok(chatStatus(available: false, on: false, reason: WatchTogetherChatReasons.notInPlan))
        let chat = await ready(agreed: true)
        XCTAssertEqual(chat.state.surface, .paused)
    }

    func testAnEngineThatCannotBeReachedLeavesChatOutAndPlaybackAlone() async {
        engine.statusAnswer = .down("down")
        let chat = chat()
        chat.follow(TogetherIDs.session)
        await eventually { self.engine.count("status") == 1 }
        XCTAssertEqual(chat.state.surface, .nothing)
    }

    func testChatOffersItselfWhenTheEngineSaysItCanButIsNotYetOnForTheSession() async {
        engine.statusAnswer = .ok(chatStatus(available: true, on: false, reason: WatchTogetherChatReasons.off))
        let chat = await ready()
        XCTAssertEqual(chat.state.surface, .chat)
        XCTAssertFalse(chat.state.isOn)
        chat.openPanel()
        XCTAssertNil(sockets.last, "an off session has no room to join")
    }

    // MARK: The first-use card

    func testTheCardComesFromTheEngineAndAgreeingIsKeptThereForThisProfile() async {
        let chat = await ready(agreed: false)
        XCTAssertEqual(chat.state.card?.title, "Before you chat")
        XCTAssertFalse(chat.state.agreed)
        chat.openPanel()
        XCTAssertNil(sockets.last, "no seat is taken before the person has agreed")
        await chat.acceptCard()
        XCTAssertEqual(engine.agreedSet, [true])
        XCTAssertTrue(chat.state.agreed)
        await eventually { self.sockets.last != nil }
    }

    func testDecliningTheCardOnlyClosesThePanelAndKeepsNoAnswer() async {
        let chat = await ready(agreed: false)
        chat.openPanel()
        chat.closePanel()
        XCTAssertTrue(engine.agreedSet.isEmpty)
        XCTAssertNil(sockets.last)
    }

    func testAProfileThatAlreadyAgreedOnAnotherDeviceIsNotAskedAgain() async {
        let chat = await ready(agreed: true)
        XCTAssertTrue(chat.state.agreed)
        chat.openPanel()
        await eventually { self.sockets.last != nil }
        XCTAssertEqual(engine.count("setCardAgreed"), 0)
    }

    // MARK: Taking a seat

    func testOpeningThePanelTakesASeatAndTheFirstFrameIsTheTicketAndThePass() async throws {
        let chat = await ready()
        let socket = await joined(chat)
        XCTAssertEqual(socket.address.absoluteString, "wss://social.example/v1/rooms")
        let first = try XCTUnwrap(socket.sent.first)
        XCTAssertEqual(first, #"{"pass":"pass-1","t":"join","ticket":"ticket-1"}"#)
        XCTAssertEqual(chat.state.heading, "Faruqi Library")
        XCTAssertEqual(chat.state.peopleHere, 2)
    }

    func testAlateJoinerSeesAnEmptyRoomAndMessagesAreDrawnAsPlainTextUnderTheirOwnNames() async {
        let chat = await ready()
        let socket = await joined(chat)
        XCTAssertTrue(chat.state.visibleRows.isEmpty)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"<b>hi</b> https://example.com","at":"x"}"#)
        await eventually { chat.state.rows.count == 1 }
        XCTAssertEqual(chat.state.rows[0].name, "Maya")
        XCTAssertEqual(chat.state.rows[0].text, "<b>hi</b> https://example.com")
        XCTAssertFalse(chat.state.rows[0].own)
    }

    func testAMessageWhileThePanelIsClosedLightsTheUnreadDotUntilItOpens() async {
        let chat = await ready()
        let socket = await joined(chat)
        chat.closePanel()
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"hi"}"#)
        await eventually { chat.state.unread }
        chat.openPanel()
        XCTAssertFalse(chat.state.unread)
    }

    func testSayingSendsOneFramePerSecondAtMostAndNeverMoreThan500Characters() async {
        let chat = await ready()
        let socket = await joined(chat)
        XCTAssertEqual(chat.say("hello"), .sent)
        clock += 500
        XCTAssertEqual(chat.say("again"), .slowDown)
        clock += 600
        XCTAssertEqual(chat.say(String(repeating: "a", count: 501)), .tooLong)
        XCTAssertEqual(chat.state.note, "A message can be up to 500 characters.")
        XCTAssertEqual(chat.say("  "), .empty)
        await eventually { socket.sent.contains(#"{"t":"say","text":"hello"}"#) }
        XCTAssertFalse(socket.sent.contains(#"{"t":"say","text":"again"}"#))
    }

    func testReactionsAreLimitedAndOnlyTheFourKnownOnesGo() async {
        let chat = await ready()
        let socket = await joined(chat)
        XCTAssertTrue(chat.react("laugh"))
        XCTAssertFalse(chat.react("laugh"), "five a second at most")
        clock += 250
        XCTAssertFalse(chat.react("angry"))
        XCTAssertTrue(chat.react("sad"))
        await eventually { socket.sent.contains(#"{"r":"sad","t":"react"}"#) }
    }

    func testOthersReactionsAndPresenceAreDrawnAsQuietLines() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"reacted","seat":"seat-maya","r":"laugh"}"#)
        socket.say(#"{"t":"here","seat":"seat-jo","name":"Jo"}"#)
        socket.say(#"{"t":"left","seat":"seat-jo"}"#)
        await eventually { chat.state.rows.count == 3 }
        XCTAssertEqual(chat.state.rows.map(\.text), ["Maya reacted: Laugh", "Jo joined", "Jo left"])
        XCTAssertEqual(chat.state.peopleHere, 2)
    }

    // MARK: Mute, block, report

    func testMutingHidesThatSeatsMessagesNowAndLaterAndTellsTheRoomOnly() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"one"}"#)
        await eventually { chat.state.rows.count == 1 }
        chat.openMenu(messageID: "m1", seat: "seat-maya", name: "Maya")
        chat.setMuted("seat-maya", true)
        XCTAssertTrue(chat.state.visibleRows.isEmpty)
        XCTAssertNil(chat.state.menu)
        socket.say(#"{"t":"said","id":"m2","seat":"seat-maya","name":"Maya","text":"two"}"#)
        socket.say(#"{"t":"said","id":"m3","seat":"seat-jo","name":"Jo","text":"three"}"#)
        await eventually { chat.state.visibleRows.count == 1 }
        XCTAssertEqual(chat.state.visibleRows[0].text, "three")
        await eventually { socket.sent.contains(#"{"t":"mute","who":"seat-maya"}"#) }
        chat.setMuted("seat-maya", false)
        XCTAssertEqual(chat.state.visibleRows.map(\.text), ["one", "three"])
    }

    func testBlockingSendsTheBlockAndAMutedSeatStaysHiddenWhileBlocked() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"one"}"#)
        await eventually { chat.state.rows.count == 1 }
        chat.setMuted("seat-maya", true)
        chat.setBlocked("seat-maya", true)
        chat.setMuted("seat-maya", false)
        XCTAssertTrue(chat.state.visibleRows.isEmpty, "unmuting does not undo a block")
        await eventually { socket.sent.contains(#"{"t":"block","who":"seat-maya"}"#) }
        chat.setBlocked("seat-maya", false)
        XCTAssertEqual(chat.state.visibleRows.count, 1)
    }

    func testAReportNamesTheMessageAndTheRoomsOkTellsThePerson() async throws {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"one"}"#)
        await eventually { chat.state.rows.count == 1 }
        chat.openMenu(messageID: "m1", seat: "seat-maya", name: "Maya")
        chat.beginReport()
        XCTAssertTrue(chat.state.reportingOpen)
        XCTAssertFalse(chat.report(reason: "rude", note: ""))
        XCTAssertTrue(chat.report(reason: "illegal_content", note: "why"))
        await eventually { socket.sent.contains { $0.contains(#""t":"report""#) } }
        let frame = try XCTUnwrap(socket.sent.first { $0.contains(#""t":"report""#) })
        XCTAssertTrue(frame.contains(#""messageId":"m1""#))
        XCTAssertTrue(frame.contains(#""note":"why""#))
        socket.say(#"{"t":"ok","for":"report"}"#)
        await eventually { chat.state.note == "Report sent." }
        XCTAssertNil(chat.state.menu)
    }

    // MARK: A television reads and reacts, never writes

    func testATelevisionCannotWriteMuteBlockOrReportButCanReact() async {
        let chat = await ready(canWrite: false)
        let socket = await joined(chat)
        XCTAssertEqual(chat.say("hello"), .offline)
        chat.openMenu(messageID: "m1", seat: "seat-maya", name: "Maya")
        XCTAssertNil(chat.state.menu)
        chat.setMuted("seat-maya", true)
        chat.setBlocked("seat-maya", true)
        XCTAssertFalse(chat.report(reason: "illegal_content", note: ""))
        XCTAssertTrue(chat.react("heart"))
        await eventually { socket.sent.contains(#"{"r":"heart","t":"react"}"#) }
        XCTAssertFalse(socket.sent.contains { $0.contains("mute") || $0.contains("block") || $0.contains("report") || $0.contains("say") })
    }

    // MARK: Refusals, retries and endings

    func testABusyChatServiceIsAskedAgainWithANewTicketThenGivenUp() async {
        engine.seatAnswers = [.refused(code: WatchTogetherChatErrors.unavailable, message: "")]
        let chat = await ready()
        chat.openPanel()
        await eventually { chat.state.phase == .stopped }
        XCTAssertEqual(engine.count("seat"), 4, "the first ask and three retries")
        XCTAssertEqual(chat.state.note, "Chat is unavailable")
        XCTAssertTrue(chat.state.canRetry)
        XCTAssertNil(sockets.last)
    }

    func testAnUnavailableAnswerFromTheRoomIsRetriedOnlyWhenItIsTryLater() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"unavailable","reason":"full"}"#)
        await eventually { chat.state.phase == .stopped }
        XCTAssertEqual(chat.state.note, "A chat room has 25 seats, and all of them are taken.")
        XCTAssertFalse(chat.state.canRetry)
        XCTAssertEqual(engine.count("seat"), 1)
    }

    func testAConnectionThatDropsAsksForANewSeatAndGoesBackIn() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.drop()
        await eventually { self.sockets.sockets.count == 2 }
        XCTAssertEqual(engine.count("seat"), 2)
    }

    func testBeingRemovedOrTheRoomClosingEndsTheChatWithAQuietNoteAndEmptiesTheList() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"one"}"#)
        await eventually { chat.state.rows.count == 1 }
        socket.say(#"{"t":"removed"}"#)
        await eventually { chat.state.phase == .stopped }
        XCTAssertEqual(chat.state.note, "You were removed from chat.")
        XCTAssertFalse(chat.state.canRetry)
    }

    func testARefusedSeatForNotBeingSignedInSaysNothingAndReadsTheStatusAgain() async {
        engine.seatAnswers = [.refused(code: WatchTogetherChatErrors.hidden, message: "Chat is not available.")]
        let chat = await ready()
        chat.openPanel()
        await eventually { chat.state.phase == .stopped }
        XCTAssertNil(chat.state.note)
        await eventually { self.engine.count("status") >= 2 }
    }

    func testTurningChatOffLeavesTheRoomAndEmptiesTheList() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"one"}"#)
        await eventually { chat.state.rows.count == 1 }
        await chat.setChat(false)
        XCTAssertFalse(chat.state.isOn)
        XCTAssertEqual(chat.state.phase, .idle)
        XCTAssertTrue(chat.state.rows.isEmpty)
        await eventually { socket.closed }
        XCTAssertTrue(socket.sent.contains(ChatFrames.leave))
    }

    func testAnotherMemberTurningChatOffIsFollowedOnTheNextLook() async {
        let chat = await ready()
        _ = await joined(chat)
        engine.statusAnswer = .ok(chatStatus(available: true, on: false, reason: WatchTogetherChatReasons.off))
        await chat.refresh()
        XCTAssertEqual(chat.state.phase, .idle)
        XCTAssertFalse(chat.state.started)
    }

    func testLeavingTheRoomDropsEveryMessageAndNameAndTheConnection() async {
        let chat = await ready()
        let socket = await joined(chat)
        socket.say(#"{"t":"said","id":"m1","seat":"seat-maya","name":"Maya","text":"one"}"#)
        await eventually { chat.state.rows.count == 1 }
        chat.follow(nil)
        XCTAssertTrue(chat.state.rows.isEmpty)
        XCTAssertNil(chat.state.status)
        XCTAssertEqual(chat.state.surface, .nothing)
        await eventually { socket.closed }
    }

    // MARK: The 6-hour pass and the device sign-in code

    func testAPassThatEndedMidFilmShowsOneQuietLineAndTheFilmIsLeftAlone() async {
        let chat = await ready()
        _ = await joined(chat)
        XCTAssertFalse(chat.state.passEnded)
        pass.end()
        await chat.refresh()
        XCTAssertTrue(chat.state.passEnded)
        XCTAssertEqual(chat.state.phase, .joined, "the room is not dropped and playback is never touched")
    }

    func testAPersonWhoNeverHeldAPassIsNotToldTheirPassEnded() async {
        pass.pass = nil
        pass.hadPass = false
        let chat = await ready()
        await chat.refresh()
        XCTAssertFalse(chat.state.passEnded)
    }

    func testWithNoPassAnAppSignedInWithTuvimaIDShowsTheDeviceCodeThenJoinsWhenApproved() async throws {
        pass.pass = nil
        pass.begin = .code(ChatDeviceCode(deviceCode: "dc", userCode: "KQ7M-4TXD", verificationURI: "https://id.example/link"))
        pass.outcome = .approved
        let chat = await ready()
        chat.openPanel()
        await eventually { self.sockets.last != nil }
        XCTAssertEqual(pass.signIns, 1)
        XCTAssertNil(chat.state.signIn, "the code is gone once it is approved")
        let first = try XCTUnwrap(sockets.last?.sent.first)
        XCTAssertTrue(first.contains("pass-approved"))
        XCTAssertEqual(engine.count("seat"), 1, "the seat is asked for only after the pass, so its two minutes are not used up waiting")
    }

    func testACancelledSignInTakesNoSeat() async {
        pass.pass = nil
        pass.begin = .code(ChatDeviceCode(deviceCode: "dc", userCode: "KQ7M-4TXD", verificationURI: "https://id.example/link"))
        pass.outcome = .cancelled
        let chat = await ready()
        chat.openPanel()
        await eventually { self.pass.signIns == 1 }
        XCTAssertNil(sockets.last)
    }

    func testADeniedOrExpiredCodeSaysChatIsUnavailableAndOffersTryAgain() async {
        pass.pass = nil
        pass.begin = .code(ChatDeviceCode(deviceCode: "dc", userCode: "KQ7M-4TXD", verificationURI: "https://id.example/link"))
        pass.outcome = .denied
        let chat = await ready()
        chat.openPanel()
        await eventually { chat.state.phase == .stopped }
        XCTAssertEqual(chat.state.note, "Chat is unavailable")
        XCTAssertTrue(chat.state.canRetry)
        XCTAssertNil(sockets.last)
    }

    func testWithNowhereToSignInChatIsUnavailableAndNothingElseIsSaid() async {
        pass.pass = nil
        pass.begin = .unavailable
        let chat = await ready()
        chat.openPanel()
        await eventually { chat.state.phase == .stopped }
        XCTAssertEqual(chat.state.note, "Chat is unavailable")
        XCTAssertEqual(engine.count("seat"), 0)
    }

    func testResettingForgetsThePassAndTheRoom() async {
        let chat = await ready()
        _ = await joined(chat)
        chat.reset()
        XCTAssertTrue(pass.forgot)
        XCTAssertEqual(chat.state.surface, .nothing)
    }

    func testTheAddressOfTuvimaIDInTheStatusIsHandedToTheSignInAndTheLatestOneIsKept() async {
        let expected = TuvimaIDChatConfiguration(idBase: URL(string: "https://id.example/")!, clientID: "library-app")
        engine.statusAnswer = .ok(chatStatus(tuvimaIDAddress: "https://id.example/", tuvimaIDClientID: "library-app"))
        let chat = await ready()
        XCTAssertEqual(pass.learned, expected)
        // A later status that leaves it out keeps the last one that gave it.
        engine.statusAnswer = .ok(chatStatus())
        await chat.refresh()
        XCTAssertEqual(pass.learned, expected)
    }

    func testAStatusWithoutTheAddressLeavesTheSignInWithNone() async {
        _ = await ready()
        XCTAssertNil(pass.learned)
    }
}
