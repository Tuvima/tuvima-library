import Foundation
import XCTest
@testable import TuvimaCore

// Hand-written stand-ins for the Watch Together chat tests: the Engine's chat routes with scripted answers, a chat pass, and a room
// socket that records what the app sent and plays back what Tuvima Social would say.

func chatStatus(
    available: Bool = true, on: Bool = true, reason: String? = nil, heading: String? = "Faruqi Library",
    tuvimaIDAddress: String? = nil, tuvimaIDClientID: String? = nil
) -> WatchTogetherChatStatus {
    WatchTogetherChatStatus(
        sessionID: TogetherIDs.session, available: available, on: on, reason: reason, heading: heading,
        tuvimaIDAddress: tuvimaIDAddress, tuvimaIDClientID: tuvimaIDClientID
    )
}

func chatCard(agreed: Bool = false) -> WatchTogetherChatCard {
    WatchTogetherChatCard(
        title: "Before you chat",
        points: ["Chat goes through Tuvima, not through this Library.", "It is not end-to-end encrypted."],
        accept: "Chat", decline: "Not now", agreed: agreed
    )
}

func chatSeat(ticket: String = "ticket-1", seat: String = "seat-me") -> WatchTogetherChatSeat {
    WatchTogetherChatSeat(ticket: ticket, address: "wss://social.example/v1/rooms", heading: "Faruqi Library", seat: seat)
}

final class FakeChatEngine: WatchTogetherChatServing, @unchecked Sendable {
    var statusAnswer: WatchTogetherCall<WatchTogetherChatStatus> = .ok(chatStatus())
    var cardAnswer: WatchTogetherCall<WatchTogetherChatCard> = .ok(chatCard())
    /// The answers `seat` gives, one per call; the last one repeats.
    var seatAnswers: [WatchTogetherCall<WatchTogetherChatSeat>] = [.ok(chatSeat())]
    var setChatRefusal: (code: String, message: String)?
    private(set) var calls: [String] = []
    private(set) var agreedSet: [Bool] = []
    private var seatCalls = 0

    func count(_ call: String) -> Int { calls.filter { $0 == call }.count }

    func status(_ session: UUID) async -> WatchTogetherCall<WatchTogetherChatStatus> {
        calls.append("status")
        return statusAnswer
    }

    func setChat(_ session: UUID, on: Bool) async -> WatchTogetherCall<WatchTogetherChatStatus> {
        calls.append("setChat")
        if let refusal = setChatRefusal { return .refused(code: refusal.code, message: refusal.message) }
        if case .ok(let current) = statusAnswer {
            statusAnswer = .ok(WatchTogetherChatStatus(sessionID: current.sessionID, available: current.available, on: on, reason: on ? nil : "off", heading: current.heading))
        }
        return statusAnswer
    }

    func seat(_ session: UUID) async -> WatchTogetherCall<WatchTogetherChatSeat> {
        calls.append("seat")
        let answer = seatAnswers[min(seatCalls, seatAnswers.count - 1)]
        seatCalls += 1
        return answer
    }

    func card() async -> WatchTogetherCall<WatchTogetherChatCard> {
        calls.append("card")
        return cardAnswer
    }

    func setCardAgreed(_ agreed: Bool) async -> WatchTogetherCall<WatchTogetherChatCard> {
        calls.append("setCardAgreed")
        agreedSet.append(agreed)
        if case .ok(let card) = cardAnswer { cardAnswer = .ok(card.with(agreed: agreed)) }
        return cardAnswer
    }
}

@MainActor
final class FakeChatPass: ChatPassProviding {
    var pass: String?
    var hadPass = false
    var begin: ChatSignInBegin = .unavailable
    var outcome: ChatSignInOutcome = .approved
    /// The pass handed over when the code is approved.
    var approvedPass = "pass-approved"
    private(set) var signIns = 0
    private(set) var forgot = false
    /// The latest address of Tuvima ID the chat handed over.
    private(set) var learned: TuvimaIDChatConfiguration?

    init(pass: String? = nil) {
        self.pass = pass
        hadPass = pass != nil
    }

    func heldPass() -> String? { pass }

    func beginSignIn() async -> ChatSignInBegin {
        signIns += 1
        return begin
    }

    func waitForApproval(_ code: ChatDeviceCode) async -> ChatSignInOutcome {
        if outcome == .approved {
            pass = approvedPass
            hadPass = true
        }
        return outcome
    }

    func forget() {
        pass = nil
        hadPass = false
        forgot = true
    }

    func learnTuvimaID(_ configuration: TuvimaIDChatConfiguration) { learned = configuration }

    /// The 6 hours are over: a pass was held and is gone.
    func end() { pass = nil }
}

final class FakeChatSocket: ChatSocket, @unchecked Sendable {
    private let lock = NSLock()
    private var outgoing: [String] = []
    private var incoming: [String] = []
    private var waiter: CheckedContinuation<String, Error>?
    private var isClosed = false
    let address: URL

    init(address: URL) { self.address = address }

    var sent: [String] { lock.lock(); defer { lock.unlock() }; return outgoing }
    var closed: Bool { lock.lock(); defer { lock.unlock() }; return isClosed }

    func send(_ text: String) async throws {
        lock.lock()
        outgoing.append(text)
        lock.unlock()
    }

    func receive() async throws -> String {
        try await withCheckedThrowingContinuation { continuation in
            lock.lock()
            if !incoming.isEmpty {
                let text = incoming.removeFirst()
                lock.unlock()
                continuation.resume(returning: text)
            } else if isClosed {
                lock.unlock()
                continuation.resume(throwing: CancellationError())
            } else {
                waiter = continuation
                lock.unlock()
            }
        }
    }

    /// What Tuvima Social says next.
    func say(_ text: String) {
        lock.lock()
        if let waiting = waiter {
            waiter = nil
            lock.unlock()
            waiting.resume(returning: text)
        } else {
            incoming.append(text)
            lock.unlock()
        }
    }

    /// The network drops the connection from the far side.
    func drop() {
        lock.lock()
        let waiting = waiter
        waiter = nil
        lock.unlock()
        waiting?.resume(throwing: URLError(.networkConnectionLost))
    }

    func close() {
        lock.lock()
        isClosed = true
        let waiting = waiter
        waiter = nil
        lock.unlock()
        waiting?.resume(throwing: CancellationError())
    }
}

final class FakeChatSockets: ChatSocketOpening, @unchecked Sendable {
    private let lock = NSLock()
    private var opened: [FakeChatSocket] = []

    var sockets: [FakeChatSocket] { lock.lock(); defer { lock.unlock() }; return opened }
    var last: FakeChatSocket? { sockets.last }

    func open(_ address: URL) -> any ChatSocket {
        let socket = FakeChatSocket(address: address)
        lock.lock()
        opened.append(socket)
        lock.unlock()
        return socket
    }
}

/// Waits (by yielding) until `condition` holds, so a test does not depend on how fast the chat's own tasks run.
@MainActor
func eventually(_ condition: @MainActor () -> Bool, file: StaticString = #filePath, line: UInt = #line) async {
    for _ in 0..<400 {
        if condition() { return }
        try? await Task.sleep(nanoseconds: 2_000_000)
    }
    XCTFail("The condition never held.", file: file, line: line)
}
