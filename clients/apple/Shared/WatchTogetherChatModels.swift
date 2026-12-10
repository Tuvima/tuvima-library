import Foundation

// Watch Together chat on the Apple apps (spec watch-together-v5, WP9 for iPhone and iPad, WP10 for Apple TV): the wire shapes of the
// Engine's chat routes (MediaEngine.Contracts.WatchTogether.WatchTogetherChatContracts), the answer protocol, and every sentence the
// chat shows, in the Dashboard's own words (`WatchTogetherChatWording.cs`). Chat text never goes through the Library's Engine: the
// Engine only says whether chat is on, keeps the first-use card's answer and signs a seat ticket; the words go straight to Tuvima Social
// (see `WatchTogetherChatProtocol.swift`). Nothing here guesses at a missing field: an absent value becomes nil or the Engine's default.

/// Why chat is not usable by the caller right now (the status's `reason`). Nil when it is on and usable.
public enum WatchTogetherChatReasons {
    public static let notInPlan = "not_in_plan"
    public static let unavailable = "unavailable"
    /// The caller is not signed in with Tuvima ID: draw no chat control, card or sentence at all (spec v5 D36).
    public static let hidden = "hidden"
    public static let off = "off"
}

/// The `code` of a refused chat action.
public enum WatchTogetherChatErrors {
    public static let notInPlan = "chat_not_in_plan"
    /// Tuvima Social could not be asked or is busy (HTTP 503).
    public static let unavailable = "chat_unavailable"
    public static let roomLimit = "chat_room_limit"
    /// Not signed in with Tuvima ID (HTTP 403). No screen words this.
    public static let hidden = "chat_hidden"
    public static let chatOff = "chat_off"
}

private extension KeyedDecodingContainer {
    func text(_ key: Key) -> String? { try? decodeIfPresent(String.self, forKey: key) }
    func flag(_ key: Key) -> Bool { (try? decodeIfPresent(Bool.self, forKey: key)) ?? false }
    func count(_ key: Key) -> Int? { try? decodeIfPresent(Int.self, forKey: key) }
}

/// The fixed caps Tuvima Social holds every server to, shown as quiet notes.
public struct WatchTogetherChatCaps: Decodable, Equatable, Sendable {
    public let people: Int
    public let chars: Int
    public let rooms: Int

    public init(people: Int = 25, chars: Int = 500, rooms: Int = 3) {
        self.people = people
        self.chars = chars
        self.rooms = rooms
    }

    private enum CodingKeys: String, CodingKey { case people, chars, rooms }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        people = values.count(.people) ?? 25
        chars = values.count(.chars) ?? 500
        rooms = values.count(.rooms) ?? 3
    }
}

/// `GET /sessions/{id}/chat`: whether chat can be offered in this room, whether it is on, and why not.
public struct WatchTogetherChatStatus: Decodable, Equatable, Sendable {
    public let sessionID: UUID?
    public let available: Bool
    public let on: Bool
    /// One of `WatchTogetherChatReasons`; nil when the caller can chat.
    public let reason: String?
    /// The server's own name as the owner set it on Tuvima ID.
    public let heading: String?
    public let caps: WatchTogetherChatCaps
    /// Where Tuvima ID is (an https address), so the app can show its own sign-in code (spec watch-together-v5 D38). Nil when the Engine does not say.
    public let tuvimaIDAddress: String?
    /// Which app the sign-in code is for. Nil when the Engine does not say.
    public let tuvimaIDClientID: String?

    /// The address and app together, for the device sign-in; nil unless the Engine gave both and the address is an https address.
    public var tuvimaIDConfiguration: TuvimaIDChatConfiguration? {
        guard let tuvimaIDAddress, let tuvimaIDClientID, !tuvimaIDClientID.isEmpty,
              var parts = URLComponents(string: tuvimaIDAddress), parts.scheme?.lowercased() == "https", parts.host?.isEmpty == false
        else { return nil }
        if !parts.path.hasSuffix("/") { parts.path += "/" }
        return parts.url.map { TuvimaIDChatConfiguration(idBase: $0, clientID: tuvimaIDClientID) }
    }

    public init(
        sessionID: UUID? = nil, available: Bool, on: Bool = false, reason: String? = nil, heading: String? = nil,
        caps: WatchTogetherChatCaps = WatchTogetherChatCaps(), tuvimaIDAddress: String? = nil, tuvimaIDClientID: String? = nil
    ) {
        self.sessionID = sessionID
        self.available = available
        self.on = on
        self.reason = reason
        self.heading = heading
        self.caps = caps
        self.tuvimaIDAddress = tuvimaIDAddress
        self.tuvimaIDClientID = tuvimaIDClientID
    }

    private enum CodingKeys: String, CodingKey {
        case sessionID = "sessionId"
        case available, on, reason, heading, caps
        case tuvimaIDAddress = "tuvimaIdAddress"
        case tuvimaIDClientID = "tuvimaIdClientId"
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        sessionID = WatchTogetherIDs.real(values.text(.sessionID))
        available = values.flag(.available)
        on = values.flag(.on)
        reason = values.text(.reason)
        heading = values.text(.heading)
        caps = (try? values.decodeIfPresent(WatchTogetherChatCaps.self, forKey: .caps)) ?? WatchTogetherChatCaps()
        tuvimaIDAddress = values.text(.tuvimaIDAddress)
        tuvimaIDClientID = values.text(.tuvimaIDClientID)
    }
}

/// `POST /sessions/{id}/chat/seat`: the ticket (good for two minutes, works once), the room's WebSocket address and the caller's own
/// seat name. It never carries a person's Tuvima ID.
public struct WatchTogetherChatSeat: Decodable, Equatable, Sendable {
    public let ticket: String
    public let address: String
    public let heading: String
    public let seat: String
    public let caps: WatchTogetherChatCaps

    public init(ticket: String, address: String, heading: String = "", seat: String = "", caps: WatchTogetherChatCaps = WatchTogetherChatCaps()) {
        self.ticket = ticket
        self.address = address
        self.heading = heading
        self.seat = seat
        self.caps = caps
    }

    private enum CodingKeys: String, CodingKey { case ticket, address, heading, seat, caps }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        ticket = values.text(.ticket) ?? ""
        address = values.text(.address) ?? ""
        heading = values.text(.heading) ?? ""
        seat = values.text(.seat) ?? ""
        caps = (try? values.decodeIfPresent(WatchTogetherChatCaps.self, forKey: .caps)) ?? WatchTogetherChatCaps()
    }
}

/// `GET /chat/card`: the first-use card's wording (one text for every app, kept on the Engine) and whether this profile has agreed.
public struct WatchTogetherChatCard: Decodable, Equatable, Sendable {
    public let title: String
    public let points: [String]
    public let accept: String
    public let decline: String
    public let agreed: Bool

    public init(title: String, points: [String], accept: String, decline: String, agreed: Bool) {
        self.title = title
        self.points = points
        self.accept = accept
        self.decline = decline
        self.agreed = agreed
    }

    private enum CodingKeys: String, CodingKey { case title, points, accept, decline, agreed }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        title = values.text(.title) ?? ""
        points = (try? values.decodeIfPresent([String].self, forKey: .points)) ?? []
        accept = values.text(.accept) ?? ""
        decline = values.text(.decline) ?? ""
        agreed = values.flag(.agreed)
    }

    public func with(agreed: Bool) -> WatchTogetherChatCard {
        WatchTogetherChatCard(title: title, points: points, accept: accept, decline: decline, agreed: agreed)
    }
}

extension WatchTogetherCalls {
    /// Like `fromHTTP`, and a busy chat service (503, with the Engine's `chat_unavailable`) is a refusal to say quietly, not a broken Engine.
    public static func fromChatHTTP<Value>(status: Int, body: String) -> WatchTogetherCall<Value> {
        guard status == 503 else { return fromHTTP(status: status, body: body) }
        let problem = (try? JSONSerialization.jsonObject(with: Data(body.utf8))) as? [String: Any]
        let code = (problem?["code"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? WatchTogetherChatErrors.unavailable
        return .refused(code: code, message: WatchTogetherChatWording.unavailable)
    }
}

/// The five Engine calls chat makes, as a protocol so the chat can be driven (and tested) without a network.
public protocol WatchTogetherChatServing: Sendable {
    func status(_ session: UUID) async -> WatchTogetherCall<WatchTogetherChatStatus>
    /// Any member turns chat on or off for the session. Off closes the room on the chat service; playback is untouched.
    func setChat(_ session: UUID, on: Bool) async -> WatchTogetherCall<WatchTogetherChatStatus>
    /// A fresh seat ticket for the caller's own profile. Ask again for every reconnect.
    func seat(_ session: UUID) async -> WatchTogetherCall<WatchTogetherChatSeat>
    func card() async -> WatchTogetherCall<WatchTogetherChatCard>
    /// True when the person chose Chat on the card; false asks to see it again.
    func setCardAgreed(_ agreed: Bool) async -> WatchTogetherCall<WatchTogetherChatCard>
}

// MARK: Wording

/// A code the room understands and the plain word on its button (a reaction, a report reason).
public struct ChatChoice: Identifiable, Equatable, Sendable {
    public let code: String
    public let label: String
    public var id: String { code }

    public init(_ code: String, _ label: String) {
        self.code = code
        self.label = label
    }
}

/// Every sentence the chat shows, in one place and in the Dashboard's words. "Library" is the app; "Tuvima" is only the company that runs
/// chat, and "Tuvima ID" is the separate sign-in service. Wording about children is reviewed with the company's lawyer before beta: the
/// first-use card's text is read from the Engine (spec v5 D34) and is not repeated here.
public enum WatchTogetherChatWording {
    public static let offerLine = "Chat in Watch Together rooms through Tuvima"
    public static let chatLabel = "Chat"
    public static let unreadLabel = "New messages"
    public static let closeLabel = "Close chat"
    public static let lapseTitle = "Chat is paused"
    public static let lapseBody = "The plan that covers chat has ended. Watching together carries on as before."
    public static let unavailable = "Chat is unavailable"
    /// The one quiet line when the 6-hour chat pass ends mid-film (spec v5 D37). Shown only where chat is shown.
    public static let passEnded = "Sign in again to keep chatting"
    public static let connecting = "Joining the chat"
    public static let tryAgain = "Try again"
    public static let dismissNote = "Close note"
    public static let chatSwitchLabel = "Chat for this session"
    public static let chatOffNote = "Chat is off for this session."
    public static let empty = "No messages yet. Messages are not kept for people who join later."
    public static let composerLabel = "Write a message"
    public static let sendLabel = "Send"
    public static let messageOptions = "Message options"
    public static let muteLabel = "Mute"
    public static let unmuteLabel = "Unmute"
    public static let blockLabel = "Block"
    public static let unblockLabel = "Unblock"
    public static let reportLabel = "Report"
    public static let cancelLabel = "Cancel"
    public static let reportTitle = "Report this message"
    public static let reportNoteLabel = "Add a note (optional)"
    public static let reportSend = "Send report"
    public static let reportSent = "Report sent."
    public static let removed = "You were removed from chat."
    public static let closed = "The chat room has closed."
    public static let reactionsLabel = "Reactions"
    public static let typingSuffix = "is typing"
    public static let joinedSuffix = "joined"
    public static let leftSuffix = "left"
    public static let reactedPrefix = "reacted:"

    /// A television cannot type: it reads the room and reacts, and says where to write (spec v5 section 5).
    public static let chatOnPhone = "Chat on your phone"

    /// The device sign-in (spec v5 D38): a large code approved at Tuvima ID. These two lines are not in the Dashboard (it signs in through the
    /// server), so they are new wording to review.
    public static let signInCodeLine = "Approve this code at Tuvima ID to chat"
    public static func signInAddressLine(_ address: String) -> String { "Open \(address) on your phone or computer" }

    /// The four reactions, in order: the Social code and the word on the button.
    public static let reactions: [ChatChoice] = [
        ChatChoice("laugh", "Laugh"), ChatChoice("wow", "Wow"), ChatChoice("heart", "Heart"), ChatChoice("sad", "Sad"),
    ]

    /// The four report reasons, in order: the Social code and the plain sentence.
    public static let reportReasons: [ChatChoice] = [
        ChatChoice("threat_of_violence", "A threat of violence"),
        ChatChoice("danger_to_someone", "Someone may be in danger"),
        ChatChoice("illegal_content", "Illegal content"),
        ChatChoice("child_safety", "A child may not be safe"),
    ]

    public static func reactionLabel(_ code: String) -> String? { reactions.first { $0.code == code }?.label }

    public static func roomsNote(_ rooms: Int) -> String { "This server can have \(rooms) chat rooms open at once, and they are all in use." }
    public static func seatsNote(_ seats: Int) -> String { "A chat room has \(seats) seats, and all of them are taken." }
    public static func charsNote(_ chars: Int) -> String { "A message can be up to \(chars) characters." }

    /// The quiet note for a refusal on the live connection (`unavailable` with a reason).
    public static func noteForUnavailable(_ reason: String?, caps: WatchTogetherChatCaps) -> String {
        switch reason {
        case "server_off": "Chat is not switched on for this server right now."
        case "full": seatsNote(caps.people)
        case "not_allowed": "Chat is not open to you in this room."
        default: unavailable
        }
    }

    /// The quiet note for a refused action (switch, seat); nil when the screen says it another way (nothing is said about Tuvima ID).
    public static func noteForRefusal(_ code: String?, caps: WatchTogetherChatCaps) -> String? {
        switch code {
        case WatchTogetherChatErrors.roomLimit: roomsNote(caps.rooms)
        case WatchTogetherChatErrors.hidden, WatchTogetherChatErrors.notInPlan: nil
        case WatchTogetherChatErrors.chatOff: chatOffNote
        default: unavailable
        }
    }

    /// The note for an error frame the room sent back; most are the person's own pace and say nothing.
    public static func noteForError(_ code: String?, caps: WatchTogetherChatCaps) -> String? {
        switch code {
        case "too_long": charsNote(caps.chars)
        case "report_limit": "Too many reports for now. Try again later."
        default: nil
        }
    }
}
