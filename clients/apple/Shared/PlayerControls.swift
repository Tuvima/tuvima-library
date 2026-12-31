import Foundation

// The players' rules without a screen (player controls contract, clients/contracts/v1/player-controls.md): which
// buttons show per media and in what order, what Previous, Next and the skips do, the speeds, the lines of text and
// what a person's choices on this device are. Every fixed word is the contract's, and the decisions are the Android
// phone app's. Kept platform free so CarPlay and Apple TV read the same rules.

/// One button of a transport row, a tool row or the mini player.
public struct PlayerControl: Equatable, Identifiable, Sendable {
    public var id: String { key }
    public let key: String
    public let label: String
    /// It cannot act right now: dimmed in place, never left out.
    public let dimmed: Bool
    /// The purple state of Shuffle and Repeat.
    public let selected: Bool
    /// The number inside a skip button.
    public let seconds: Int?
    /// The speed on the Speed chip ("1.25×") or the time left on the Sleep timer.
    public let badge: String?

    public init(_ key: String, _ label: String, dimmed: Bool = false, selected: Bool = false, seconds: Int? = nil, badge: String? = nil) {
        self.key = key
        self.label = label
        self.dimmed = dimmed
        self.selected = selected
        self.seconds = seconds
        self.badge = badge
    }
}

public enum RepeatChoice: String, Codable, Sendable, CaseIterable {
    case off, all, one

    /// The order one press goes through.
    public var next: RepeatChoice {
        switch self {
        case .off: .all
        case .all: .one
        case .one: .off
        }
    }

    public var label: String {
        switch self {
        case .off: "Repeat off"
        case .all: "Repeat all"
        case .one: "Repeat one"
        }
    }
}

public struct SkipSeconds: Equatable, Sendable {
    public let back: Int
    public let forward: Int
    public init(back: Int, forward: Int) {
        self.back = back
        self.forward = forward
    }
}

public extension PlaybackKind {
    var isVideo: Bool { self == .episode || self == .film || self == .lesson }

    /// The Engine's media type (or a Details entity type) and whether the title belongs to a show. A song or a book is
    /// never a video.
    static func of(mediaType: String?, hasShow: Bool = false) -> PlaybackKind {
        let type = (mediaType ?? "").trimmingCharacters(in: .whitespaces).lowercased()
        if type.contains("audiobook") { return .audiobook }
        if type.contains("music") || type.contains("song") || type.contains("track") { return .music }
        if type == "video" || type == "videos" { return .lesson }
        if hasShow || type == "tv" || type.contains("episode") || type.contains("tvshow") || type.contains("tvseason") { return .episode }
        return .film
    }
}

public enum PlayerWords {
    public static let play = "Play"
    public static let pause = "Pause"
    public static let nowPlaying = "Now playing"
    public static let playingFrom = "Playing from"
    public static let preparingVideo = "Getting your video ready"
    public static let playOnAnotherDevice = "Play on another device"
    public static let airPlay = "AirPlay"
    public static let notSwitchable = "Not switchable in this browser"
    public static let notInDownload = "Not included in this download."
    public static let separator = " · "

    /// The top line of the expanded player.
    public static func playingFrom(_ source: String?) -> String? {
        guard let name = source?.trimmingCharacters(in: .whitespaces), !name.isEmpty else { return nil }
        return "\(playingFrom) \(name)"
    }
}

public enum PlayerControls {
    /// Seconds in which Previous in music restarts the song instead of going to the one before
    /// (`music_previous_restart_seconds`).
    public static let musicRestartSeconds = 3.0

    private static func playPause(_ playing: Bool) -> PlayerControl {
        PlayerControl("play-pause", playing ? PlayerWords.pause : PlayerWords.play)
    }

    /// The five transport buttons of the contract's transport tables, in order.
    public static func transport(
        kind: PlaybackKind,
        skip: SkipSeconds,
        playing: Bool,
        canPrevious: Bool,
        canNext: Bool,
        shuffle: Bool = false,
        repeatChoice: RepeatChoice = .off
    ) -> [PlayerControl] {
        let play = playPause(playing)
        if kind == .music {
            return [
                PlayerControl("shuffle", "Shuffle", selected: shuffle),
                PlayerControl("previous", "Previous track", dimmed: !canPrevious),
                play,
                PlayerControl("next", "Next track", dimmed: !canNext),
                PlayerControl("repeat", "Repeat", selected: repeatChoice != .off),
            ]
        }
        let names: (String, String) = switch kind {
        case .audiobook: ("Previous chapter", "Next chapter")
        case .episode: ("Previous episode", "Next episode")
        default: ("Previous", "Next")
        }
        return [
            PlayerControl("previous", names.0, dimmed: !canPrevious),
            PlayerControl("skip-back", "Skip back \(skip.back) s", seconds: skip.back),
            play,
            PlayerControl("skip-forward", "Skip forward \(skip.forward) s", seconds: skip.forward),
            PlayerControl("next", names.1, dimmed: !canNext),
        ]
    }

    /// The 56 point mini player: Play and Next track (music), Play and Skip forward (audiobook), Play (video).
    public static func miniBar(kind: PlaybackKind, skip: SkipSeconds, playing: Bool, canNext: Bool) -> [PlayerControl] {
        switch kind {
        case .music:
            return [playPause(playing), PlayerControl("next", "Next track", dimmed: !canNext)]
        case .audiobook:
            return [playPause(playing), PlayerControl("skip-forward", "Skip forward \(skip.forward) s", seconds: skip.forward)]
        default:
            return [playPause(playing)]
        }
    }

    /// The bottom row of Now playing and the tool row of the video player. Music follows mock sheet screen 2 (Shuffle
    /// and Repeat sit in the transport row there): Lyrics and Queue, with the AirPlay button drawn after them by the
    /// screen. A tool the media cannot offer is absent. The phone's video screen is already full screen, so there is
    /// no Fullscreen.
    public static func tools(
        kind: PlaybackKind,
        hasChapters: Bool = false,
        hasEpisodes: Bool = false,
        canBookmark: Bool = false,
        speed: Double = 1,
        sleepBadge: String? = nil
    ) -> [PlayerControl] {
        switch kind {
        case .music:
            return [PlayerControl("lyrics", "Lyrics"), PlayerControl("queue", "Queue"), PlayerControl("history", "History")]
        case .audiobook:
            var list: [PlayerControl] = []
            if hasChapters { list.append(PlayerControl("chapters", "Chapters")) }
            list.append(PlayerControl("speed", "Playback speed", badge: PlaybackSpeed.label(speed)))
            list.append(PlayerControl("sleep-timer", "Sleep timer", selected: sleepBadge != nil, badge: sleepBadge))
            if canBookmark { list.append(PlayerControl("bookmarks", "Bookmarks")) }
            return list
        case .episode, .film, .lesson:
            var list = [PlayerControl("audio-subtitles", "Audio & subtitles")]
            if hasEpisodes && kind != .film {
                list.append(PlayerControl("episodes", kind == .lesson ? "Lessons" : "Episodes"))
            }
            if canBookmark { list.append(PlayerControl("bookmarks", "Bookmarks")) }
            return list
        }
    }

    /// The "..." menu. Music: Playback settings (music has no bookmarks: the Engine refuses them). An audiobook:
    /// Playback settings (Bookmarks is already a tool). Video: Playback settings and, where the device can, Picture in
    /// picture.
    public static func menu(kind: PlaybackKind, canPictureInPicture: Bool = false) -> [PlayerControl] {
        var rows = [PlayerControl("playback-settings", "Playback settings")]
        if kind.isVideo && canPictureInPicture {
            rows.append(PlayerControl("picture-in-picture", "Picture in picture"))
        }
        return rows
    }

    /// Bookmarks hang on a work and music has none.
    public static func canBookmark(kind: PlaybackKind, workID: UUID?) -> Bool { kind != .music && workID != nil }
}

// MARK: Previous, Next and skips

/// What one press of Previous, Next or a skip asks the player to do.
public enum TransportStep: Equatable, Sendable {
    case nothing
    /// Go to this moment of the file in play (a restart, a chapter start or a skip).
    case seek(Double)
    case previousItem
    case nextItem
}

public enum TransportRules {
    /// Reduce loud material without boosting a stream above unity or switching gain within an album.
    public static func volume(mode: String?, track: Double?, album: Double?) -> Float {
        let gain = mode == "album" ? album : (mode == "track" ? track : nil)
        guard let gain, gain.isFinite, (-60...0).contains(gain) else { return 1 }
        return Float(pow(10, gain / 20))
    }


    /// Music restarts a song after 3 seconds of play, otherwise goes to the one before; at the start of the queue it
    /// restarts. An audiobook goes by chapter. Video goes to the item before.
    public static func previous(kind: PlaybackKind, position: Double, hasPreviousItem: Bool, chapters: [PlayerChapter]) -> TransportStep {
        switch kind {
        case .audiobook:
            return Chapters.previousStart(chapters, position: position).map { .seek($0) } ?? .nothing
        case .music:
            if chapters.count > 1, Chapters.hasPrevious(chapters, position: position),
               let start = Chapters.previousStart(chapters, position: position) { return .seek(start) }
            if position > PlayerControls.musicRestartSeconds { return .seek(0) }
            return hasPreviousItem ? .previousItem : .seek(0)
        default:
            return hasPreviousItem ? .previousItem : .nothing
        }
    }

    public static func next(kind: PlaybackKind, position: Double, hasNextItem: Bool, chapters: [PlayerChapter]) -> TransportStep {
        if kind == .audiobook {
            return Chapters.nextStart(chapters, position: position).map { .seek($0) } ?? .nothing
        }
        if kind == .music, chapters.count > 1,
           let start = Chapters.nextStart(chapters, position: position) { return .seek(start) }
        return hasNextItem ? .nextItem : .nothing
    }

    public static func canPrevious(kind: PlaybackKind, position: Double, hasPreviousItem: Bool, chapters: [PlayerChapter]) -> Bool {
        switch kind {
        case .audiobook: Chapters.hasPrevious(chapters, position: position)
        case .music: hasPreviousItem || position > PlayerControls.musicRestartSeconds || Chapters.hasPrevious(chapters, position: position)
        default: hasPreviousItem
        }
    }

    public static func canNext(kind: PlaybackKind, position: Double, hasNextItem: Bool, chapters: [PlayerChapter]) -> Bool {
        next(kind: kind, position: position, hasNextItem: hasNextItem, chapters: chapters) != .nothing
    }

    /// A skip kept inside the file (negative goes back).
    public static func skip(position: Double, by delta: Double, duration: Double?) -> Double {
        let target = max(0, position + delta)
        if let duration, duration > 0 { return min(target, duration) }
        return target
    }

    /// Where a streamed item starts: the saved position, or the beginning when it was already (nearly) finished.
    public static func resumeStart(position: Double?, duration: Double?) -> Double {
        guard let position, position > 0 else { return 0 }
        if let duration, duration > 0, position >= duration * 0.95 { return 0 }
        return position
    }
}

// MARK: Speed

public enum PlaybackSpeed {
    public static let presets: [Double] = [0.75, 1, 1.25, 1.5, 2]
    public static let minimum = 0.5
    public static let maximum = 3.0
    public static let step = 0.05
    public static let currentSpeed = "Current speed"
    public static let reset = "Reset to 1×"

    public static func clamp(_ value: Double) -> Double {
        guard value.isFinite, value > 0 else { return 1 }
        return (min(max(value, minimum), maximum) * 100).rounded() / 100
    }

    /// "1×", "1.25×".
    public static func label(_ value: Double) -> String {
        var text = String(format: "%.2f", clamp(value))
        while text.hasSuffix("0") { text.removeLast() }
        if text.hasSuffix(".") { text.removeLast() }
        return "\(text)×"
    }

    /// A preset is ticked only when the speed equals it.
    public static func isTicked(_ preset: Double, speed: Double) -> Bool { abs(preset - clamp(speed)) < 0.0001 }
}

// MARK: The person's preferences and this device's choices

/// The profile's watching and subtitle settings (`GET /devices/current/playback-preferences`, read only).
public struct PlayerPreferences: Decodable, Equatable, Sendable {
    public var audioLanguage: String?
    public var subtitleLanguage: String?
    public var subtitleMode: String?
    public var subtitleSize: String?
    public var subtitleBackground: Bool?
    public var skipBackSeconds: Int?
    public var skipForwardSeconds: Int?
    public var autoplayNextEpisode: Bool?
    public var resumePlayback: Bool?
    public var defaultPlaybackSpeed: Double?

    public init(
        audioLanguage: String? = nil,
        subtitleLanguage: String? = nil,
        subtitleMode: String? = nil,
        subtitleSize: String? = nil,
        subtitleBackground: Bool? = nil,
        skipBackSeconds: Int? = nil,
        skipForwardSeconds: Int? = nil,
        autoplayNextEpisode: Bool? = nil,
        resumePlayback: Bool? = nil,
        defaultPlaybackSpeed: Double? = nil
    ) {
        self.audioLanguage = audioLanguage
        self.subtitleLanguage = subtitleLanguage
        self.subtitleMode = subtitleMode
        self.subtitleSize = subtitleSize
        self.subtitleBackground = subtitleBackground
        self.skipBackSeconds = skipBackSeconds
        self.skipForwardSeconds = skipForwardSeconds
        self.autoplayNextEpisode = autoplayNextEpisode
        self.resumePlayback = resumePlayback
        self.defaultPlaybackSpeed = defaultPlaybackSpeed
    }
}

/// What the phone keeps for each person: the preferences have no write route for apps, so these stay on the device.
public struct PlayerDeviceChoices: Codable, Equatable, Sendable {
    public var skipBack: Int?
    public var skipForward: Int?
    public var autoplay: Bool?
    public var videoSpeed: Double?
    public var audiobookSpeed: Double?
    public var subtitleStyle: String?
    public var subtitleBackground: String?
    public var timelineWholeBook: Bool?
    public var showBookmarksOnTimeline: Bool?
    /// "off", or a subtitle language. Nil until the person picks one.
    public var rememberedSubtitle: String?
    public var repeatChoice: RepeatChoice?

    public init() {}
}

public enum PlayerSettingsRules {
    public static let videoSkipBack = [5, 10, 15, 30]
    public static let videoSkipForward = [10, 15, 30, 60]
    public static let audioSkipBack = [10, 15, 30]
    public static let audioSkipForward = [15, 30, 60]
    public static let defaultSkip = SkipSeconds(back: 10, forward: 30)

    public static func skipChoices(forward: Bool, audio: Bool) -> [Int] {
        if audio { return forward ? audioSkipForward : audioSkipBack }
        return forward ? videoSkipForward : videoSkipBack
    }

    /// This device's choice, else the profile's saved pair, else 10 and 30. Audio moves a saved number it does not
    /// offer to the nearest one it does.
    public static func skip(_ prefs: PlayerPreferences?, _ device: PlayerDeviceChoices, audio: Bool) -> SkipSeconds {
        func whole(_ value: Int?) -> Int? { value.flatMap { (1...600).contains($0) ? $0 : nil } }
        let back = whole(device.skipBack) ?? whole(prefs?.skipBackSeconds) ?? defaultSkip.back
        let forward = whole(device.skipForward) ?? whole(prefs?.skipForwardSeconds) ?? defaultSkip.forward
        guard audio else { return SkipSeconds(back: back, forward: forward) }
        func nearest(_ choices: [Int], _ value: Int) -> Int { choices.min { abs($0 - value) < abs($1 - value) } ?? value }
        return SkipSeconds(back: nearest(audioSkipBack, back), forward: nearest(audioSkipForward, forward))
    }

    public static func autoplay(_ prefs: PlayerPreferences?, _ device: PlayerDeviceChoices) -> Bool {
        device.autoplay ?? prefs?.autoplayNextEpisode ?? true
    }

    /// Music always plays at 1×; a book or a video starts at this device's last choice, else the profile's.
    public static func startSpeed(_ kind: PlaybackKind, _ prefs: PlayerPreferences?, _ device: PlayerDeviceChoices) -> Double {
        if kind == .music { return 1 }
        let chosen = kind == .audiobook ? device.audiobookSpeed : device.videoSpeed
        return PlaybackSpeed.clamp(chosen ?? prefs?.defaultPlaybackSpeed ?? 1)
    }
}

// MARK: Time and lines of text

public enum PlayerText {
    /// "7:42", "1:05:09".
    public static func time(_ seconds: Double) -> String {
        let total = seconds.isFinite && seconds > 0 ? Int(seconds) : 0
        let h = total / 3600, m = (total % 3600) / 60, s = total % 60
        return h > 0 ? String(format: "%d:%02d:%02d", h, m, s) : String(format: "%d:%02d", m, s)
    }

    /// The time left at the right of the timeline, "-14:59"; nothing while the length is not known.
    public static func timeLeft(position: Double, duration: Double?) -> String {
        guard let duration, duration > 0 else { return "" }
        return "-" + time(max(0, duration - position))
    }

    /// A length under an hour reads "22 min", from an hour "1h 52m".
    public static func length(_ seconds: Double?) -> String {
        guard let seconds, seconds > 0 else { return "" }
        let minutes = max(1, Int(seconds / 60))
        return minutes < 60 ? "\(minutes) min" : "\(minutes / 60)h \(minutes % 60)m"
    }

    /// "S1 E1"; a part with no number is left out.
    public static func episodeCode(season: Int?, episode: Int?) -> String? {
        let s = season.flatMap { $0 > 0 ? "S\($0)" : nil }
        let e = episode.flatMap { $0 > 0 ? "E\($0)" : nil }
        let parts = [s, e].compactMap { $0 }
        return parts.isEmpty ? nil : parts.joined(separator: " ")
    }

    public static func join(_ parts: [String?]) -> String? {
        let kept = parts.compactMap { $0?.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        return kept.isEmpty ? nil : kept.joined(separator: PlayerWords.separator)
    }

    /// The one line under a video's title: "S1 E1 · The First Wish · 22 min", "3 · Ball handling · 12 min",
    /// "2019 · 1h 52m".
    public static func videoDetailLine(_ item: PlaybackQueueEntry, title: String, duration: Double?) -> String {
        let length = Self.length(duration)
        let line: String? = switch item.kind {
        case .episode: join([episodeCode(season: item.seasonNumber, episode: item.episodeNumber), title, length])
        case .lesson: join([item.episodeNumber.map(String.init), title, length])
        default: join([item.year, length])
        }
        return line ?? ""
    }
}

// MARK: Chapters

/// A timed chapter from the playback manifest.
public struct PlayerChapter: Codable, Equatable, Sendable {
    public let title: String?
    public let startSeconds: Double
    public let endSeconds: Double?

    public init(title: String?, startSeconds: Double, endSeconds: Double? = nil) {
        self.title = title
        self.startSeconds = startSeconds
        self.endSeconds = endSeconds
    }
}

public struct PlayerTimeline: Equatable, Sendable {
    public let elapsed: String
    public let left: String
    public let fraction: Double
    /// The part of the file the bar covers, so a drag lands in it.
    public let start: Double
    public let end: Double?

    public init(elapsed: String, left: String, fraction: Double, start: Double, end: Double?) {
        self.elapsed = elapsed
        self.left = left
        self.fraction = fraction
        self.start = start
        self.end = end
    }

    public func seconds(at fraction: Double) -> Double {
        guard let end, end > start else { return start }
        return start + min(max(fraction, 0), 1) * (end - start)
    }
}

public enum Chapters {
    /// The chapter in play (the last that has started), 0 when none has.
    public static func index(_ chapters: [PlayerChapter], position: Double) -> Int {
        max(0, chapters.lastIndex { $0.startSeconds <= position + 0.001 } ?? 0)
    }

    public static func end(_ chapters: [PlayerChapter], index: Int, duration: Double?) -> Double? {
        guard chapters.indices.contains(index) else { return nil }
        if let end = chapters[index].endSeconds { return end }
        return chapters.indices.contains(index + 1) ? chapters[index + 1].startSeconds : duration
    }

    public static func name(_ chapters: [PlayerChapter], index: Int) -> String {
        let title = chapters.indices.contains(index) ? chapters[index].title?.trimmingCharacters(in: .whitespaces) : nil
        return (title?.isEmpty == false ? title : nil) ?? "Chapter \(index + 1)"
    }

    /// The chapter name at a position; nil without chapters.
    public static func name(_ chapters: [PlayerChapter], at position: Double) -> String? {
        chapters.isEmpty ? nil : name(chapters, index: index(chapters, position: position))
    }

    /// After a few seconds into a chapter Previous restarts it, otherwise it goes to the one before.
    public static func previousStart(_ chapters: [PlayerChapter], position: Double) -> Double? {
        guard !chapters.isEmpty else { return nil }
        let at = index(chapters, position: position)
        let start = chapters[at].startSeconds
        return position - start > PlayerControls.musicRestartSeconds || at == 0 ? start : chapters[at - 1].startSeconds
    }

    public static func nextStart(_ chapters: [PlayerChapter], position: Double) -> Double? {
        let next = index(chapters, position: position) + 1
        return chapters.indices.contains(next) ? chapters[next].startSeconds : nil
    }

    public static func hasPrevious(_ chapters: [PlayerChapter], position: Double) -> Bool {
        guard !chapters.isEmpty else { return false }
        return index(chapters, position: position) > 0 || position - chapters[0].startSeconds > PlayerControls.musicRestartSeconds
    }

    /// The timeline: the whole file, or the chapter in play (the "Chapter" choice).
    public static func timeline(_ chapters: [PlayerChapter], position: Double, duration: Double?, wholeBook: Bool) -> PlayerTimeline {
        if !wholeBook && !chapters.isEmpty {
            let at = index(chapters, position: position)
            let start = chapters[at].startSeconds
            if let end = end(chapters, index: at, duration: duration), end > start {
                let into = min(max(position - start, 0), end - start)
                return PlayerTimeline(
                    elapsed: PlayerText.time(into),
                    left: PlayerText.timeLeft(position: into, duration: end - start),
                    fraction: into / (end - start),
                    start: start,
                    end: end
                )
            }
        }
        let fraction = duration.map { $0 > 0 ? min(max(position / $0, 0), 1) : 0 } ?? 0
        return PlayerTimeline(
            elapsed: PlayerText.time(position),
            left: PlayerText.timeLeft(position: position, duration: duration),
            fraction: fraction,
            start: 0,
            end: duration
        )
    }
}

/// One row of the Chapters panel.
public struct ChapterRow: Equatable, Identifiable, Sendable {
    public let id: Int
    public let title: String
    public let detail: String?
    public let finished: Bool
    public let current: Bool
    public let startSeconds: Double
}

public enum ChapterPanel {
    public static let timelineShows = "Timeline shows"
    public static let chapter = "Chapter"
    public static let wholeBook = "Whole book"
    public static let hint = "Select a chapter to start listening."

    /// "Chapter 8 of 24" and "Book · 32% complete".
    public static func identity(_ chapters: [PlayerChapter], position: Double, duration: Double?) -> (String, String)? {
        guard !chapters.isEmpty else { return nil }
        let at = Chapters.index(chapters, position: position)
        let percent = duration.map { $0 > 0 ? min(max(Int((position / $0 * 100).rounded()), 0), 100) : 0 } ?? 0
        return ("Chapter \(at + 1) of \(chapters.count)", "Book · \(percent)% complete")
    }

    public static func rows(_ chapters: [PlayerChapter], position: Double, duration: Double?) -> [ChapterRow] {
        let at = Chapters.index(chapters, position: position)
        return chapters.indices.map { i in
            let start = chapters[i].startSeconds
            let end = Chapters.end(chapters, index: i, duration: duration)
            let finished = end.map { position >= $0 } ?? false
            let detail: String?
            if i == at, let end {
                detail = "\(PlayerText.time(position - start)) elapsed · \(PlayerText.time(end - position)) remaining"
            } else if finished {
                detail = "Finished"
            } else {
                detail = end.map { PlayerText.time($0 - start) }
            }
            return ChapterRow(
                id: i, title: Chapters.name(chapters, index: i), detail: detail,
                finished: finished, current: i == at, startSeconds: start
            )
        }
    }
}
