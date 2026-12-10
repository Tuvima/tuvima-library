import Combine
import Foundation

// The chat of the one Watch Together room this app is in (spec watch-together-v5, WP9 for iPhone and iPad, WP10 for Apple TV; the
// Dashboard's `WatchTogetherChatState` and `watch-together-chat.js` are the reference, so the apps and the browser behave the same).
//
//  - The Engine says whether chat can be offered (`GET /sessions/{id}/chat`), keeps the first-use card's wording and this profile's answer,
//    and signs a seat ticket. It never sees a word anyone writes.
//  - The words go straight to Tuvima Social over one WebSocket (`URLSessionWebSocketTask`), with the seat ticket and the chat pass in the
//    first frame. A person who is not signed in with Tuvima ID gets the status "hidden": nothing about chat is drawn, not even a sentence.
//  - Nothing is stored. The pass, the messages and the names are held in memory and dropped when the room is left. Nothing is logged.
//  - Playback is never touched. Every failure is a quiet note.

/// Where the room connection is, as the panel words it.
public enum ChatPhase: Equatable, Sendable {
    /// Nothing started: the person has not opened chat yet.
    case idle
    /// Asking for a pass or a seat, or waiting for the room to answer (also between retries).
    case connecting
    case joined
    /// Not in the room, with a quiet note saying why.
    case stopped
}

/// What a screen draws of chat, once the Engine has answered.
public enum ChatSurface: Equatable, Sendable {
    /// No button, no panel, no card, no sentence: not signed in with Tuvima ID, no plan, no answer, or chat cannot be reached.
    case nothing
    /// The plan that covered chat has lapsed after the person agreed to chat: the quiet "Chat is paused" card.
    case paused
    /// The Chat button and panel.
    case chat
}

/// The message a person opened the options of: only ids and a name, never the words.
public struct ChatMenuTarget: Equatable, Sendable {
    public let messageID: String
    public let seat: String
    public let name: String
}

public struct WatchTogetherChatState: Equatable, Sendable {
    /// What the Engine said about chat for this room; nil until it answered (or when it could not be asked).
    public var status: WatchTogetherChatStatus?
    /// The first-use card's wording and this profile's answer, read from the Engine.
    public var card: WatchTogetherChatCard?
    public var phase = ChatPhase.idle
    public var panelOpen = false
    /// The room has been started for this person at least once; the connection then stays until they leave.
    public var started = false
    /// One quiet sentence (a limit reached, "Chat is unavailable", a report sent), or nil.
    public var note: String?
    /// "Try again" makes sense (the chat service was busy or unreachable).
    public var canRetry = false
    /// The 6-hour chat pass ended (spec v5 D37): one quiet line says so. The film is never touched.
    public var passEnded = false
    /// A message came while the panel was closed.
    public var unread = false
    public var peopleHere = 0
    public var roomHeading: String?
    public var typingLine = ""
    public var menu: ChatMenuTarget?
    public var reportingOpen = false
    /// The device sign-in code to show, large, while the person has to approve one at Tuvima ID (spec v5 D38).
    public var signIn: ChatDeviceCode?
    public var rows: [ChatRow] = []
    public var mutedSeats: Set<String> = []
    public var blockedSeats: Set<String> = []

    public init() {}

    /// This profile has agreed to the first-use card.
    public var agreed: Bool { card?.agreed == true }

    public var caps: WatchTogetherChatCaps { status?.caps ?? WatchTogetherChatCaps() }

    public var isOn: Bool { status?.available == true && status?.on == true }

    public var surface: ChatSurface {
        guard let status, status.reason != WatchTogetherChatReasons.hidden else { return .nothing }
        if status.available { return .chat }
        if status.reason == WatchTogetherChatReasons.notInPlan && agreed { return .paused }
        return .nothing
    }

    /// The server's own name from the room, then from the Engine, then "Chat".
    public var heading: String {
        if let name = roomHeading, !name.isEmpty { return name }
        if let name = status?.heading, !name.isEmpty { return name }
        return WatchTogetherChatWording.chatLabel
    }

    /// The messages to draw: everything not muted or blocked.
    public var visibleRows: [ChatRow] { rows.filter { !$0.hidden } }
}

/// What `say` did.
public enum ChatSendResult: Equatable, Sendable {
    case sent
    case empty
    case tooLong
    case slowDown
    case offline
}

/// One live connection to Tuvima Social's room, as a protocol so the chat can be tested without a network.
public protocol ChatSocket: AnyObject, Sendable {
    func send(_ text: String) async throws
    func receive() async throws -> String
    func close()
}

public protocol ChatSocketOpening: Sendable {
    func open(_ address: URL) -> any ChatSocket
}

/// The real socket: `URLSessionWebSocketTask`, on an ephemeral session (no cookies, no cache). Frames are at most 4 KB.
public final class URLSessionChatSocket: ChatSocket, @unchecked Sendable {
    private let task: URLSessionWebSocketTask
    private let session: URLSession

    init(address: URL) {
        session = URLSession(configuration: .ephemeral)
        task = session.webSocketTask(with: address)
        task.maximumMessageSize = ChatLimits.frameBytes * 16
        task.resume()
    }

    public func send(_ text: String) async throws { try await task.send(.string(text)) }

    public func receive() async throws -> String {
        switch try await task.receive() {
        case .string(let text): return text
        case .data(let data): return String(decoding: data, as: UTF8.self)
        @unknown default: return ""
        }
    }

    public func close() {
        task.cancel(with: .normalClosure, reason: nil)
        session.invalidateAndCancel()
    }
}

public struct URLSessionChatSockets: ChatSocketOpening {
    public init() {}

    public func open(_ address: URL) -> any ChatSocket { URLSessionChatSocket(address: address) }
}

@MainActor
public final class WatchTogetherChat: ObservableObject {
    /// How often the Engine is asked again whether chat is on and usable while the person is in a room.
    public static let refreshEveryMs: Int64 = 10_000

    @Published public private(set) var state = WatchTogetherChatState()

    /// False on a television: it reads the room and reacts, and never writes, mutes, blocks or reports.
    public let canWrite: Bool

    private let api: any WatchTogetherChatServing
    private let passes: any ChatPassProviding
    private let sockets: any ChatSocketOpening
    private let nowMs: () -> Int64
    private let sleep: (Int64) async throws -> Void
    private let autoRefresh: Bool

    private var sessionID: UUID?
    private var followCount = 0
    private var generation = 0
    private var attempt = 0
    private var log = ChatRoomLog()
    private var names: [String: String] = [:]
    private var ownSeat: String?
    private var socket: (any ChatSocket)?
    private var lastSayMs: Int64?
    private var reactGate = ChatThrottle(intervalMs: ChatLimits.reactIntervalMs)
    private var typingGate = ChatThrottle(intervalMs: ChatLimits.typingIntervalMs)
    private var unreadTold = false
    /// The connection needs a new pass and waits for the panel to be open, so the code is only started where it can be read.
    private var waitingForPanel = false
    private var connectTask: Task<Void, Never>?
    private var receiveTask: Task<Void, Never>?
    private var retryTask: Task<Void, Never>?
    private var typingTask: Task<Void, Never>?
    private var pollTask: Task<Void, Never>?
    private var sendChain: Task<Void, Never>?
    private var cancellables: Set<AnyCancellable> = []

    /// - Parameter room: when given, chat follows it: a new room starts a new chat, leaving it ends the chat.
    public init(
        api: any WatchTogetherChatServing,
        passes: any ChatPassProviding,
        room: WatchTogetherRoom? = nil,
        canWrite: Bool = true,
        sockets: any ChatSocketOpening = URLSessionChatSockets(),
        nowMs: @escaping () -> Int64 = watchTogetherClockMs,
        sleep: @escaping (Int64) async throws -> Void = { try await Task.sleep(nanoseconds: UInt64(max(0, $0)) * 1_000_000) },
        autoRefresh: Bool = true
    ) {
        self.api = api
        self.passes = passes
        self.canWrite = canWrite
        self.sockets = sockets
        self.nowMs = nowMs
        self.sleep = sleep
        self.autoRefresh = autoRefresh
        room?.$state
            .map { $0.session?.sessionID }
            .removeDuplicates()
            .sink { [weak self] id in self?.follow(id) }
            .store(in: &cancellables)
    }

    // MARK: Following the room

    /// Chat belongs to one Watch Together room. A different room (or none) drops everything of the old one: messages, names, the connection.
    public func follow(_ id: UUID?) {
        guard id != sessionID else { return }
        teardown()
        sessionID = id
        followCount += 1
        state = WatchTogetherChatState()
        guard id != nil else { return }
        Task { await refresh() }
        startRefreshing()
    }

    /// The person signed out or switched profile: the room, the messages and the pass are let go of.
    public func reset() {
        follow(nil)
        passes.forget()
    }

    /// Keeps the latest address of Tuvima ID the Engine gave; a status without one leaves the last in place.
    private func learnTuvimaID(from status: WatchTogetherChatStatus) {
        if let configuration = status.tuvimaIDConfiguration { passes.learnTuvimaID(configuration) }
    }

    /// Asks the Engine whether chat can be offered in this room and whether this profile has agreed to the card.
    public func refresh() async {
        guard let id = sessionID else { return }
        let count = followCount
        // An answer that did not come (the Engine could not be reached, or refused) leaves chat as it was: playback is what matters.
        guard case .ok(let status) = await api.status(id), count == followCount else { return }
        update { $0.status = status }
        learnTuvimaID(from: status)
        if status.reason == WatchTogetherChatReasons.hidden {
            // Not signed in with Tuvima ID: nothing about chat is drawn, and the Engine is not asked again.
            teardownConnection()
            update {
                $0.card = nil
                $0.phase = .idle
                $0.started = false
                $0.panelOpen = false
            }
            pollTask?.cancel()
            return
        }
        if status.available || status.reason == WatchTogetherChatReasons.notInPlan, state.card == nil {
            // Only a person chat is offered to (or whose plan lapsed) has a card to read; nobody else is asked anything.
            if case .ok(let card) = await api.card(), count == followCount { update { $0.card = card } }
        }
        update { $0.passEnded = passes.hadPass && passes.heldPass() == nil && status.available }
        if state.started && !status.on {
            // Someone turned chat off for the session: the room closes here too.
            stopRoom()
        } else if status.available, status.on, state.panelOpen, state.agreed, !state.started {
            startRoom()
        }
    }

    // MARK: The panel

    public func openPanel() {
        guard state.surface == .chat else { return }
        unreadTold = false
        update {
            $0.panelOpen = true
            $0.unread = false
        }
        if state.agreed && state.isOn {
            if !state.started {
                startRoom()
            } else if waitingForPanel {
                // The room needed a new pass while nobody was looking (see `connect`): the person is here now.
                retry()
            }
        }
    }

    public func closePanel() {
        update {
            $0.panelOpen = false
            $0.menu = nil
            $0.reportingOpen = false
        }
    }

    public func togglePanel() {
        if state.panelOpen { closePanel() } else { openPanel() }
    }

    /// "Chat" on the first-use card: the answer is kept on the Engine for this profile, so no other device asks again.
    public func acceptCard() async {
        let count = followCount
        guard case .ok(let card) = await api.setCardAgreed(true), count == followCount else {
            if count == followCount { update { $0.note = WatchTogetherChatWording.unavailable } }
            return
        }
        update {
            $0.card = card.with(agreed: true)
            $0.note = nil
        }
        if state.panelOpen && state.isOn && !state.started { startRoom() }
    }

    /// Any member turns chat on or off for the session. Off closes the room on the chat service; playback is untouched.
    public func setChat(_ on: Bool) async {
        guard let id = sessionID else { return }
        let count = followCount
        let call = await api.setChat(id, on: on)
        guard count == followCount else { return }
        switch call {
        case .ok(let status):
            update {
                $0.status = status
                $0.note = nil
            }
            learnTuvimaID(from: status)
            if !status.on {
                stopRoom()
            } else if state.panelOpen && state.agreed && !state.started {
                startRoom()
            }
        case .refused(let code, _):
            update { $0.note = WatchTogetherChatWording.noteForRefusal(code, caps: $0.caps) ?? WatchTogetherChatWording.unavailable }
            if code == WatchTogetherChatErrors.notInPlan { await refresh() }
        case .down:
            update { $0.note = WatchTogetherChatWording.unavailable }
        }
    }

    public func clearNote() {
        if state.note != nil { update { $0.note = nil } }
    }

    // MARK: Writing (never on a television)

    @discardableResult
    public func say(_ text: String) -> ChatSendResult {
        guard canWrite, state.phase == .joined else { return .offline }
        switch ChatRules.checkSay(text, lastSentMs: lastSayMs, nowMs: nowMs()) {
        case .empty: return .empty
        case .slowDown: return .slowDown
        case .tooLong:
            update { $0.note = WatchTogetherChatWording.charsNote($0.caps.chars) }
            return .tooLong
        case .ok(let trimmed):
            guard let frame = ChatFrames.say(trimmed), send(frame) else { return .offline }
            lastSayMs = nowMs()
            return .sent
        }
    }

    /// The person is typing: shown to the others at most every three seconds.
    public func typing() {
        guard canWrite, typingGate.allow(nowMs: nowMs()) else { return }
        _ = send(ChatFrames.typing)
    }

    /// One of the four reactions, at most five a second.
    @discardableResult
    public func react(_ code: String) -> Bool {
        guard ChatReactions.codes.contains(code), reactGate.allow(nowMs: nowMs()), let frame = ChatFrames.react(code) else { return false }
        return send(frame)
    }

    public func openMenu(messageID: String, seat: String, name: String) {
        guard canWrite else { return }
        update {
            $0.menu = ChatMenuTarget(messageID: messageID, seat: seat, name: name)
            $0.reportingOpen = false
        }
    }

    public func closeMenu() {
        update {
            $0.menu = nil
            $0.reportingOpen = false
        }
    }

    public func beginReport() {
        if state.menu != nil { update { $0.reportingOpen = true } }
    }

    /// Hides (or shows again) one profile's messages on this connection only. Nobody is told.
    public func setMuted(_ seat: String, _ muted: Bool) {
        guard canWrite else { return }
        if muted { state.mutedSeats.insert(seat) } else { state.mutedSeats.remove(seat) }
        applyHidden(seat)
        _ = send(ChatFrames.moderation(muted ? "mute" : "unmute", seat: seat) ?? "")
        closeMenu()
    }

    /// Hides each other both ways, in every room of this server.
    public func setBlocked(_ seat: String, _ blocked: Bool) {
        guard canWrite else { return }
        if blocked { state.blockedSeats.insert(seat) } else { state.blockedSeats.remove(seat) }
        applyHidden(seat)
        _ = send(ChatFrames.moderation(blocked ? "block" : "unblock", seat: seat) ?? "")
        closeMenu()
    }

    /// Sends the report for the message whose options are open. The note is sent to the room and nowhere else.
    @discardableResult
    public func report(reason: String, note: String) -> Bool {
        guard canWrite, let menu = state.menu, let frame = ChatFrames.report(messageID: menu.messageID, reason: reason, note: note) else { return false }
        return send(frame)
    }

    /// "Try again" after a note about a busy or unreachable chat service.
    public func retry() {
        guard state.started else { return }
        attempt = 0
        waitingForPanel = false
        update {
            $0.note = nil
            $0.canRetry = false
            $0.phase = .connecting
        }
        connectTask?.cancel()
        connectTask = Task { await self.connect() }
    }

    // MARK: Starting and stopping the room

    private func startRoom() {
        attempt = 0
        update {
            $0.started = true
            $0.phase = .connecting
            $0.note = nil
            $0.canRetry = false
        }
        connectTask?.cancel()
        connectTask = Task { await self.connect() }
    }

    /// Chat was turned off for the session: the room is left on this side and the list is emptied. Playback is untouched.
    private func stopRoom() {
        teardownConnection()
        update {
            $0.phase = .idle
            $0.started = false
            $0.peopleHere = 0
            $0.signIn = nil
            $0.rows = []
            $0.typingLine = ""
        }
    }

    private func connect() async {
        guard let id = sessionID else { return }
        let count = followCount
        generation += 1
        let mine = generation
        closeSocket()
        update {
            $0.phase = .connecting
            $0.signIn = nil
        }

        // 1. The chat pass, first: a sign-in can take longer than the two minutes a seat ticket lasts.
        var held = passes.heldPass()
        if held == nil {
            guard state.panelOpen else {
                // Nobody is looking: the code is only started where it can be read. It starts when the panel is opened.
                waitingForPanel = true
                update { $0.phase = .stopped }
                return
            }
            held = await signInForPass(mine, count)
            guard mine == generation, count == followCount, held != nil else { return }
            update { $0.passEnded = false }
        }
        guard let pass = held else { return }

        // 2. The seat ticket, from the Engine.
        let call = await api.seat(id)
        guard mine == generation, count == followCount else { return }
        let seat: WatchTogetherChatSeat
        switch call {
        case .ok(let value):
            seat = value
        case .refused(let code, _):
            if code == WatchTogetherChatErrors.unavailable {
                retryOrEnd("try_later")
            } else {
                stop(note: WatchTogetherChatWording.noteForRefusal(code, caps: state.caps), canRetry: false)
                // The plan changed, someone turned chat off, or the person is not signed in with Tuvima ID: read it again so the controls follow.
                Task { await self.refresh() }
            }
            return
        case .down:
            retryOrEnd("try_later")
            return
        }
        guard let address = ChatRules.socketURL(seat.address), let join = ChatFrames.join(ticket: seat.ticket, pass: pass) else {
            stop(note: WatchTogetherChatWording.unavailable, canRetry: true)
            return
        }

        // 3. The room.
        ownSeat = seat.seat.isEmpty ? nil : seat.seat
        let opened = sockets.open(address)
        socket = opened
        receiveTask = Task { [weak self] in await self?.receiveLoop(opened, mine) }
        do {
            try await opened.send(join)
        } catch {
            // The connection could not be made; the receive loop sees the same and decides what to do.
        }
    }

    /// The device sign-in: shows a code, waits for the person to approve it at Tuvima ID, and returns the pass (nil with a note when it ends).
    private func signInForPass(_ mine: Int, _ count: Int) async -> String? {
        let begin = await passes.beginSignIn()
        guard mine == generation, count == followCount else { return nil }
        switch begin {
        case .unavailable:
            stop(note: WatchTogetherChatWording.unavailable, canRetry: true)
            return nil
        case .code(let code):
            update { $0.signIn = code }
            let outcome = await passes.waitForApproval(code)
            guard mine == generation, count == followCount else { return nil }
            update { $0.signIn = nil }
            switch outcome {
            case .approved: return passes.heldPass()
            case .cancelled: return nil
            case .denied, .expired, .unavailable:
                stop(note: WatchTogetherChatWording.unavailable, canRetry: true)
                return nil
            }
        }
    }

    private func receiveLoop(_ opened: any ChatSocket, _ mine: Int) async {
        while !Task.isCancelled {
            do {
                let text = try await opened.receive()
                guard mine == generation else { return }
                if let frame = ChatFrames.parse(text) { handle(frame) }
            } catch {
                // The connection closed: unless this room was already left or ended, ask for a new seat and try again.
                guard mine == generation, state.phase != .stopped else { return }
                retryOrEnd("try_later")
                return
            }
        }
    }

    private func handle(_ frame: ChatIncoming) {
        switch frame {
        case .joined(let seat, let heading, let here):
            attempt = 0
            if let seat { ownSeat = seat }
            names.removeAll()
            for person in here { names[person.seat] = person.name }
            update {
                $0.phase = .joined
                $0.roomHeading = heading ?? $0.roomHeading
                $0.peopleHere = names.count
                $0.note = nil
                $0.canRetry = false
                $0.signIn = nil
            }
        case .said(let id, let seat, let name, let text):
            guard !isHidden(seat) else { return }
            log.addSaid(id: id, seat: seat, name: name, text: text, own: seat == ownSeat)
            publishRows()
            if !state.panelOpen && !unreadTold {
                unreadTold = true
                update { $0.unread = true }
            }
        case .reacted(let seat, let code):
            guard !isHidden(seat), let label = WatchTogetherChatWording.reactionLabel(code) else { return }
            log.addReaction(name: names[seat] ?? "", label: label)
            publishRows()
        case .typing(let seat):
            guard seat != ownSeat, !isHidden(seat) else { return }
            showTyping(names[seat] ?? "")
        case .here(let seat, let name):
            names[seat] = name
            if seat != ownSeat && !isHidden(seat) {
                log.addNote("\(name) \(WatchTogetherChatWording.joinedSuffix)".trimmingCharacters(in: .whitespaces), seat: seat)
                publishRows()
            }
            update { $0.peopleHere = names.count }
        case .left(let seat):
            let name = names.removeValue(forKey: seat) ?? ""
            if seat != ownSeat && !isHidden(seat) && !name.isEmpty {
                log.addNote("\(name) \(WatchTogetherChatWording.leftSuffix)", seat: seat)
                publishRows()
            }
            update { $0.peopleHere = names.count }
        case .removed:
            end(note: WatchTogetherChatWording.removed)
        case .closed:
            end(note: WatchTogetherChatWording.closed)
        case .unavailable(let reason):
            retryOrEnd(reason)
        case .error(let code):
            if let note = WatchTogetherChatWording.noteForError(code, caps: state.caps) { update { $0.note = note } }
        case .ok(let kind):
            if kind == "report" {
                update {
                    $0.note = WatchTogetherChatWording.reportSent
                    $0.reportingOpen = false
                    $0.menu = nil
                }
            }
        }
    }

    /// An `unavailable` answer, or a connection that dropped: try again with a new ticket (at most three times), or say why not.
    private func retryOrEnd(_ reason: String?) {
        let decision = ChatRules.decideUnavailable(reason, attempt: attempt)
        closeSocket()
        generation += 1
        if !decision.retry {
            stop(note: WatchTogetherChatWording.noteForUnavailable(decision.kind, caps: state.caps), canRetry: decision.kind == "try_later")
            return
        }
        attempt += 1
        update { $0.phase = .connecting }
        retryTask?.cancel()
        retryTask = Task { [weak self] in
            guard let self else { return }
            do { try await self.sleep(Int64(decision.delayMs)) } catch { return }
            guard !Task.isCancelled else { return }
            await self.connect()
        }
    }

    private func stop(note: String?, canRetry: Bool) {
        update {
            $0.phase = .stopped
            $0.note = note
            $0.canRetry = canRetry
        }
    }

    /// The room removed this person or closed: the connection is over, and so is the list.
    private func end(note: String) {
        teardownConnection()
        stop(note: note, canRetry: false)
    }

    // MARK: Helpers

    private func isHidden(_ seat: String) -> Bool { state.mutedSeats.contains(seat) || state.blockedSeats.contains(seat) }

    private func applyHidden(_ seat: String) {
        log.setSeatHidden(seat, hidden: isHidden(seat))
        publishRows()
    }

    private func publishRows() { update { $0.rows = log.rows } }

    private func showTyping(_ name: String) {
        update { $0.typingLine = "\(name) \(WatchTogetherChatWording.typingSuffix)".trimmingCharacters(in: .whitespaces) }
        typingTask?.cancel()
        typingTask = Task { [weak self] in
            guard let self else { return }
            do { try await self.sleep(ChatLimits.typingShownMs) } catch { return }
            guard !Task.isCancelled else { return }
            self.update { $0.typingLine = "" }
        }
    }

    /// Sends one frame in order. False when there is no room to send it to.
    @discardableResult
    private func send(_ frame: String) -> Bool {
        guard state.phase == .joined, let socket, !frame.isEmpty else { return false }
        let previous = sendChain
        sendChain = Task {
            await previous?.value
            // A frame that cannot be sent means the connection is going; the receive loop sees it and decides what to do.
            try? await socket.send(frame)
        }
        return true
    }

    private func closeSocket(sayingGoodbye: Bool = false) {
        receiveTask?.cancel()
        receiveTask = nil
        let old = socket
        socket = nil
        guard let old else { return }
        let leave = sayingGoodbye ? ChatFrames.leave : nil
        Task {
            // Leaving politely is best effort: a connection that is already gone has nothing to hear it.
            if let leave { try? await old.send(leave) }
            old.close()
        }
    }

    /// Leaves the room politely and forgets every message and name.
    private func teardownConnection() {
        generation += 1
        connectTask?.cancel()
        retryTask?.cancel()
        typingTask?.cancel()
        closeSocket(sayingGoodbye: state.phase == .joined)
        log.clear()
        names.removeAll()
        ownSeat = nil
        lastSayMs = nil
        unreadTold = false
        waitingForPanel = false
        attempt = 0
    }

    private func teardown() {
        teardownConnection()
        pollTask?.cancel()
        pollTask = nil
    }

    private func startRefreshing() {
        guard autoRefresh else { return }
        pollTask?.cancel()
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                guard let self else { return }
                do { try await self.sleep(Self.refreshEveryMs) } catch { return }
                guard !Task.isCancelled else { return }
                await self.refresh()
            }
        }
    }

    private func update(_ change: (inout WatchTogetherChatState) -> Void) {
        var next = state
        change(&next)
        if next != state { state = next }
    }
}
