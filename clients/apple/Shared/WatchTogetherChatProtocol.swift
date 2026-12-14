import Foundation

// The Tuvima Social room protocol, as pure Swift (self-hosted apps contract section 14.5; the Dashboard's
// `wwwroot/js/watch-together-chat.js` is the reference client): what the app sends, what it understands from the room, the limits it
// keeps to, the retry rule and the list of messages. No network and no clock in here, so it is tested on its own.
//
// What this never does, by design: chat text never reaches the Library's Engine, nothing is stored, nothing is logged, and a message is
// shown as plain text (links are never opened). Closing the app or leaving the room drops every message.

public enum ChatLimits {
    public static let sayChars = 500
    public static let reportNoteChars = 1000
    public static let frameBytes = 4096
    public static let sayIntervalMs: Int64 = 1000
    public static let reactIntervalMs: Int64 = 200
    public static let typingIntervalMs: Int64 = 3000
    public static let typingShownMs: Int64 = 4000
    public static let maxRetries = 3
    public static let retryBaseMs = 1000
    public static let retryMaxMs = 8000
    public static let maxRows = 200
    /// A frame longer than four times the 4 KB the room accepts is not one this client understands.
    public static let maxIncomingCharacters = frameBytes * 4
}

/// A person in the room: their seat (this room only) and the name they chat under.
public struct ChatPerson: Equatable, Sendable {
    public let seat: String
    public let name: String

    public init(seat: String, name: String) {
        self.seat = seat
        self.name = name
    }
}

/// One frame from Tuvima Social that this client understands.
public enum ChatIncoming: Equatable, Sendable {
    /// You are in. `heading` is the server's own name ("Faruqi Library"); no earlier messages are ever sent.
    case joined(seat: String?, heading: String?, here: [ChatPerson])
    case said(id: String, seat: String, name: String, text: String)
    case reacted(seat: String, code: String)
    case typing(seat: String)
    case here(seat: String, name: String)
    case left(seat: String)
    case removed
    case closed
    /// `server_off`, `full`, `not_allowed` or `try_later`.
    case unavailable(reason: String)
    /// `slow_down`, `too_long`, `empty`, `bad_frame` or `report_limit`.
    case error(code: String?)
    /// A report, block, unblock, mute or unmute was done.
    case ok(for: String?)
}

public enum ChatFrames {
    // MARK: Reading

    /// One incoming text frame; nil when it is not a frame this client understands (the connection carries on).
    public static func parse(_ text: String) -> ChatIncoming? {
        guard !text.isEmpty, text.count <= ChatLimits.maxIncomingCharacters,
              let object = (try? JSONSerialization.jsonObject(with: Data(text.utf8))) as? [String: Any],
              let kind = object["t"] as? String else { return nil }
        func string(_ key: String) -> String? { object[key] as? String }
        switch kind {
        case "joined":
            let space = object["space"] as? [String: Any]
            let here = (object["here"] as? [[String: Any]] ?? []).compactMap { person -> ChatPerson? in
                guard let seat = person["seat"] as? String else { return nil }
                return ChatPerson(seat: seat, name: person["name"] as? String ?? "")
            }
            return .joined(seat: string("seat"), heading: space?["name"] as? String, here: here)
        case "said":
            guard let seat = string("seat") else { return nil }
            return .said(id: string("id") ?? "", seat: seat, name: string("name") ?? "", text: string("text") ?? "")
        case "reacted":
            guard let seat = string("seat") else { return nil }
            return .reacted(seat: seat, code: string("r") ?? "")
        case "typing":
            guard let seat = string("seat") else { return nil }
            return .typing(seat: seat)
        case "here":
            guard let seat = string("seat") else { return nil }
            return .here(seat: seat, name: string("name") ?? "")
        case "left":
            guard let seat = string("seat") else { return nil }
            return .left(seat: seat)
        case "removed": return .removed
        case "closed": return .closed
        case "unavailable": return .unavailable(reason: string("reason") ?? "try_later")
        case "error": return .error(code: string("code"))
        case "ok": return .ok(for: string("for"))
        default: return nil
        }
    }

    // MARK: Writing

    /// The text of one outgoing frame; nil when it would not fit in the 4 KB the room accepts.
    public static func encode(_ frame: [String: Any]) -> String? {
        guard let data = try? JSONSerialization.data(withJSONObject: frame, options: [.sortedKeys]),
              data.count <= ChatLimits.frameBytes else { return nil }
        return String(decoding: data, as: UTF8.self)
    }

    /// The first frame, within 10 seconds of opening: the seat ticket and the chat pass. The pass is a secret: it goes here and nowhere else.
    public static func join(ticket: String, pass: String) -> String? { encode(["t": "join", "ticket": ticket, "pass": pass]) }

    public static func say(_ text: String) -> String? { encode(["t": "say", "text": text]) }

    public static func react(_ code: String) -> String? { ChatReactions.codes.contains(code) ? encode(["t": "react", "r": code]) : nil }

    public static let typing = "{\"t\":\"typing\"}"

    public static let leave = "{\"t\":\"leave\"}"

    /// `kind` is one of `mute`, `unmute`, `block`, `unblock`.
    public static func moderation(_ kind: String, seat: String) -> String? {
        ["mute", "unmute", "block", "unblock"].contains(kind) ? encode(["t": kind, "who": seat]) : nil
    }

    /// The report frame, with the optional note cut until the whole frame fits in 4 KB; nil for a reason or message the room would refuse.
    public static func report(messageID: String, reason: String, note: String?) -> String? {
        guard !messageID.isEmpty, ChatReportReasons.codes.contains(reason) else { return nil }
        var text = String((note ?? "").trimmingCharacters(in: .whitespacesAndNewlines).prefix(ChatLimits.reportNoteChars))
        while true {
            var frame: [String: Any] = ["t": "report", "messageId": messageID, "reason": reason]
            if !text.isEmpty { frame["note"] = text }
            if let encoded = encode(frame) { return encoded }
            if text.isEmpty { return nil }
            text = String(text.prefix(Int(Double(text.count) * 0.8)))
        }
    }
}

public enum ChatReactions {
    public static let codes = ["laugh", "wow", "heart", "sad"]
}

public enum ChatReportReasons {
    public static let codes = ["threat_of_violence", "danger_to_someone", "illegal_content", "child_safety"]
}

// MARK: Rules

/// Why a message was not sent.
public enum ChatSayResult: Equatable, Sendable {
    case ok(String)
    case empty
    case tooLong
    case slowDown
}

/// What to do with an `unavailable` answer.
public struct ChatRetryDecision: Equatable, Sendable {
    public let retry: Bool
    public let delayMs: Int
    /// `try_later`, `server_off`, `full` or `not_allowed`.
    public let kind: String
}

public enum ChatRules {
    /// A say frame's text: trimmed, never empty, never over 500 characters (counted as the room counts them), never faster than one a second.
    public static func checkSay(_ text: String, lastSentMs: Int64?, nowMs: Int64) -> ChatSayResult {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { return .empty }
        if trimmed.utf16.count > ChatLimits.sayChars { return .tooLong }
        if let lastSentMs, nowMs - lastSentMs < ChatLimits.sayIntervalMs { return .slowDown }
        return .ok(trimmed)
    }

    /// How long to wait before retry number `attempt` (0 is the first retry): 1 s, 2 s, 4 s, never more than 8 s.
    public static func retryDelayMs(_ attempt: Int) -> Int {
        min(ChatLimits.retryMaxMs, ChatLimits.retryBaseMs << min(max(0, attempt), 10))
    }

    /// `try_later` fetches a new ticket and retries (at most three times); the others are quiet notes and are never retried: `server_off`,
    /// `full` and `not_allowed` do not change by asking again.
    public static func decideUnavailable(_ reason: String?, attempt: Int) -> ChatRetryDecision {
        if reason == "try_later" {
            return attempt < ChatLimits.maxRetries
                ? ChatRetryDecision(retry: true, delayMs: retryDelayMs(attempt), kind: "try_later")
                : ChatRetryDecision(retry: false, delayMs: 0, kind: "try_later")
        }
        let known = reason == "server_off" || reason == "full" || reason == "not_allowed"
        return ChatRetryDecision(retry: false, delayMs: 0, kind: known ? reason ?? "try_later" : "try_later")
    }

    /// Only a web-socket address is ever opened.
    public static func socketURL(_ address: String) -> URL? {
        let text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        let lower = text.lowercased()
        guard lower.hasPrefix("wss://") || lower.hasPrefix("ws://"), !text.contains(where: \.isWhitespace),
              let url = URL(string: text), url.host != nil else { return nil }
        return url
    }
}

/// A gate that lets one call through every `intervalMs`.
public struct ChatThrottle: Sendable {
    private let intervalMs: Int64
    private var last: Int64?

    public init(intervalMs: Int64) { self.intervalMs = intervalMs }

    public mutating func allow(nowMs: Int64) -> Bool {
        if let last, nowMs - last < intervalMs { return false }
        last = nowMs
        return true
    }
}

// MARK: The room's list

/// One line in the room's list: a message, a note ("Maya joined") or a reaction.
public struct ChatRow: Equatable, Identifiable, Sendable {
    public enum Kind: Equatable, Sendable { case said, note, reaction }

    public let id: String
    public let kind: Kind
    /// The seat it came from (empty for a reaction line, which is never hidden by mute).
    public let seat: String
    public let name: String
    public let text: String
    /// This person's own message.
    public let own: Bool
    /// Muted or blocked: drawn nowhere.
    public var hidden: Bool
    /// The room's own id for a message (what a report names); empty for notes and reactions.
    public let messageID: String
}

/// The list the screen draws. Held in memory only and emptied when the room is left: there is no history.
public struct ChatRoomLog: Equatable, Sendable {
    public private(set) var rows: [ChatRow] = []
    private var counter = 0

    public init() {}

    public var visible: [ChatRow] { rows.filter { !$0.hidden } }

    public mutating func addSaid(id: String, seat: String, name: String, text: String, own: Bool) {
        append(ChatRow(id: next("m"), kind: .said, seat: seat, name: name, text: text, own: own, hidden: false, messageID: id))
    }

    public mutating func addNote(_ text: String, seat: String = "") {
        append(ChatRow(id: next("n"), kind: .note, seat: seat, name: "", text: text, own: false, hidden: false, messageID: ""))
    }

    public mutating func addReaction(name: String, label: String) {
        let text = "\(name) \(WatchTogetherChatWording.reactedPrefix) \(label)"
            .split(whereSeparator: \.isWhitespace).joined(separator: " ")
        append(ChatRow(id: next("r"), kind: .reaction, seat: "", name: name, text: text, own: false, hidden: false, messageID: ""))
    }

    /// Hides (or shows again) every message already drawn from one seat.
    public mutating func setSeatHidden(_ seat: String, hidden: Bool) {
        for index in rows.indices where rows[index].seat == seat { rows[index].hidden = hidden }
    }

    public mutating func clear() { rows.removeAll() }

    private mutating func next(_ prefix: String) -> String {
        counter += 1
        return "\(prefix)\(counter)"
    }

    private mutating func append(_ row: ChatRow) {
        rows.append(row)
        if rows.count > ChatLimits.maxRows { rows.removeFirst(rows.count - ChatLimits.maxRows) }
    }
}
