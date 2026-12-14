import Foundation

// The player's side of Watch Together (spec watch-together-v5 WP6; the Android core's `WatchTogetherDriver.kt` and the Dashboard's
// WatchTogetherPlayerBridge). Pure Swift: the iPhone, iPad and Apple TV players each give it a `WatchTogetherPlayerPort`.

/// What a video player shows right now, for Watch Together to compare with the room.
public struct WatchTogetherPlayerSnapshot: Equatable, Sendable {
    /// The file the player is on (or has just been asked to open).
    public let assetID: UUID
    /// The title's page id, when the screen knows it.
    public let workID: UUID?
    /// True when the person wants it playing (a stall while buffering is still playing, not a pause).
    public let isPlaying: Bool
    public let positionSeconds: Double
    public let rate: Double
    /// The picture is stalled or still loading.
    public let isBuffering: Bool

    public init(assetID: UUID, workID: UUID?, isPlaying: Bool, positionSeconds: Double, rate: Double, isBuffering: Bool) {
        self.assetID = assetID
        self.workID = workID
        self.isPlaying = isPlaying
        self.positionSeconds = positionSeconds
        self.rate = rate
        self.isBuffering = isBuffering
    }
}

/// The app's video player as the driver sees it; every method is called on the main actor, where the player lives.
@MainActor
public protocol WatchTogetherPlayerPort: AnyObject {
    /// The player's look, or nil while there is no player to look at (connecting, stopped, between two titles).
    func snapshot() -> WatchTogetherPlayerSnapshot?
    func play()
    func pause()
    func seek(to seconds: Double)
    /// Sets the speed for the room's sake; it is not the person's own speed choice and must not be remembered as one.
    func changeRate(_ rate: Double)
    /// Moves the player to the room's title. Returns false when it cannot start right now (the driver asks again later).
    func openTitle(assetID: UUID, workID: UUID?) -> Bool
}

/// While the person is in a room it looks at the player every half second: it tells the room when the person paused, played, jumped
/// or changed the speed (anyone may), reports the player's place about every two seconds and does what the Engine's answer says (a
/// small speed nudge, then a jump, or holding while the room is paused or waiting). It moves the player to the room's title when the
/// room changes it and tells the room when the person picks another episode. While the player cannot report it reads the room about
/// every two seconds instead, so a room that ended or moved on is still noticed. Nothing here relays video: every member streams
/// from the Engine with the ordinary player.
@MainActor
public final class WatchTogetherDriver {
    /// How often the player is looked at; a person's own pause or jump reaches the room within this long.
    public static let tickMs: Int64 = 500
    /// How often the player's place is reported (the Engine asks for a report every couple of seconds).
    public static let reportEveryMs: Int64 = 2_000
    /// How often the room is read when no report went out (about every two seconds, in place of the Dashboard's live channel).
    public static let pollEveryMs: Int64 = 2_000

    private static let rateTolerance = 0.001

    private let room: WatchTogetherRoom
    private let player: any WatchTogetherPlayerPort
    private var detector = WatchTogetherLocalActionDetector()
    private var sessionID: UUID?
    private var agreedAsset: UUID?
    private var navigatingTo: UUID?
    private var attached = false
    private var lastReportMs: Int64?
    private var lastContactMs: Int64?
    private var roomRate = 1.0

    public init(room: WatchTogetherRoom, player: any WatchTogetherPlayerPort) {
        self.room = room
        self.player = player
    }

    /// Looks every half second until the task is cancelled or the room is over for this person (they left, it ended, they switched
    /// profile). `isLooking` is asked before each look: false while the screen is away and the player was paused with it, so what the
    /// player does meanwhile is not taken for the person's doing and nothing is reported.
    public func run(isLooking: @MainActor () -> Bool = { true }, nowMs: () -> Int64 = watchTogetherClockMs) async {
        while !Task.isCancelled {
            if isLooking() {
                await tick(nowMs: nowMs())
            } else {
                settle()
            }
            if room.state.session == nil { return }
            try? await Task.sleep(for: .milliseconds(Self.tickMs))
        }
    }

    /// Call when looking stops for a while: whatever the player did meanwhile is not the person's doing, so the next look starts from
    /// where the player is and the room's first answer puts it back in step.
    public func settle() {
        attached = false
        detector.reset()
    }

    /// One look at the player and the room. `nowMs` is any steady clock in milliseconds.
    public func tick(nowMs: Int64) async {
        await room.ensureSameProfile()
        room.expireActionLabel(now: nowMs)
        guard let session = room.state.session else {
            leftRoom()
            return
        }
        if sessionID != session.sessionID { startRoom(session, nowMs: nowMs) }

        guard let look = player.snapshot() else {
            // Nothing to compare yet (connecting, or between two titles): what the player does next is its own start, not the person's doing.
            detector.reset()
            attached = false
            await contactIfDue(nowMs)
            return
        }
        if look.assetID != session.assetID {
            await titleDiffers(session, look)
            await contactIfDue(nowMs)
            return
        }

        agreedAsset = look.assetID
        navigatingTo = nil
        let sample = WatchTogetherPlayerSample(isPlaying: look.isPlaying, positionSeconds: look.positionSeconds, rate: look.rate, atMs: nowMs)
        if !attached || look.isBuffering {
            // Before the room first answered, and while the picture stalls, the player's own movement is not the person's doing.
            detector.applied(sample)
        } else if let action = detector.observe(sample) {
            await sendLocalAction(action)
            lastReportMs = nowMs
            lastContactMs = nowMs
            return
        }

        if due(lastReportMs, nowMs, Self.reportEveryMs) {
            lastReportMs = nowMs
            lastContactMs = nowMs
            if let advice = await room.report(positionSeconds: sample.positionSeconds, isBuffering: look.isBuffering) {
                roomRate = advice.rate
                applyAdvice(advice, before: sample, nowMs: nowMs)
                attached = true
            }
            return
        }
        await contactIfDue(nowMs)
    }

    private func sendLocalAction(_ action: WatchTogetherLocalAction) async {
        await room.control(
            WatchTogetherControl(
                action.action,
                positionSeconds: action.action == WatchTogetherControlActions.seek ? action.positionSeconds : nil,
                rate: action.action == WatchTogetherControlActions.speed ? action.rate : nil
            )
        )
    }

    // The player is on something other than the room's title. Either this person just picked another episode (the room hears it), or the
    // room moved on (the player follows it).
    private func titleDiffers(_ session: WatchTogetherSession, _ look: WatchTogetherPlayerSnapshot) async {
        if agreedAsset == session.assetID {
            await room.control(WatchTogetherControl(WatchTogetherControlActions.changeTitle, assetID: look.assetID, workID: look.workID))
            if let updated = room.state.session, updated.assetID == look.assetID {
                agreedAsset = look.assetID
                navigatingTo = nil
                attached = false
                detector.reset()
                return
            }
            // The room refused (a host-only room, a title this profile may not watch): its title wins, so the player goes back to it.
            agreedAsset = nil
        }
        guard let current = room.state.session else { return }
        if navigatingTo == current.assetID { return }
        if player.openTitle(assetID: current.assetID, workID: current.workID) {
            navigatingTo = current.assetID
            attached = false
            detector.reset()
        }
    }

    private func applyAdvice(_ advice: WatchTogetherSyncAdvice, before: WatchTogetherPlayerSample, nowMs: Int64) {
        let steps = WatchTogetherAdvicePlan.plan(
            advice, player: WatchTogetherPlayerView(isPlaying: before.isPlaying, positionSeconds: before.positionSeconds, rate: before.rate)
        )
        var playing = before.isPlaying
        var position = before.positionSeconds
        var rate = before.rate
        for step in steps {
            switch step {
            case .pause:
                player.pause()
                playing = false
            case .play:
                player.play()
                playing = true
            case .seekTo(let seconds):
                player.seek(to: seconds)
                position = seconds
            case .setRate(let value):
                player.changeRate(value)
                rate = value
            }
        }
        // What the room made the player do is not the person's own doing: it is not sent back. The first answer also settles the join.
        if !steps.isEmpty || !attached {
            detector.applied(WatchTogetherPlayerSample(isPlaying: playing, positionSeconds: position, rate: rate, atMs: nowMs))
        }
    }

    private func contactIfDue(_ nowMs: Int64) async {
        guard due(lastContactMs, nowMs, Self.pollEveryMs) else { return }
        lastContactMs = nowMs
        await room.refreshSession()
    }

    private func startRoom(_ session: WatchTogetherSession, nowMs: Int64) {
        sessionID = session.sessionID
        agreedAsset = nil
        navigatingTo = nil
        attached = false
        roomRate = session.rate
        lastReportMs = nil
        lastContactMs = nowMs
        detector.reset()
    }

    // The room is over for this person (they left, it ended, they switched profile): the speed goes back to the room's, never left nudged.
    private func leftRoom() {
        guard sessionID != nil else { return }
        sessionID = nil
        agreedAsset = nil
        navigatingTo = nil
        attached = false
        detector.reset()
        if let look = player.snapshot(), abs(look.rate - roomRate) > Self.rateTolerance { player.changeRate(roomRate) }
    }

    private func due(_ last: Int64?, _ nowMs: Int64, _ everyMs: Int64) -> Bool {
        guard let last else { return true }
        return nowMs - last >= everyMs
    }
}
