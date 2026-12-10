import Foundation
@testable import TuvimaCore

// Hand-written stand-ins for the Watch Together tests (the Android core's `WatchTogetherFakes.kt`): the Engine's routes with one
// scripted room and a record of every call, and a player that records everything Watch together asked of it.

enum TogetherIDs {
    static func id(_ number: Int) -> UUID { UUID(uuidString: String(format: "00000000-0000-4000-8000-%012lx", number))! }

    static let session = id(1)
    static let assetA = id(0xA1)
    static let assetB = id(0xB1)
    static let workB = id(0xB2)
    static let profile1 = id(0x51)
    static let profile2 = id(0x52)
}

extension WatchTogetherSession {
    /// The same room with some things changed (nil keeps what the room has).
    func copy(
        assetID: UUID? = nil, workID: UUID? = nil, state: String? = nil, positionSeconds: Double? = nil, rate: Double? = nil,
        version: Int64? = nil, lastAction: WatchTogetherLastAction? = nil
    ) -> WatchTogetherSession {
        WatchTogetherSession(
            sessionID: sessionID,
            assetID: assetID ?? self.assetID,
            workID: workID ?? self.workID,
            state: state ?? self.state,
            positionSeconds: positionSeconds ?? self.positionSeconds,
            rate: rate ?? self.rate,
            version: version ?? self.version,
            hostOnlyControl: hostOnlyControl,
            waitingForProfileID: waitingForProfileID,
            members: members,
            lastAction: lastAction ?? self.lastAction
        )
    }
}

func roomSession(
    state: String = WatchTogetherPlayStates.playing, positionSeconds: Double = 0, assetID: UUID = TogetherIDs.assetA,
    version: Int64 = 1, rate: Double = 1, workID: UUID? = nil, lastAction: WatchTogetherLastAction? = nil
) -> WatchTogetherSession {
    WatchTogetherSession(
        sessionID: TogetherIDs.session,
        assetID: assetID,
        workID: workID,
        state: state,
        positionSeconds: positionSeconds,
        rate: rate,
        version: version,
        members: [WatchTogetherMember(profileID: "p1", displayName: "Maya", isHost: true)],
        lastAction: lastAction
    )
}

func togetherInvite(_ session: UUID = TogetherIDs.session, invitedAtMs: Int64 = 1_000, host: String = "Maya") -> WatchTogetherInvite {
    WatchTogetherInvite(sessionID: session, assetID: TogetherIDs.assetA, workID: nil, hostDisplayName: host, invitedAtMs: invitedAtMs)
}

/// A hand-written stand-in for the Engine's Watch Together routes: one room, scripted answers, and a record of every call.
final class FakeWatchTogetherEngine: WatchTogetherServing, @unchecked Sendable {
    var room: WatchTogetherSession?
    var waiting: [WatchTogetherInvite] = []
    /// When set, `join` answers this refusal.
    var joinRefusal: (code: String, message: String)?
    /// When set, `control` answers this refusal and changes nothing.
    var controlRefusal: (code: String, message: String)?
    /// When true the room is gone: `session` and `report` answer a refusal like the Engine does for a room that ended.
    var roomGone = false
    /// What the next report answers for "show Catching up" and "suggest lower quality".
    var showCatchingUp = false
    var suggestLowerQuality = false
    /// When true every call answers that the Engine could not be reached.
    var down = false

    private(set) var calls: [String] = []
    private(set) var controls: [WatchTogetherControl] = []
    private(set) var reports: [(position: Double, buffering: Bool)] = []
    private var lastReportedPosition = 0.0

    func count(_ call: String) -> Int { calls.filter { $0 == call }.count }

    /// Changes the room the way another member would: the version goes up, as on the Engine.
    func change(_ edit: (WatchTogetherSession) -> WatchTogetherSession) {
        guard let current = room else { return }
        room = edit(current).copy(version: current.version + 1)
    }

    private func gone<Value>() -> WatchTogetherCall<Value> {
        .refused(code: WatchTogetherRefusals.notFound, message: "That session is not available.")
    }

    func invites() async -> WatchTogetherCall<[WatchTogetherInvite]> {
        calls.append("invites")
        return down ? .down("down") : .ok(waiting)
    }

    func session(_ id: UUID) async -> WatchTogetherCall<WatchTogetherSession> {
        calls.append("session")
        if down { return .down("down") }
        guard !roomGone, let current = room else { return gone() }
        return .ok(current)
    }

    func join(_ id: UUID) async -> WatchTogetherCall<WatchTogetherSession> {
        calls.append("join")
        if down { return .down("down") }
        if let refusal = joinRefusal { return .refused(code: refusal.code, message: refusal.message) }
        guard let current = room else { return gone() }
        return .ok(current)
    }

    func decline(_ id: UUID) async -> WatchTogetherCall<Void> {
        calls.append("decline")
        waiting.removeAll { $0.sessionID == id }
        return .ok(())
    }

    func leave(_ id: UUID) async -> WatchTogetherCall<Void> {
        calls.append("leave")
        return .ok(())
    }

    func control(_ id: UUID, _ request: WatchTogetherControl) async -> WatchTogetherCall<WatchTogetherSession> {
        calls.append("control")
        if down { return .down("down") }
        if let refusal = controlRefusal { return .refused(code: refusal.code, message: refusal.message) }
        guard let current = room else { return gone() }
        controls.append(request)
        let reported = lastReportedPosition
        change { session in
            switch request.action {
            case WatchTogetherControlActions.play: return session.copy(state: WatchTogetherPlayStates.playing, positionSeconds: reported)
            case WatchTogetherControlActions.pause: return session.copy(state: WatchTogetherPlayStates.paused, positionSeconds: reported)
            case WatchTogetherControlActions.seek: return session.copy(positionSeconds: request.positionSeconds)
            case WatchTogetherControlActions.speed: return session.copy(rate: request.rate)
            case WatchTogetherControlActions.changeTitle:
                return session.copy(assetID: request.assetID, workID: request.workID, positionSeconds: 0)
            default: return session
            }
        }
        return .ok(room ?? current)
    }

    func report(_ id: UUID, positionSeconds: Double, isBuffering: Bool) async -> WatchTogetherCall<WatchTogetherSyncAdvice> {
        calls.append("report")
        if down { return .down("down") }
        guard !roomGone, let current = room else { return gone() }
        reports.append((positionSeconds, isBuffering))
        lastReportedPosition = positionSeconds
        let paused = current.state != WatchTogetherPlayStates.playing
        let drift = positionSeconds - current.positionSeconds
        let action: String
        if paused {
            action = WatchTogetherAdviceKinds.hold
        } else if abs(drift) > 2.5 {
            action = WatchTogetherAdviceKinds.seek
        } else {
            action = WatchTogetherAdviceKinds.none
        }
        return .ok(
            WatchTogetherSyncAdvice(
                action: action,
                targetPositionSeconds: current.positionSeconds,
                speedFactor: current.rate,
                driftSeconds: drift,
                showCatchingUp: showCatchingUp,
                suggestLowerQuality: suggestLowerQuality,
                state: current.state,
                rate: current.rate,
                version: current.version
            )
        )
    }
}

/// A hand-written player: what the person sees, and a record of everything Watch together asked of it.
@MainActor
final class FakeWatchTogetherPlayer: WatchTogetherPlayerPort {
    var available = true
    var assetID = TogetherIDs.assetA
    var workID: UUID?
    var playing = true
    var position = 0.0
    var rate = 1.0
    var buffering = false
    var openAccepted = true

    private(set) var opened: [UUID] = []
    private(set) var seeks: [Double] = []
    private(set) var rates: [Double] = []
    private(set) var pauses = 0
    private(set) var plays = 0

    nonisolated init() {}

    func clearSeeks() { seeks = [] }

    func snapshot() -> WatchTogetherPlayerSnapshot? {
        available
            ? WatchTogetherPlayerSnapshot(assetID: assetID, workID: workID, isPlaying: playing, positionSeconds: position, rate: rate, isBuffering: buffering)
            : nil
    }

    func play() {
        plays += 1
        playing = true
    }

    func pause() {
        pauses += 1
        playing = false
    }

    func seek(to seconds: Double) {
        seeks.append(seconds)
        position = seconds
    }

    func changeRate(_ rate: Double) {
        rates.append(rate)
        self.rate = rate
    }

    func openTitle(assetID: UUID, workID: UUID?) -> Bool {
        opened.append(assetID)
        return openAccepted
    }
}
