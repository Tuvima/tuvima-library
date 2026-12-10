import Foundation

// Staying in step (spec watch-together-v5 WP6; the Android core's `WatchTogetherSync.kt` and the Dashboard's
// WatchTogetherAdvicePlan and WatchTogetherLocalActionDetector, read the same way). The Engine is the clock: it has already
// decided how far out a player is, and the app only maps "none", "nudge", "seek" and "hold" onto play, pause, seek and speed.
// Pure Swift so the iPhone, iPad and Apple TV share it and it can be tested without a player.

/// One thing to do to the player.
public enum WatchTogetherPlayerStep: Equatable, Sendable {
    case pause
    case play
    case seekTo(Double)
    case setRate(Double)
}

/// How this player is doing right now.
public struct WatchTogetherPlayerView: Equatable, Sendable {
    public let isPlaying: Bool
    public let positionSeconds: Double
    public let rate: Double

    public init(isPlaying: Bool, positionSeconds: Double, rate: Double) {
        self.isPlaying = isPlaying
        self.positionSeconds = positionSeconds
        self.rate = rate
    }
}

/// Turns the Engine's one-line advice into the few things the player must do, and leaves the player alone when it already does what
/// the room does, so a settled room costs nothing.
public enum WatchTogetherAdvicePlan {
    /// A paused player this close to the room's place is left where it is (a jump for a few tenths of a second would only flicker).
    public static let holdSeekThresholdSeconds = 0.5

    private static let rateTolerance = 0.001

    public static func plan(_ advice: WatchTogetherSyncAdvice, player: WatchTogetherPlayerView) -> [WatchTogetherPlayerStep] {
        var steps: [WatchTogetherPlayerStep] = []
        switch advice.action {
        case WatchTogetherAdviceKinds.hold:
            // The room is paused or waiting: stop where the room is.
            if player.isPlaying { steps.append(.pause) }
            if abs(player.positionSeconds - advice.targetPositionSeconds) > holdSeekThresholdSeconds {
                steps.append(.seekTo(advice.targetPositionSeconds))
            }
            addRate(&steps, player, advice.rate)
        case WatchTogetherAdviceKinds.seek:
            steps.append(.seekTo(advice.targetPositionSeconds))
            addPlay(&steps, player)
            addRate(&steps, player, advice.rate)
        case WatchTogetherAdviceKinds.nudge:
            addPlay(&steps, player)
            addRate(&steps, player, advice.speedFactor)
        default:
            // None: in step. The only job left is to be at the room's own speed again after a nudge.
            addPlay(&steps, player)
            addRate(&steps, player, advice.rate)
        }
        return steps
    }

    private static func addPlay(_ steps: inout [WatchTogetherPlayerStep], _ player: WatchTogetherPlayerView) {
        if !player.isPlaying { steps.append(.play) }
    }

    private static func addRate(_ steps: inout [WatchTogetherPlayerStep], _ player: WatchTogetherPlayerView, _ rate: Double) {
        if rate > 0 && abs(player.rate - rate) > rateTolerance { steps.append(.setRate(rate)) }
    }
}

/// One look at this player: is it playing, where, how fast, and when (`atMs` is any steady clock in milliseconds).
public struct WatchTogetherPlayerSample: Equatable, Sendable {
    public let isPlaying: Bool
    public let positionSeconds: Double
    public let rate: Double
    public let atMs: Int64

    public init(isPlaying: Bool, positionSeconds: Double, rate: Double, atMs: Int64) {
        self.isPlaying = isPlaying
        self.positionSeconds = positionSeconds
        self.rate = rate
        self.atMs = atMs
    }
}

/// What this person just did to their own player that the room should hear about.
public struct WatchTogetherLocalAction: Equatable, Sendable {
    public let action: String
    public let positionSeconds: Double
    public let rate: Double

    public init(action: String, positionSeconds: Double, rate: Double) {
        self.action = action
        self.positionSeconds = positionSeconds
        self.rate = rate
    }
}

/// Tells "this person paused, played, jumped or changed the speed" apart from "the player did that because the room told it to".
/// Anyone may pause or seek, so a person's own action goes to the room; what the room itself caused never echoes back. Feed it a
/// sample each look and call `applied` whenever the app changes the player itself.
public struct WatchTogetherLocalActionDetector: Sendable {
    /// After the app moves the player, the player settles for this long before its movement counts as the person's own.
    public static let quietAfterApplyMs: Int64 = 2_000
    /// A position this far from where playing would have taken it is a jump the person made (a drag on the timeline, a skip).
    public static let jumpSeconds = 2.5

    private static let rateTolerance = 0.01

    private var last: WatchTogetherPlayerSample?
    private var quietUntilMs = Int64.min

    public init() {}

    /// Forget everything (a new title or a new room starts from what the player shows next).
    public mutating func reset() {
        last = nil
        quietUntilMs = Int64.min
    }

    /// The app changed the player itself: take the new state as the starting point and ignore its settling.
    public mutating func applied(_ now: WatchTogetherPlayerSample) {
        last = now
        quietUntilMs = now.atMs + Self.quietAfterApplyMs
    }

    public mutating func observe(_ sample: WatchTogetherPlayerSample) -> WatchTogetherLocalAction? {
        let before = last
        last = sample
        guard let before, sample.atMs >= quietUntilMs else { return nil }

        if before.isPlaying != sample.isPlaying {
            let action = sample.isPlaying ? WatchTogetherControlActions.play : WatchTogetherControlActions.pause
            return WatchTogetherLocalAction(action: action, positionSeconds: sample.positionSeconds, rate: sample.rate)
        }

        let elapsedSeconds = Double(sample.atMs - before.atMs) / 1000
        let expected = before.positionSeconds + (before.isPlaying ? elapsedSeconds * before.rate : 0)
        if abs(sample.positionSeconds - expected) > Self.jumpSeconds {
            return WatchTogetherLocalAction(action: WatchTogetherControlActions.seek, positionSeconds: sample.positionSeconds, rate: sample.rate)
        }

        if abs(sample.rate - before.rate) > Self.rateTolerance {
            return WatchTogetherLocalAction(action: WatchTogetherControlActions.speed, positionSeconds: sample.positionSeconds, rate: sample.rate)
        }

        return nil
    }
}

/// The plain sentences of Watch Together on the apps, in the Dashboard's own words.
public enum WatchTogetherWording {
    public static let join = "Join"
    public static let notNow = "Not now"
    public static let leave = "Leave"
    public static let close = "Close"
    public static let together = "Together"
    public static let watchTogether = "Watch together"
    public static let catchingUp = "Catching up"
    public static let sessionEnded = "The session ended."
    public static let notInSession = "You are not in a session."
    public static let unreachable = "Library could not reach your server, so Watch together is not available right now."
    public static let slowConnection =
        "Your connection is slower than everyone else's, so the room is no longer waiting for you. A lower quality in Settings will help you keep up."
    /// The Apple TV's one way out of a room: a tool in the player's row (a television has no Leave button to point at).
    public static let leaveTool = "Leave Watch together"

    /// Shown for an invitation whose title the app cannot name yet.
    public static let fallbackTitle = "A film or episode from this Library"

    /// "Maya paused" stays on screen this long.
    public static let actionShownMs: Int64 = 3_000

    /// A line about the room (it ended, a join was refused) stays on a television this long: it has no Close button to press.
    public static let tvNoticeShownMs: Int64 = 8_000

    public static func inviteLine(_ hostName: String) -> String {
        let trimmed = hostName.trimmingCharacters(in: .whitespacesAndNewlines)
        return "\(trimmed.isEmpty ? "Someone" : trimmed) invited you to watch together"
    }

    /// "Maya paused", "Jordan jumped to another place"; nil for an action this app has no words for.
    public static func actionLabel(_ action: WatchTogetherLastAction) -> String? {
        let trimmed = action.displayName.trimmingCharacters(in: .whitespacesAndNewlines)
        let who = trimmed.isEmpty ? "Someone" : trimmed
        switch action.action {
        case WatchTogetherControlActions.pause: return "\(who) paused"
        case WatchTogetherControlActions.play: return "\(who) pressed play"
        case WatchTogetherControlActions.seek: return "\(who) jumped to another place"
        case WatchTogetherControlActions.speed: return "\(who) changed the speed"
        case WatchTogetherControlActions.changeTitle: return "\(who) chose something else to watch"
        default: return nil
        }
    }
}

// MARK: What a screen draws of the room

/// The small "who is here" strip over the video: a "Together" badge, everyone in the room, who just paused or jumped (for three
/// seconds), a quiet "Catching up", the plain note for a connection that cannot keep up, and any one-line note.
public struct WatchTogetherStrip: Equatable, Sendable {
    /// Everyone in the room (at most `WatchTogetherStripLogic.maxMembers`); empty once the person has left.
    public let members: [WatchTogetherMember]
    public let inRoom: Bool
    public let notes: [String]
    public let notice: String?

    /// "Maya, Jordan, Sam": the names, for a screen that has no room to draw a round letter for each.
    public var membersLine: String { members.map(\.displayName).joined(separator: ", ") }
}

public enum WatchTogetherStripLogic {
    public static let maxMembers = 6

    /// Nil when there is nothing to draw: no room and no note about one.
    public static func strip(_ state: WatchTogetherRoomState) -> WatchTogetherStrip? {
        guard state.session != nil || state.notice != nil else { return nil }
        var notes: [String] = []
        if let label = state.actionLabel { notes.append(label) }
        if state.catchingUp { notes.append(WatchTogetherWording.catchingUp) }
        if state.suggestLowerQuality { notes.append(WatchTogetherWording.slowConnection) }
        return WatchTogetherStrip(
            members: Array((state.session?.members ?? []).prefix(maxMembers)),
            inRoom: state.session != nil,
            notes: state.session == nil ? [] : notes,
            notice: state.notice
        )
    }

    /// What VoiceOver says for a member's round letter.
    public static func memberLabel(_ member: WatchTogetherMember) -> String {
        member.isHost ? "\(member.displayName), host" : member.displayName
    }
}

public enum WatchTogetherAvatar {
    /// The red, green and blue (0 to 1) of an `#RRGGBB` colour; nil for anything else, so a screen falls back to the app's own purple.
    public static func rgb(_ hex: String?) -> (red: Double, green: Double, blue: Double)? {
        guard var text = hex?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty else { return nil }
        if text.hasPrefix("#") { text.removeFirst() }
        guard text.count == 6, let value = UInt32(text, radix: 16) else { return nil }
        return (
            Double((value >> 16) & 0xFF) / 255,
            Double((value >> 8) & 0xFF) / 255,
            Double(value & 0xFF) / 255
        )
    }
}
