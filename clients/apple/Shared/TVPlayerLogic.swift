import Foundation

// The television player's rules without a screen (player controls contract, "Televisions"; the same decisions as the
// Android TV app's `TvPlayerLogic.kt`): the remote's key map, where focus is on the controls, which tools show and which
// panel each opens, and when the overlay hides. The transport row, skips, speeds and lines of text are the rules the
// phone player uses (`PlayerControls`, `TransportRules`, `PlaybackSpeed`, `PlayerText`).

// MARK: The remote

public enum TVKeyAction: CaseIterable, Sendable {
    case up, down, left, right, select, back, playPause, play, pause, rewind, fastForward, stop

    /// A held arrow or skip key repeats; Select, Back and Play/Pause act once per press.
    public var repeats: Bool {
        switch self {
        case .up, .down, .left, .right, .rewind, .fastForward: true
        default: false
        }
    }
}

/// What a key makes the player do. `move` is the normal focus movement and Select on the focused control.
public enum TVKeyEffect: Equatable, Sendable {
    case move, showOverlay, hideOverlay, closePanel, panelBack, skipBack, skipForward, togglePlay, play, pause
    case cancelEndCard, closePlayer
}

/// Where the focus is on the player.
public enum TVZone: Equatable, Sendable {
    case timeline, transport, tools, panel
}

public struct TVKeyState: Equatable, Sendable {
    public var overlayVisible: Bool
    public var panelOpen: Bool
    /// True inside a nested view of a panel (Subtitle appearance, Playback speed ...).
    public var panelNested: Bool
    public var endCard: Bool
    public var zone: TVZone

    public init(
        overlayVisible: Bool, panelOpen: Bool = false, panelNested: Bool = false, endCard: Bool = false,
        zone: TVZone = .transport
    ) {
        self.overlayVisible = overlayVisible
        self.panelOpen = panelOpen
        self.panelNested = panelNested
        self.endCard = endCard
        self.zone = zone
    }
}

public enum TVKeyMap {
    /// The contract's tv-keys table. Any key shows the overlay (a first key press on a hidden overlay only shows it);
    /// Left and Right with the timeline focused skip by the profile's seconds; Rewind and Fast-forward are the Skip back
    /// and Skip forward actions; Back closes the open side panel first (a nested view goes up one level), then hides the
    /// overlay, then leaves.
    public static func effect(_ state: TVKeyState, _ action: TVKeyAction) -> TVKeyEffect {
        if state.endCard {
            // The card owns Back (unless a panel is open: that closes first) and the arrows. Play, Pause, Rewind and
            // Fast-forward work as on any other screen.
            switch action {
            case .back where !state.panelOpen: return .cancelEndCard
            case .up, .down, .left, .right, .select: return .move
            default: break
            }
        }
        switch action {
        case .back:
            if state.panelOpen { return state.panelNested ? .panelBack : .closePanel }
            return state.overlayVisible ? .hideOverlay : .closePlayer
        case .stop: return .closePlayer
        case .rewind: return .skipBack
        case .fastForward: return .skipForward
        case .playPause: return .togglePlay
        case .play: return .play
        case .pause: return .pause
        default: break
        }
        if !state.overlayVisible { return .showOverlay }
        if state.zone == .timeline && (action == .left || action == .right) {
            return action == .left ? .skipBack : .skipForward
        }
        return .move
    }
}

// MARK: Focus on the controls

/// Where focus is on the controls overlay: the timeline, the transport row or the tool row.
public struct TVFocus: Equatable, Sendable {
    public var zone: TVZone
    public var transportIndex: Int
    public var toolIndex: Int
    public var panelOpen: Bool

    public init(zone: TVZone = .transport, transportIndex: Int = TVPlayerLogic.playIndex, toolIndex: Int = 0, panelOpen: Bool = false) {
        self.zone = zone
        self.transportIndex = transportIndex
        self.toolIndex = toolIndex
        self.panelOpen = panelOpen
    }

    /// A late episode list can insert a tool before the focused one. Keep Select on the same action.
    public func kept(transportCount: Int, previousTools: [PlayerControl], tools: [PlayerControl], panelOpen: Bool) -> TVFocus {
        var next = self
        next.transportIndex = min(max(transportIndex, 0), max(transportCount - 1, 0))
        next.toolIndex = min(max(toolIndex, 0), max(tools.count - 1, 0))
        if next.zone == .panel && !panelOpen { next.zone = .tools }
        next.panelOpen = panelOpen
        guard next.zone == .tools else { return next }
        let key = previousTools.indices.contains(toolIndex) ? previousTools[toolIndex].key : nil
        return next.onTool(key, in: tools)
    }

    fileprivate func onTool(_ key: String?, in tools: [PlayerControl]) -> TVFocus {
        if zone == .tools, tools.indices.contains(toolIndex), tools[toolIndex].key == key { return self }
        guard let index = tools.firstIndex(where: { $0.key == key }) else {
            return TVFocus(panelOpen: panelOpen)
        }
        return TVFocus(zone: .tools, transportIndex: transportIndex, toolIndex: index, panelOpen: panelOpen)
    }
}

public enum TVControlsFocus {
    /// Up and Down move between the timeline, the transport row and the tool row; Left and Right move along a row (on the
    /// timeline they skip, which `TVKeyMap` has already decided). With a panel open Right from the last tool reaches the
    /// panel. A dimmed control still takes focus, so focus never jumps.
    public static func move(_ focus: TVFocus, _ key: TVKeyAction, transportCount: Int, toolCount: Int) -> TVFocus {
        var next = focus
        switch (key, focus.zone) {
        case (.up, .tools): next.zone = .transport
        case (.up, .transport): next.zone = .timeline
        case (.down, .timeline): next.zone = .transport
        case (.down, .transport) where toolCount > 0:
            next.zone = .tools
            next.toolIndex = min(max(focus.toolIndex, 0), toolCount - 1)
        case (.left, .transport): next.transportIndex = max(focus.transportIndex - 1, 0)
        case (.left, .tools): next.toolIndex = max(focus.toolIndex - 1, 0)
        case (.right, .transport): next.transportIndex = min(focus.transportIndex + 1, max(transportCount - 1, 0))
        case (.right, .tools):
            if focus.panelOpen && focus.toolIndex >= toolCount - 1 {
                next.zone = .panel
            } else {
                next.toolIndex = min(focus.toolIndex + 1, max(toolCount - 1, 0))
            }
        // Right from the end of the transport row also reaches an open panel.
        default: break
        }
        if key == .right && focus.zone == .transport && focus.panelOpen && focus.transportIndex >= transportCount - 1 {
            next.zone = .panel
        }
        return next
    }

    /// Left keeps the panel open. Back closes it. Both return to the tool that owns the panel.
    public static func leavePanel(_ focus: TVFocus, panel: TVPanelID, tools: [PlayerControl], closing: Bool = false) -> TVFocus {
        var next = focus
        next.panelOpen = !closing
        return next.onTool(panel.tool, in: tools)
    }
}

// MARK: Tools and panels

/// The side panels a tool opens, and the nested views some of them hold.
public enum TVPanelID: Equatable, Sendable {
    case episodes, audioSubtitles, subtitleAppearance, bookmarks, playbackSettings, speed, skipBack, skipForward
    case playbackInformation, lyrics, chapters
    /// Watch Together chat, read only on a television (spec watch-together-v5, WP10).
    case chat

    /// The tool that stays highlighted while the panel (or one of its nested views) is open.
    public var tool: String {
        switch self {
        case .episodes: "episodes"
        case .audioSubtitles, .subtitleAppearance: "audio-subtitles"
        case .bookmarks: "bookmarks"
        case .playbackSettings, .speed, .skipBack, .skipForward, .playbackInformation: "playback-settings"
        case .lyrics: "lyrics"
        case .chapters: "chapters"
        case .chat: TVPanelID.chatTool
        }
    }

    /// The key of the Chat tool in a Watch Together room.
    public static let chatTool = "chat"

    /// The panel one level up from a nested view, or nil at the top of a panel.
    public var parent: TVPanelID? {
        switch self {
        case .subtitleAppearance: .audioSubtitles
        case .speed, .skipBack, .skipForward, .playbackInformation: .playbackSettings
        default: nil
        }
    }

    /// The panel a tool opens.
    public static func of(tool: String) -> TVPanelID? {
        switch tool {
        case "episodes": .episodes
        case "audio-subtitles": .audioSubtitles
        case "bookmarks": .bookmarks
        case "playback-settings": .playbackSettings
        case "lyrics": .lyrics
        case "chapters": .chapters
        case chatTool: .chat
        default: nil
        }
    }
}

public enum TVPlayerLogic {
    /// Project the full item from the current clock, even when the timeline is showing a single chapter.
    public static func finishTime(
        position: Double, duration: Double?, rate: Double, playing: Bool, now: Date = Date()
    ) -> Date? {
        guard playing, let duration, position >= 0, duration > position, rate.isFinite, rate > 0 else { return nil }
        let end = now.addingTimeInterval((duration - position) / rate)
        return end <= .distantFuture ? end : nil
    }

    public static func finishLabel(_ end: Date) -> String {
        let date: Date.FormatStyle.DateStyle = Calendar.current.isDateInToday(end) ? .omitted : .abbreviated
        return "Ends around " + end.formatted(date: date, time: .shortened)
    }

    /// The overlay hides after this long with no input.
    public static let overlayHideSeconds = 5.0
    /// The key of the tool-row entry that leaves a Watch Together room (it acts at once and opens no panel).
    public static let leaveTogetherTool = "together-leave"
    /// Play is third of five for every media; focus starts there.
    public static let playIndex = 2

    /// The television's tool row: the Dashboard's order without Volume (the remote owns it), Fullscreen, Close and
    /// Picture in picture (a television is already full screen). A song has Lyrics, an audiobook Chapters. A tool the
    /// media or the app does not support is absent. Inside a Watch Together room the television follows the room and never picks an
    /// episode itself, so the Episodes tool goes and "Leave Watch together" is added at the end (spec watch-together-v5, WP6).
    public static func tools(
        kind: PlaybackKind, hasEpisodes: Bool, canBookmark: Bool, hasChapters: Bool, inRoom: Bool = false, chat: Bool = false
    ) -> [PlayerControl] {
        switch kind {
        case .music: return [PlayerControl("lyrics", "Lyrics")]
        case .audiobook: return hasChapters ? [PlayerControl("chapters", "Chapters")] : []
        case .episode, .film, .lesson:
            var list: [PlayerControl] = []
            if hasEpisodes && kind != .film && !inRoom {
                list.append(PlayerControl("episodes", kind == .lesson ? "Lessons" : "Episodes"))
            }
            list.append(PlayerControl("audio-subtitles", "Audio & subtitles"))
            if canBookmark { list.append(PlayerControl("bookmarks", "Bookmarks")) }
            list.append(PlayerControl("playback-settings", "Playback settings"))
            // Chat sits before Leave, and only where the Engine says this television can chat (paired with Tuvima ID, plan in place).
            if inRoom && chat { list.append(PlayerControl(TVPanelID.chatTool, WatchTogetherChatWording.chatLabel)) }
            if inRoom { list.append(PlayerControl(leaveTogetherTool, WatchTogetherWording.leaveTool)) }
            return list
        }
    }

    /// The paused details show while paused, with no panel open (they come back when it closes) and no end card.
    public static func pausedDetailsVisible(paused: Bool, panelOpen: Bool, endCard: Bool) -> Bool {
        paused && !panelOpen && !endCard
    }

    /// The overlay never hides while a panel, the Find another window or the end card is open, while paused, or on a
    /// Now playing screen.
    public static func overlayMayHide(kind: PlaybackKind, paused: Bool, panelOpen: Bool, finderOpen: Bool, endCard: Bool) -> Bool {
        kind.isVideo && !paused && !panelOpen && !finderOpen && !endCard
    }

    /// The end card's two buttons: 0 is Cancel, 1 is Play now (focused first). Left and Right move between them.
    public static func endCardFocus(_ current: Int, _ key: TVKeyAction) -> Int {
        switch key {
        case .left: 0
        case .right: 1
        default: current
        }
    }

    public static let endCardPlayNow = 1

    /// The Playback speed presets as the contract lists them, and the fine step Left and Right take.
    public static func steppedSpeed(_ speed: Double, by direction: Int) -> Double {
        PlaybackSpeed.clamp(PlaybackSpeed.clamp(speed) + (direction < 0 ? -PlaybackSpeed.step : PlaybackSpeed.step))
    }
}

/// A Play/Pause press can arrive twice, as a remote press and as the system's media command. Presses closer together
/// than this count once.
public struct TVRemoteDebounce: Sendable {
    public static let window = 0.35
    private var lastToggle: Double?
    private var lastSource: String?

    public init() {}

    /// True when this Play/Pause should act. `source` names where it came from.
    public mutating func accept(source: String, at time: Double) -> Bool {
        if let lastToggle, let lastSource, lastSource != source, time - lastToggle < Self.window { return false }
        lastToggle = time
        lastSource = source
        return true
    }
}
