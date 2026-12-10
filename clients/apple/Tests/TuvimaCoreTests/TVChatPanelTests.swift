import XCTest
@testable import TuvimaCore

/// The Apple TV's chat panel as data (spec watch-together-v5, WP10): read only, reactions on the remote, the code large, and nothing at all
/// where chat is not offered.
final class TVChatPanelTests: XCTestCase {
    private func state(
        status: WatchTogetherChatStatus? = chatStatus(), agreed: Bool = true, phase: ChatPhase = .joined,
        rows: [ChatRow] = [], configure: (inout WatchTogetherChatState) -> Void = { _ in }
    ) -> WatchTogetherChatState {
        var value = WatchTogetherChatState()
        value.status = status
        value.card = chatCard(agreed: agreed)
        value.phase = phase
        value.rows = rows
        configure(&value)
        return value
    }

    private func said(_ name: String, _ text: String, _ index: Int = 0) -> ChatRow {
        ChatRow(id: "m\(index)", kind: .said, seat: "s\(index)", name: name, text: text, own: false, hidden: false, messageID: "m\(index)")
    }

    func testTheChatToolSitsBeforeLeaveAndOnlyInARoomWhereChatIsOffered() {
        let withChat = TVPlayerLogic.tools(kind: .film, hasEpisodes: false, canBookmark: false, hasChapters: false, inRoom: true, chat: true)
        XCTAssertEqual(withChat.map(\.key).suffix(2), ["chat", TVPlayerLogic.leaveTogetherTool])
        let without = TVPlayerLogic.tools(kind: .film, hasEpisodes: false, canBookmark: false, hasChapters: false, inRoom: true, chat: false)
        XCTAssertFalse(without.map(\.key).contains("chat"))
        let alone = TVPlayerLogic.tools(kind: .film, hasEpisodes: false, canBookmark: false, hasChapters: false, inRoom: false, chat: true)
        XCTAssertFalse(alone.map(\.key).contains("chat"))
        XCTAssertEqual(TVPanelID.of(tool: "chat"), .chat)
        XCTAssertEqual(TVPanelID.chat.tool, "chat")
    }

    func testBeforeAgreeingThePanelShowsTheEnginesCardWithChatAndNotNow() {
        let panel = TVPanels.chat(state(agreed: false, phase: .idle))
        XCTAssertEqual(panel.body.first, .label("Before you chat"))
        XCTAssertTrue(panel.body.contains(.note("It is not end-to-end encrypted.")))
        XCTAssertEqual(panel.footer.compactMap(\.focusKey), ["accept", "decline"])
        XCTAssertEqual(panel.focusKey, "accept")
    }

    func testInTheRoomThePanelListsTheLatestLinesAndFourReactionsAndSaysWhereToWrite() {
        let rows = (0..<9).map { said("Maya", "line \($0)", $0) }
        let panel = TVPanels.chat(state(rows: rows))
        let notes = panel.body.compactMap { item -> String? in if case .note(let text) = item { return text }; return nil }
        XCTAssertEqual(notes, (3..<9).map { "Maya: line \($0)" })
        XCTAssertEqual(panel.footer.compactMap(\.focusKey), ["react:laugh", "react:wow", "react:heart", "react:sad"])
        XCTAssertTrue(panel.footer.contains(.note("Chat on your phone")))
        XCTAssertEqual(panel.focusKey, "react:laugh")
        XCTAssertEqual(panel.title, "Faruqi Library")
    }

    func testAMutedOrBlockedPersonsLinesAreNotShownOnTheTelevision() {
        var hidden = said("Maya", "secret", 1)
        hidden.hidden = true
        let panel = TVPanels.chat(state(rows: [hidden, said("Jo", "visible", 2)]))
        let notes = panel.body.compactMap { item -> String? in if case .note(let text) = item { return text }; return nil }
        XCTAssertEqual(notes, ["Jo: visible"])
    }

    func testAnEmptyRoomSaysMessagesAreNotKept() {
        let panel = TVPanels.chat(state(rows: []))
        XCTAssertTrue(panel.body.contains(.note("No messages yet. Messages are not kept for people who join later.")))
    }

    func testTheDeviceCodeIsItsOwnLargeItemAndNoReactionsAreOfferedUntilJoined() {
        let code = ChatDeviceCode(deviceCode: "dc", userCode: "KQ7M-4TXD", verificationURI: "https://id.example/link")
        let panel = TVPanels.chat(state(phase: .connecting) { $0.signIn = code })
        XCTAssertTrue(panel.body.contains(.code("KQ7M-4TXD")))
        XCTAssertTrue(panel.body.contains(.label("Approve this code at Tuvima ID to chat")))
        XCTAssertNil(panel.focusable.first { $0.focusKey?.hasPrefix("react:") == true })
        XCTAssertNil(TVItem.code("X").focusKey, "a code cannot be selected")
    }

    func testTheQuietLinesAreThePassEndedLineAndANoteWithTryAgainAndClose() {
        let panel = TVPanels.chat(state(phase: .stopped) {
            $0.passEnded = true
            $0.note = "Chat is unavailable"
            $0.canRetry = true
        })
        XCTAssertTrue(panel.body.contains(.note("Sign in again to keep chatting")))
        XCTAssertTrue(panel.body.contains(.note("Chat is unavailable")))
        XCTAssertEqual(panel.footer.compactMap(\.focusKey), ["retry", "dismiss"])
    }

    func testAnOffSessionOffersTheSwitchAndSaysItIsOff() {
        let panel = TVPanels.chat(state(status: chatStatus(on: false, reason: "off"), phase: .idle))
        XCTAssertTrue(panel.body.contains(.toggle(key: "chat-switch", label: "Chat for this session", on: false)))
        XCTAssertTrue(panel.body.contains(.note("Chat is off for this session.")))
    }

    func testAPlanThatLapsedShowsThePausedCardAndAHiddenOrAbsentChatShowsNothing() {
        let paused = TVPanels.chat(state(status: chatStatus(available: false, on: false, reason: WatchTogetherChatReasons.notInPlan)))
        XCTAssertEqual(paused.body, [.label("Chat is paused"), .note(WatchTogetherChatWording.lapseBody)])
        let hidden = TVPanels.chat(state(status: chatStatus(available: false, on: false, reason: WatchTogetherChatReasons.hidden)))
        XCTAssertTrue(hidden.body.isEmpty)
        XCTAssertTrue(hidden.footer.isEmpty)
        XCTAssertTrue(TVPanels.chatStrip(state(status: chatStatus(available: false, on: false, reason: WatchTogetherChatReasons.hidden))).isEmpty)
    }

    func testTheStripOverThePictureIsTheLatestThreeLinesOnlyOnceJoined() {
        let rows = (0..<5).map { said("Maya", "line \($0)", $0) }
        XCTAssertEqual(TVPanels.chatStrip(state(rows: rows)), ["Maya: line 2", "Maya: line 3", "Maya: line 4"])
        XCTAssertTrue(TVPanels.chatStrip(state(phase: .connecting, rows: rows)).isEmpty)
        XCTAssertTrue(TVPanels.chatStrip(state(agreed: false, rows: rows)).isEmpty)
    }
}
