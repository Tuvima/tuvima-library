import Combine
import Foundation

// The one Watch Together room this app is in, and the invitations waiting for the person (spec watch-together-v5 WP6; the Android
// core's `WatchTogetherRoom.kt` and the Dashboard's WatchTogetherState, with polling in place of the live channel).

/// What a screen draws: the room this person is in, the invitations waiting, and the one sentence they should read.
public struct WatchTogetherRoomState: Equatable, Sendable {
    /// The room this person is in, or nil.
    public var session: WatchTogetherSession?
    /// Invitations waiting for this person, newest first.
    public var invites: [WatchTogetherInvite] = []
    /// One plain sentence about what just happened (a refusal, a room that ended); cleared with `clearNotice`.
    public var notice: String?
    /// "Maya paused", for three seconds after it happened; nil the rest of the time.
    public var actionLabel: String?
    /// True while this player is more than three seconds out and the room is quietly catching it up.
    public var catchingUp = false
    /// True when the room stopped waiting for this person's slow connection.
    public var suggestLowerQuality = false

    public var inSession: Bool { session != nil }

    public init(
        session: WatchTogetherSession? = nil, invites: [WatchTogetherInvite] = [], notice: String? = nil,
        actionLabel: String? = nil, catchingUp: Bool = false, suggestLowerQuality: Bool = false
    ) {
        self.session = session
        self.invites = invites
        self.notice = notice
        self.actionLabel = actionLabel
        self.catchingUp = catchingUp
        self.suggestLowerQuality = suggestLowerQuality
    }
}

/// The Engine's own clock in milliseconds, the default for the room.
public func watchTogetherClockMs() -> Int64 { Int64(Date().timeIntervalSince1970 * 1000) }

/// It holds nothing the Engine does not: the room is the Engine's, and this is the app's picture of it, refreshed by
/// `refreshInvites`, `refreshSession` and the version that every report answer carries. `state` is what screens read. Every sentence
/// the person reads is plain words: no codes, no toasts.
@MainActor
public final class WatchTogetherRoom: ObservableObject {
    @Published public private(set) var state = WatchTogetherRoomState()

    private let api: any WatchTogetherServing
    private let activeProfileID: @MainActor () async -> UUID?
    private let nowMs: () -> Int64
    private var sessionProfileID: UUID?
    private var lastActionKey: String?
    private var actionShownUntilMs: Int64 = 0

    /// - Parameter activeProfileID: the profile signed in on this device now; a room belongs to the profile that joined it.
    public init(
        api: any WatchTogetherServing,
        activeProfileID: @escaping @MainActor () async -> UUID? = { nil },
        nowMs: @escaping () -> Int64 = watchTogetherClockMs
    ) {
        self.api = api
        self.activeProfileID = activeProfileID
        self.nowMs = nowMs
    }

    // MARK: Invitations

    /// Reads the invitations waiting for this person (the app has no live channel, so it asks about every two seconds).
    public func refreshInvites() async {
        await ensureSameProfile()
        guard case .ok(let list) = await api.invites() else { return }
        let current = state.session
        let wanted = list
            .filter { invite in current == nil || invite.sessionID != current?.sessionID }
            .sorted { $0.invitedAtMs > $1.invitedAtMs }
        if wanted.map(\.sessionID) == state.invites.map(\.sessionID) { return }
        update { $0.invites = wanted }
    }

    /// Joins the room an invitation names. On a refusal the Engine's own sentence becomes the `notice`.
    @discardableResult
    public func join(_ invite: WatchTogetherInvite) async -> WatchTogetherCall<WatchTogetherSession> {
        let call = await api.join(invite.sessionID)
        switch call {
        case .ok(let room):
            await enter(room)
        case .refused(let code, let message):
            // A room that is gone or never invited this person is not worth offering again.
            if code == WatchTogetherRefusals.notFound || code == WatchTogetherRefusals.notInvited { removeInvite(invite.sessionID) }
            setNotice(message)
        case .down:
            setNotice(WatchTogetherWording.unreachable)
        }
        return call
    }

    /// Turns an invitation down. It goes at once; a decline the Engine did not hear only leaves the invitation to expire with the room.
    public func decline(_ invite: WatchTogetherInvite) async {
        removeInvite(invite.sessionID)
        _ = await api.decline(invite.sessionID)
    }

    /// Leaves on this side whatever the Engine answers: a room that cannot be reached drops a silent member by itself.
    public func leave() async {
        guard let room = state.session else { return }
        clear(notice: nil)
        _ = await api.leave(room.sessionID)
    }

    // MARK: In the room

    /// Tells the room what this person did (pause, play, seek, speed) or that they chose another title.
    @discardableResult
    public func control(_ request: WatchTogetherControl) async -> WatchTogetherCall<WatchTogetherSession> {
        guard let room = state.session else {
            return .refused(code: WatchTogetherRefusals.notFound, message: WatchTogetherWording.notInSession)
        }
        let call = await api.control(room.sessionID, request)
        switch call {
        case .ok(let updated): apply(updated, force: true)
        case .refused(let code, let message): afterRefusal(room.sessionID, code: code, message: message)
        case .down: break
        }
        return call
    }

    /// This player's place. Returns what the player should do to stay in step, or nil when there is nothing to do or the room is
    /// gone. When the answer shows the room moved on (its version is newer than ours), the room is read again so the title and the
    /// strip follow.
    public func report(positionSeconds: Double, isBuffering: Bool) async -> WatchTogetherSyncAdvice? {
        guard let room = state.session else { return nil }
        let call = await api.report(room.sessionID, positionSeconds: max(0, positionSeconds), isBuffering: isBuffering)
        if case .refused(let code, let message) = call { afterRefusal(room.sessionID, code: code, message: message) }
        guard case .ok(let advice) = call else { return nil }

        update {
            $0.catchingUp = advice.showCatchingUp
            $0.suggestLowerQuality = advice.suggestLowerQuality
        }
        if let current = state.session, current.sessionID == room.sessionID, advice.version > current.version {
            await refreshSession()
        }
        return advice
    }

    /// Reads the room again (every two seconds while the player cannot report, and whenever a report shows a newer version).
    public func refreshSession() async {
        guard let room = state.session else { return }
        let call = await api.session(room.sessionID)
        switch call {
        case .ok(let reading): apply(reading, force: false)
        case .refused(let code, let message): afterRefusal(room.sessionID, code: code, message: message)
        case .down: break
        }
    }

    /// Clears "Maya paused" once its three seconds are over. Call it on every look at the player.
    public func expireActionLabel(now: Int64) {
        if state.actionLabel != nil && now >= actionShownUntilMs { update { $0.actionLabel = nil } }
    }

    /// The person switched profile: a room belongs to the profile that joined it, so it is let go of here (the Engine drops a silent
    /// member itself).
    public func ensureSameProfile() async {
        guard state.session != nil, let joined = sessionProfileID else { return }
        let now = await activeProfileID()
        if let now, now != joined, state.session != nil { clear(notice: nil) }
    }

    /// Forgets the room and the invitations without telling the Engine (a profile switch or sign-out).
    public func reset() {
        sessionProfileID = nil
        lastActionKey = nil
        actionShownUntilMs = 0
        state = WatchTogetherRoomState()
    }

    /// Says one plain sentence in place (it stays until the person closes it).
    public func say(_ sentence: String) { setNotice(sentence) }

    public func clearNotice() {
        if state.notice != nil { update { $0.notice = nil } }
    }

    // MARK: Inside

    private func enter(_ room: WatchTogetherSession) async {
        let profile = await activeProfileID()
        sessionProfileID = profile
        lastActionKey = nil
        actionShownUntilMs = 0
        update {
            $0.session = room
            $0.invites = $0.invites.filter { $0.sessionID != room.sessionID }
            $0.notice = nil
            $0.actionLabel = nil
            $0.catchingUp = false
            $0.suggestLowerQuality = false
        }
    }

    private func apply(_ incoming: WatchTogetherSession, force: Bool) {
        guard let current = state.session, current.sessionID == incoming.sessionID, force || incoming.version >= current.version else { return }
        noteAction(incoming.lastAction)
        let label = labelNow(incoming.lastAction)
        update {
            $0.session = incoming
            $0.actionLabel = label
        }
    }

    private func noteAction(_ action: WatchTogetherLastAction?) {
        guard let action else { return }
        let key = "\(action.profileID)|\(action.action)|\(action.atText)"
        if key == lastActionKey { return }
        lastActionKey = key
        actionShownUntilMs = nowMs() + WatchTogetherWording.actionShownMs
    }

    private func labelNow(_ action: WatchTogetherLastAction?) -> String? {
        guard let action, nowMs() < actionShownUntilMs else { return nil }
        return WatchTogetherWording.actionLabel(action)
    }

    private func afterRefusal(_ sessionID: UUID, code: String, message: String) {
        let gone = code == WatchTogetherRefusals.notMember || code == WatchTogetherRefusals.notFound
        if gone, let current = state.session, current.sessionID == sessionID {
            // A room that no longer knows this person is over for them.
            clear(notice: WatchTogetherWording.sessionEnded)
        } else if code == WatchTogetherRefusals.hostOnly || code == WatchTogetherRefusals.noAccessToTitle
            || code == WatchTogetherRefusals.kidNotAllowed {
            // A host-only room, a title this profile may not watch: the Engine's own sentence. Anything else (a hiccup) leaves them in it.
            setNotice(message)
        }
    }

    private func clear(notice: String?) {
        sessionProfileID = nil
        lastActionKey = nil
        actionShownUntilMs = 0
        update {
            $0.session = nil
            $0.notice = notice
            $0.actionLabel = nil
            $0.catchingUp = false
            $0.suggestLowerQuality = false
        }
    }

    private func setNotice(_ sentence: String) { update { $0.notice = sentence } }

    private func removeInvite(_ sessionID: UUID) {
        update { $0.invites = $0.invites.filter { $0.sessionID != sessionID } }
    }

    /// Changes the state in one step, and only when something differs, so a screen redraws once and only for a real change.
    private func update(_ change: (inout WatchTogetherRoomState) -> Void) {
        var next = state
        change(&next)
        if next != state { state = next }
    }
}
