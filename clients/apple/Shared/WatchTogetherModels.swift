import Foundation

// Watch Together on the Apple apps (spec watch-together-v5, WP6): the wire shapes of the Engine's /api/v1/watch-together
// routes (MediaEngine.Contracts.WatchTogether), read with the Engine's own camelCase names. The Android core's
// `WatchTogetherModels.kt` read the same way. Nothing here guesses at a missing field: an absent value becomes nil, an empty
// list or the Engine's own default. The app has no live channel; it polls (see `WatchTogetherRoom`).

/// What a room can be doing (the Engine's `state`).
public enum WatchTogetherPlayStates {
    public static let playing = "playing"
    public static let paused = "paused"
    /// The room is held for at most 10 seconds for one member whose picture is still loading.
    public static let waiting = "waiting"
}

/// What a member asks the room to do. Every member may, unless the room is host-only.
public enum WatchTogetherControlActions {
    public static let play = "play"
    public static let pause = "pause"
    public static let seek = "seek"
    public static let speed = "speed"
    /// The chosen episode (or the next title) changed for everyone.
    public static let changeTitle = "changeTitle"
}

/// What a player is told to do to stay in step with the room (the Engine's report answer).
public enum WatchTogetherAdviceKinds {
    public static let none = "none"
    public static let nudge = "nudge"
    public static let seek = "seek"
    public static let hold = "hold"
}

/// Why a join or command was refused (the `code` of the Engine's problem answer).
public enum WatchTogetherRefusals {
    public static let notSignedIn = "not-signed-in"
    public static let noAccessToTitle = "no-access-to-title"
    public static let kidNotAllowed = "kid-not-allowed"
    public static let invitesOff = "invites-off"
    public static let notInvited = "not-invited"
    public static let notMember = "not-member"
    public static let notFound = "not-found"
    public static let hostOnly = "host-only"
    public static let full = "full"
    public static let notSetUpForAway = "not-set-up-for-away"
    public static let unavailable = "unavailable"
}

public enum WatchTogetherIDs {
    private static let empty = "00000000-0000-0000-0000-000000000000"

    /// The id when `text` is a real (non-empty) Guid, otherwise nil. The Engine writes ids in lower case; `UUID` compares them without case.
    public static func real(_ text: String?) -> UUID? {
        guard let value = text?.trimmingCharacters(in: .whitespacesAndNewlines), !value.isEmpty,
              let id = UUID(uuidString: value), id.uuidString != empty else { return nil }
        return id
    }

    /// `id` unless it is the empty Guid.
    public static func real(_ id: UUID?) -> UUID? {
        guard let id, id.uuidString != empty else { return nil }
        return id
    }
}

// MARK: Lenient reading

private extension KeyedDecodingContainer {
    func text(_ key: Key) -> String? { try? decodeIfPresent(String.self, forKey: key) }
    func flag(_ key: Key) -> Bool { (try? decodeIfPresent(Bool.self, forKey: key)) ?? false }
    func number(_ key: Key) -> Double? { try? decodeIfPresent(Double.self, forKey: key) }
    func whole(_ key: Key) -> Int64? { try? decodeIfPresent(Int64.self, forKey: key) }
    /// The number when it is above zero (a speed of zero means nothing).
    func positive(_ key: Key) -> Double? {
        guard let value = number(key), value > 0 else { return nil }
        return value
    }
}

// MARK: The room

public struct WatchTogetherMember: Decodable, Equatable, Sendable {
    public let profileID: String
    public let displayName: String
    public let avatarColor: String?
    public let isHost: Bool
    /// The member's picture is still loading (the room may be waiting for them).
    public let isBuffering: Bool
    /// The room stopped waiting for this member; they should catch up.
    public let isBehind: Bool

    public init(
        profileID: String, displayName: String, avatarColor: String? = nil, isHost: Bool = false,
        isBuffering: Bool = false, isBehind: Bool = false
    ) {
        self.profileID = profileID
        self.displayName = displayName
        self.avatarColor = avatarColor
        self.isHost = isHost
        self.isBuffering = isBuffering
        self.isBehind = isBehind
    }

    private enum CodingKeys: String, CodingKey {
        case profileID = "profileId"
        case displayName, avatarColor, isHost, isBuffering, isBehind
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        profileID = values.text(.profileID) ?? ""
        displayName = values.text(.displayName) ?? ""
        avatarColor = values.text(.avatarColor)
        isHost = values.flag(.isHost)
        isBuffering = values.flag(.isBuffering)
        isBehind = values.flag(.isBehind)
    }
}

/// Who did the last thing and what, so a screen can show "Alex paused" for three seconds. `atText` is the Engine's time, kept as
/// text to tell one action from the next.
public struct WatchTogetherLastAction: Decodable, Equatable, Sendable {
    public let profileID: String
    public let displayName: String
    public let action: String
    public let atText: String

    public init(profileID: String, displayName: String, action: String, atText: String) {
        self.profileID = profileID
        self.displayName = displayName
        self.action = action
        self.atText = atText
    }

    private enum CodingKeys: String, CodingKey {
        case profileID = "profileId"
        case displayName, action
        case atText = "atUtc"
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        profileID = values.text(.profileID) ?? ""
        displayName = values.text(.displayName) ?? ""
        action = values.text(.action) ?? ""
        atText = values.text(.atText) ?? ""
    }
}

/// The room as every member sees it. The Engine is the clock: the report answer says where the room is now, so the app never
/// needs the Engine's own clock.
public struct WatchTogetherSession: Decodable, Equatable, Sendable {
    public let sessionID: UUID
    /// The file everyone is playing (the chosen episode for a show).
    public let assetID: UUID
    /// The title's page id as the person who chose it knew it; nil when the chooser sent none.
    public let workID: UUID?
    public let state: String
    public let positionSeconds: Double
    public let rate: Double
    /// Goes up on every change; a reading older than what the app holds is ignored.
    public let version: Int64
    public let hostOnlyControl: Bool
    public let waitingForProfileID: UUID?
    public let members: [WatchTogetherMember]
    public let lastAction: WatchTogetherLastAction?

    public init(
        sessionID: UUID, assetID: UUID, workID: UUID? = nil, state: String = WatchTogetherPlayStates.paused,
        positionSeconds: Double = 0, rate: Double = 1, version: Int64 = 0, hostOnlyControl: Bool = false,
        waitingForProfileID: UUID? = nil, members: [WatchTogetherMember] = [], lastAction: WatchTogetherLastAction? = nil
    ) {
        self.sessionID = sessionID
        self.assetID = assetID
        self.workID = workID
        self.state = state
        self.positionSeconds = positionSeconds
        self.rate = rate
        self.version = version
        self.hostOnlyControl = hostOnlyControl
        self.waitingForProfileID = waitingForProfileID
        self.members = members
        self.lastAction = lastAction
    }

    private enum CodingKeys: String, CodingKey {
        case sessionID = "sessionId"
        case assetID = "assetId"
        case workID = "workId"
        case waitingForProfileID = "waitingForProfileId"
        case state, positionSeconds, rate, version, hostOnlyControl, members, lastAction
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        sessionID = try values.decode(UUID.self, forKey: .sessionID)
        assetID = try values.decode(UUID.self, forKey: .assetID)
        workID = WatchTogetherIDs.real(values.text(.workID))
        state = values.text(.state) ?? WatchTogetherPlayStates.paused
        positionSeconds = values.number(.positionSeconds) ?? 0
        rate = values.positive(.rate) ?? 1
        version = values.whole(.version) ?? 0
        hostOnlyControl = values.flag(.hostOnlyControl)
        waitingForProfileID = WatchTogetherIDs.real(values.text(.waitingForProfileID))
        members = (try? values.decodeIfPresent([WatchTogetherMember].self, forKey: .members)) ?? []
        lastAction = try? values.decodeIfPresent(WatchTogetherLastAction.self, forKey: .lastAction)
    }
}

/// An invitation waiting for the signed-in person.
public struct WatchTogetherInvite: Decodable, Equatable, Sendable {
    public let sessionID: UUID
    public let assetID: UUID
    public let workID: UUID?
    public let hostDisplayName: String
    public let invitedAtMs: Int64

    public init(sessionID: UUID, assetID: UUID, workID: UUID? = nil, hostDisplayName: String, invitedAtMs: Int64 = 0) {
        self.sessionID = sessionID
        self.assetID = assetID
        self.workID = workID
        self.hostDisplayName = hostDisplayName
        self.invitedAtMs = invitedAtMs
    }

    private enum CodingKeys: String, CodingKey {
        case sessionID = "sessionId"
        case assetID = "assetId"
        case workID = "workId"
        case hostDisplayName
        case invitedAt = "invitedAtUtc"
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        sessionID = try values.decode(UUID.self, forKey: .sessionID)
        assetID = try values.decode(UUID.self, forKey: .assetID)
        workID = WatchTogetherIDs.real(values.text(.workID))
        hostDisplayName = values.text(.hostDisplayName) ?? ""
        invitedAtMs = OfflineLogic.parseIso(values.text(.invitedAt)).map { Int64($0.timeIntervalSince1970 * 1000) } ?? 0
    }
}

/// The answer of `GET /invites`: `{ "invites": [...] }`.
public struct WatchTogetherInviteList: Decodable, Equatable, Sendable {
    public let invites: [WatchTogetherInvite]

    public init(invites: [WatchTogetherInvite]) { self.invites = invites }

    private enum CodingKeys: String, CodingKey { case invites }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        invites = (try? values.decodeIfPresent([WatchTogetherInvite].self, forKey: .invites)) ?? []
    }
}

/// The Engine's answer to a position report: what to do to stay within about 1.5 seconds of the room.
public struct WatchTogetherSyncAdvice: Decodable, Equatable, Sendable {
    /// One of `WatchTogetherAdviceKinds`.
    public let action: String
    public let targetPositionSeconds: Double
    /// The speed to play at: the room's speed, nudged while catching up.
    public let speedFactor: Double
    public let driftSeconds: Double
    /// True only when the player is more than 3 seconds out.
    public let showCatchingUp: Bool
    /// The room stopped waiting for this player.
    public let suggestLowerQuality: Bool
    public let state: String
    public let rate: Double
    public let version: Int64

    public init(
        action: String, targetPositionSeconds: Double = 0, speedFactor: Double = 1, driftSeconds: Double = 0,
        showCatchingUp: Bool = false, suggestLowerQuality: Bool = false, state: String = WatchTogetherPlayStates.paused,
        rate: Double = 1, version: Int64 = 0
    ) {
        self.action = action
        self.targetPositionSeconds = targetPositionSeconds
        self.speedFactor = speedFactor
        self.driftSeconds = driftSeconds
        self.showCatchingUp = showCatchingUp
        self.suggestLowerQuality = suggestLowerQuality
        self.state = state
        self.rate = rate
        self.version = version
    }

    private enum CodingKeys: String, CodingKey {
        case action, targetPositionSeconds, speedFactor, driftSeconds, showCatchingUp, suggestLowerQuality, state, rate, version
    }

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        action = values.text(.action) ?? WatchTogetherAdviceKinds.none
        targetPositionSeconds = values.number(.targetPositionSeconds) ?? 0
        speedFactor = values.positive(.speedFactor) ?? 1
        driftSeconds = values.number(.driftSeconds) ?? 0
        showCatchingUp = values.flag(.showCatchingUp)
        suggestLowerQuality = values.flag(.suggestLowerQuality)
        state = values.text(.state) ?? WatchTogetherPlayStates.paused
        rate = values.positive(.rate) ?? 1
        version = values.whole(.version) ?? 0
    }
}

// MARK: What the app sends

/// What this person asked the room to do (the body of `POST /sessions/{id}/control`).
public struct WatchTogetherControl: Equatable, Sendable {
    public let action: String
    public let positionSeconds: Double?
    public let rate: Double?
    public let assetID: UUID?
    public let workID: UUID?

    public init(_ action: String, positionSeconds: Double? = nil, rate: Double? = nil, assetID: UUID? = nil, workID: UUID? = nil) {
        self.action = action
        self.positionSeconds = positionSeconds
        self.rate = rate
        self.assetID = assetID
        self.workID = workID
    }

    /// Only what the action needs: a seek carries its place, a speed change its speed, a title change the file and the page.
    public var body: [String: Any] {
        var json: [String: Any] = ["action": action]
        if let positionSeconds, positionSeconds.isFinite { json["positionSeconds"] = max(0, positionSeconds) }
        if let rate, rate.isFinite, rate > 0 { json["rate"] = rate }
        if let assetID = WatchTogetherIDs.real(assetID) { json["assetId"] = assetID.uuidString.lowercased() }
        // The Engine reads a page id as a Guid; the empty one would only make it refuse the request.
        if let workID = WatchTogetherIDs.real(workID) { json["workId"] = workID.uuidString.lowercased() }
        return json
    }
}

public enum WatchTogetherReport {
    /// The body of `POST /sessions/{id}/report`.
    public static func body(positionSeconds: Double, isBuffering: Bool) -> [String: Any] {
        ["positionSeconds": positionSeconds.isFinite ? max(0, positionSeconds) : 0, "isBuffering": isBuffering]
    }
}

// MARK: Answers

/// What one Watch Together call came back with. A refusal is an expected answer (no access to the title, a Kid's profile without a
/// parent's yes, a room that is gone), carrying the Engine's code and plain sentence; `down` means the Engine could not be reached
/// or answered something unreadable. None of them is thrown, so a polling loop never needs a `do`.
public enum WatchTogetherCall<Value> {
    case ok(Value)
    /// `code` is one of `WatchTogetherRefusals`; `message` is the Engine's own sentence, to show as it is.
    case refused(code: String, message: String)
    case down(String)

    public var value: Value? {
        if case .ok(let value) = self { return value }
        return nil
    }
}

extension WatchTogetherCall: Equatable where Value: Equatable {}
extension WatchTogetherCall: Sendable where Value: Sendable {}

public enum WatchTogetherCalls {
    /// Said when the Engine refuses without a sentence of its own.
    public static let unavailableMessage = "Watch together is not available right now."

    /// Not signed in, not allowed, not found, full, or a bad request: the Engine's own code and sentence (its problem answer's `code`
    /// and `detail`), kept as they are. A 404 or 409 without a code of its own still says which of the two it was. Any other status is
    /// the Engine being unreachable or broken, not a refusal.
    public static func fromHTTP<Value>(status: Int, body: String) -> WatchTogetherCall<Value> {
        guard [400, 403, 404, 409].contains(status) else { return .down("HTTP \(status)") }
        let problem = (try? JSONSerialization.jsonObject(with: Data(body.utf8))) as? [String: Any]
        let fallback: String
        switch status {
        case 404: fallback = WatchTogetherRefusals.notFound
        case 409: fallback = WatchTogetherRefusals.full
        default: fallback = WatchTogetherRefusals.unavailable
        }
        let code = nonBlank(problem?["code"]) ?? fallback
        let message = nonBlank(problem?["detail"]) ?? unavailableMessage
        return .refused(code: code, message: message)
    }

    private static func nonBlank(_ value: Any?) -> String? {
        guard let text = (value as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty else { return nil }
        return text
    }
}

/// The seven calls Watch Together makes, as a protocol so the room and the player driver can be driven (and tested) without a
/// network. `WatchTogetherEngine` is the real one. The app has no live channel, so it polls `invites` and `session` and reports its
/// position.
public protocol WatchTogetherServing: Sendable {
    /// Invitations waiting for the signed-in person.
    func invites() async -> WatchTogetherCall<[WatchTogetherInvite]>
    /// The room as a member sees it (members only).
    func session(_ id: UUID) async -> WatchTogetherCall<WatchTogetherSession>
    func join(_ id: UUID) async -> WatchTogetherCall<WatchTogetherSession>
    func decline(_ id: UUID) async -> WatchTogetherCall<Void>
    func leave(_ id: UUID) async -> WatchTogetherCall<Void>
    /// Play, pause, seek, speed or title change for everyone.
    func control(_ id: UUID, _ request: WatchTogetherControl) async -> WatchTogetherCall<WatchTogetherSession>
    /// This player's place, every couple of seconds; the answer says what to do to stay in step.
    func report(_ id: UUID, positionSeconds: Double, isBuffering: Bool) async -> WatchTogetherCall<WatchTogetherSyncAdvice>
}
