import Foundation

// The television's side panels as plain data (player controls contract, "Televisions"; Android TV's `TvPlayerPanels.kt`):
// each builder turns what the player knows into a header, a body and a footer in the contract's words, and one key
// reducer moves focus over any of them. The screen only draws a panel. Nothing here has to be typed: there is no note
// field and no search box on a television (renaming a bookmark opens the system keyboard).

/// One choice inside a row (the buttons of a bookmark) or inside a segment (Mine, Global).
public struct TVChoice: Equatable, Sendable {
    public let key: String
    public let label: String
    public init(_ key: String, _ label: String) {
        self.key = key
        self.label = label
    }
}

/// One row. `actions` are buttons at its right that Right reaches; `adjustable` rows change with Left and Right (the
/// fine speed, the Season); `primary` is the full-width purple button.
public struct TVRow: Equatable, Sendable {
    public var key: String
    public var title: String
    public var detail: String?
    public var trailing: String?
    public var chip: String?
    public var checked: Bool
    public var imagePath: String?
    public var showImage: Bool
    public var actions: [TVChoice]
    public var adjustable: Bool
    public var primary: Bool
    public var current: Bool

    public init(
        _ key: String, _ title: String, detail: String? = nil, trailing: String? = nil, chip: String? = nil,
        checked: Bool = false, imagePath: String? = nil, showImage: Bool = false, actions: [TVChoice] = [],
        adjustable: Bool = false, primary: Bool = false, current: Bool = false
    ) {
        self.key = key
        self.title = title
        self.detail = detail
        self.trailing = trailing
        self.chip = chip
        self.checked = checked
        self.imagePath = imagePath
        self.showImage = showImage
        self.actions = actions
        self.adjustable = adjustable
        self.primary = primary
        self.current = current
    }
}

public enum TVItem: Equatable, Sendable {
    /// A small heading such as "Audio" or "Timeline shows".
    case label(String)
    /// A line of quiet text: an empty state, a hint.
    case note(String)
    /// A fact that cannot be selected (Playback information).
    case info(String, String)
    case row(TVRow)
    /// A two-way choice (Mine | Global, Chapter | Whole book): one focus stop that Left and Right change.
    case segment(key: String, options: [TVChoice], selected: String)
    case toggle(key: String, label: String, on: Bool)
    /// A short code the person must read from the sofa (the Watch Together chat's device sign-in, spec watch-together-v5 D38). Cannot be selected.
    case code(String)

    /// Nil for something that cannot take focus.
    public var focusKey: String? {
        switch self {
        case .row(let row): row.key
        case .segment(let key, _, _), .toggle(let key, _, _): key
        default: nil
        }
    }
}

public struct TVPanel: Equatable, Sendable {
    public let id: TVPanelID
    public let title: String
    /// The back arrow of a nested view.
    public var back = false
    public var body: [TVItem] = []
    public var footer: [TVItem] = []
    /// The row focus starts on.
    public var focusKey: String?

    public init(id: TVPanelID, title: String, back: Bool = false, body: [TVItem] = [], footer: [TVItem] = [], focusKey: String? = nil) {
        self.id = id
        self.title = title
        self.back = back
        self.body = body
        self.footer = footer
        self.focusKey = focusKey
    }

    /// The items that take focus, body first and then the footer.
    public var focusable: [TVItem] { (body + footer).filter { $0.focusKey != nil } }

    /// Where focus starts: the `focusKey` row, else the first row, else the header (-1) when nothing can be selected.
    public var initialIndex: Int {
        let items = focusable
        if items.isEmpty { return -1 }
        return items.firstIndex { $0.focusKey == focusKey } ?? 0
    }

    public func focusedKey(_ focus: TVPanelFocus) -> String? {
        let items = focusable
        return focus.index >= 0 && !items.isEmpty ? items[min(focus.index, items.count - 1)].focusKey : nil
    }
}

/// `index` counts the focusable items (-1 is the header); `sub` is the button at a row's right (or in the header).
public struct TVPanelFocus: Equatable, Sendable {
    public var index: Int
    public var sub: Int
    public init(_ index: Int = 0, _ sub: Int = 0) {
        self.index = index
        self.sub = sub
    }
}

public enum TVPanelEffect: Equatable, Sendable {
    case none
    /// Select on a row (or on one of its action buttons) or a switch.
    case activate(String, action: String? = nil)
    /// Left, Right or Select on a segment picked another option.
    case choose(String, option: String)
    /// Left or Right on an adjustable row.
    case adjust(String, Int)
    /// Left at the edge of the panel: focus returns to the tool row (the panel stays open).
    case leave
}

public enum TVPanelKeys {
    public static let headerBack = "header-back"
    public static let headerClose = "header-close"

    public static func reduce(_ panel: TVPanel, _ focus: TVPanelFocus, _ key: TVKeyAction) -> (TVPanelFocus, TVPanelEffect) {
        let items = panel.focusable
        // Index -1 is the header: the back arrow of a nested view, then Close.
        if focus.index < 0 || items.isEmpty { return header(panel, focus.sub, key, hasItems: !items.isEmpty) }
        let index = min(focus.index, items.count - 1)
        let item = items[index]
        let stay = TVPanelFocus(index)
        switch key {
        case .up:
            return (TVPanelFocus(index - 1), .none)
        case .down:
            return (TVPanelFocus(min(index + 1, items.count - 1)), .none)
        case .select:
            switch item {
            case .row(let row):
                let sub = min(max(focus.sub, 0), row.actions.count)
                let action = sub > 0 ? row.actions[sub - 1].key : nil
                return (TVPanelFocus(index, sub), .activate(row.key, action: action))
            case .toggle(let key, _, _):
                return (stay, .activate(key))
            case .segment(let key, let options, let selected):
                // Select moves to the next option, wrapping, so the choice can be made with one key too.
                guard !options.isEmpty else { return (stay, .none) }
                let at = options.firstIndex { $0.key == selected } ?? -1
                return (stay, .choose(key, option: options[(at + 1) % options.count].key))
            default:
                return (focus, .none)
            }
        case .left:
            if case .segment(let key, let options, let selected) = item {
                if let at = options.firstIndex(where: { $0.key == selected }), at > 0 {
                    return (stay, .choose(key, option: options[at - 1].key))
                }
                return (stay, .leave)
            }
            if case .row(let row) = item {
                if focus.sub > 0 { return (TVPanelFocus(index, focus.sub - 1), .none) }
                if row.adjustable { return (stay, .adjust(row.key, -1)) }
            }
            return (stay, .leave)
        case .right:
            if case .segment(let key, let options, let selected) = item {
                if let at = options.firstIndex(where: { $0.key == selected }), at < options.count - 1 {
                    return (stay, .choose(key, option: options[at + 1].key))
                }
                return (stay, .none)
            }
            if case .row(let row) = item {
                if row.adjustable { return (stay, .adjust(row.key, 1)) }
                if focus.sub < row.actions.count { return (TVPanelFocus(index, focus.sub + 1), .none) }
            }
            return (TVPanelFocus(index, focus.sub), .none)
        default:
            return (focus, .none)
        }
    }

    private static func header(_ panel: TVPanel, _ sub: Int, _ key: TVKeyAction, hasItems: Bool) -> (TVPanelFocus, TVPanelEffect) {
        let last = panel.back ? 1 : 0
        let at = min(max(sub, 0), last)
        switch key {
        case .down: return (hasItems ? TVPanelFocus(0) : TVPanelFocus(-1, at), .none)
        case .select: return (TVPanelFocus(-1, at), .activate(panel.back && at == 0 ? headerBack : headerClose))
        case .left: return at > 0 ? (TVPanelFocus(-1, at - 1), .none) : (TVPanelFocus(-1, 0), .leave)
        case .right: return (TVPanelFocus(-1, min(at + 1, last)), .none)
        default: return (TVPanelFocus(-1, at), .none)
        }
    }
}

/// An audio track the player reports, in the panel's words.
public struct TVAudioTrack: Equatable, Sendable {
    public let id: Int
    public let name: String
    public let codec: String?
    public let channels: Int?
    public let selected: Bool
    public let commentary: Bool
    public let described: Bool

    public init(id: Int, name: String, codec: String? = nil, channels: Int? = nil, selected: Bool = false, commentary: Bool = false, described: Bool = false) {
        self.id = id
        self.name = name
        self.codec = codec
        self.channels = channels
        self.selected = selected
        self.commentary = commentary
        self.described = described
    }
}

/// What the Episodes panel knows about the video in play.
public struct TVPlayingNow: Equatable, Sendable {
    public let assetID: UUID
    public let playing: Bool
    public let position: Double
    public let duration: Double?
    public init(assetID: UUID, playing: Bool, position: Double, duration: Double?) {
        self.assetID = assetID
        self.playing = playing
        self.position = position
        self.duration = duration
    }
}

public enum TVPanels {
    public static let close = "Close"
    public static let edit = "Edit"
    public static let delete = "Delete"
    public static let keep = "Keep"
    public static let changesSaved = "Changes saved automatically"
    public static let resetAppearance = "Reset to default"
    public static let resetPreferences = "Reset playback preferences"
    public static let updatingLyrics = "Updating lyrics…"

    // MARK: Episodes and Lessons

    public static func episodeRow(_ episode: ShowEpisode, now: TVPlayingNow, next: UUID?) -> TVRow {
        let current = episode.assetID == now.assetID
        return TVRow(
            "ep:\(episode.assetID.uuidString)",
            PlayerText.join([episode.number.map(String.init), episode.title]) ?? episode.title,
            detail: EpisodePanel.detail(
                episode, currentAsset: now.assetID, playing: now.playing, position: now.position, duration: now.duration
            ),
            chip: !current && episode.assetID == next ? "Up next" : nil,
            imagePath: ClientRoutes.serverPicturePath(episode.stillPath),
            showImage: true,
            current: current
        )
    }

    public static func episodes(_ show: ShowEpisodes, season: Int, lessons: Bool, now: TVPlayingNow, autoplay: Bool) -> TVPanel {
        let chosen = show.seasons.isEmpty ? nil : show.seasons[min(max(season, 0), show.seasons.count - 1)]
        let episodes = chosen?.episodes ?? []
        let next = show.neighbours(of: now.assetID).next?.assetID
        var body: [TVItem] = []
        // The Season dropdown is for Episodes only; Left and Right (or Select) change the Season.
        if lessons {
            if chosen != nil { body.append(.note(EpisodePanel.count(episodes.count, lessons: true))) }
        } else if let chosen {
            let many = show.seasons.count > 1
            body.append(.row(TVRow(
                "season", chosen.title + (many ? " ▾" : ""),
                trailing: EpisodePanel.count(episodes.count, lessons: false), adjustable: many
            )))
        }
        body += episodes.map { .row(episodeRow($0, now: now, next: next)) }
        let current = episodes.first { $0.assetID == now.assetID } ?? episodes.first
        return TVPanel(
            id: .episodes,
            title: lessons ? "Lessons" : "Episodes",
            body: body,
            footer: [.toggle(key: "autoplay", label: EpisodePanel.autoplay, on: autoplay)],
            focusKey: current.map { "ep:\($0.assetID.uuidString)" }
        )
    }

    // MARK: Audio & subtitles

    private static let codecNames: [String: String] = [
        "eac3": "Dolby Digital Plus", "ec-3": "Dolby Digital Plus", "ac3": "Dolby Digital", "ac-3": "Dolby Digital",
        "truehd": "Dolby TrueHD", "dts": "DTS", "dtshd": "DTS-HD", "aac": "AAC", "mp3": "MP3", "flac": "FLAC",
        "alac": "ALAC", "opus": "Opus", "vorbis": "Vorbis",
    ]

    public static func channelsLabel(_ channels: Int?) -> String? {
        switch channels ?? 0 {
        case 1: "Mono"
        case 2: "Stereo"
        case 6: "5.1"
        case 8: "7.1"
        case let n where n > 0: "\(n) channels"
        default: nil
        }
    }

    /// "Dolby Digital · 5.1": the track's facts under its language.
    public static func audioFacts(_ track: TVAudioTrack) -> String? {
        let codec = track.codec.flatMap { $0.isEmpty ? nil : codecNames[$0.lowercased()] ?? $0.uppercased() }
        return PlayerText.join([codec, channelsLabel(track.channels)])
    }

    public static func audioName(_ track: TVAudioTrack) -> String {
        let mark = track.commentary ? "Director commentary" : track.described ? "Audio description" : nil
        // The system's own name may already say it.
        guard let mark, !track.name.localizedCaseInsensitiveContains(mark) else { return track.name }
        return PlayerText.join([track.name, mark]) ?? track.name
    }

    /// Audio rows (only when there are several tracks; commentary and audio description last), then Subtitles starting
    /// with Off, and the footer rows Subtitle appearance and (only when a source is ready and the profile may use it)
    /// Find subtitles….
    public static func audioSubtitles(
        audio: [TVAudioTrack], subtitles: [PlayerSubtitleTrack], selectedSubtitle: Int?, canFind: Bool
    ) -> TVPanel {
        var body: [TVItem] = []
        if audio.count > 1 {
            body.append(.label("Audio"))
            let plain = audio.filter { !$0.commentary && !$0.described }
            let others = audio.filter { $0.commentary || $0.described }
            body += (plain + others).map {
                .row(TVRow("audio:\($0.id)", audioName($0), detail: audioFacts($0), checked: $0.selected))
            }
        }
        body.append(.label("Subtitles"))
        // A picture track cannot be switched on here, so it is not listed (the "browser" words are TV web only).
        let usable = subtitles.indices.filter { subtitles[$0].deliveryUrl != nil }
        let on = selectedSubtitle.flatMap { usable.contains($0) ? $0 : nil }
        body.append(.row(TVRow("sub:off", "Off", checked: on == nil)))
        body += usable.map { .row(TVRow("sub:\($0)", subtitles[$0].rowName, checked: on == $0)) }
        var footer: [TVItem] = [.row(TVRow("appearance", "Subtitle appearance", trailing: "›"))]
        if canFind { footer.append(.row(TVRow("find", FindAnotherWording.findSubtitlesEntry, trailing: "›"))) }
        return TVPanel(
            id: .audioSubtitles, title: "Audio & subtitles", body: body, footer: footer,
            focusKey: on.map { "sub:\($0)" } ?? "sub:off"
        )
    }

    public static func subtitleAppearance(style: String, background: String) -> TVPanel {
        var body: [TVItem] = [.label("Style")]
        body += SubtitleAppearance.styles.map { .row(TVRow("style:\($0)", $0, checked: $0 == style)) }
        body.append(.label("Background"))
        body += SubtitleAppearance.backgrounds.map { .row(TVRow("background:\($0)", $0, checked: $0 == background)) }
        body.append(.note(changesSaved))
        return TVPanel(
            id: .subtitleAppearance, title: "Subtitle appearance", back: true, body: body,
            footer: [.row(TVRow("reset-appearance", resetAppearance))], focusKey: "style:\(style)"
        )
    }

    // MARK: Bookmarks

    /// Mine | Global (Mine first and the default; the choice shows only when a Global set exists), "Bookmark at 7:42",
    /// then the rows in time order. A row of your own has Edit (the system keyboard) and Delete, which asks once.
    public static func bookmarks(
        _ items: [PlayerBookmark], tab: BookmarkTab, position: Double, loaded: Bool, failed: Bool,
        confirmDelete: UUID?, ticksOn: Bool
    ) -> TVPanel {
        let list = BookmarkRules.list(items, tab: tab, query: "", loaded: loaded)
        var body: [TVItem] = []
        if list.showChoice {
            body.append(.segment(
                key: "tab", options: [TVChoice("mine", list.mineLabel), TVChoice("global", list.globalLabel)],
                selected: list.shown == .global ? "global" : "mine"
            ))
        }
        body.append(.row(TVRow("add", BookmarkRules.bookmarkAt(position), primary: true)))
        if failed { body.append(.note(BookmarkRules.couldNotSave)) }
        if list.rows.isEmpty {
            // Only Global can be empty while it is the choice shown; its words differ from Mine's.
            if loaded { body.append(.note(list.shown == .global ? "No Global bookmarks on this title yet" : "No bookmarks of yours yet")) }
        } else {
            body += list.rows.map { row in
                let actions: [TVChoice] = !row.canChange ? []
                    : confirmDelete == row.id ? [TVChoice("delete-yes", delete), TVChoice("delete-keep", keep)]
                    : [TVChoice("edit", edit), TVChoice("delete", delete)]
                return .row(TVRow(
                    "bm:\(row.id.uuidString)", row.time, detail: PlayerText.join([row.words, row.byline]),
                    imagePath: ClientRoutes.serverPicturePath(row.bookmark.frameUrl), showImage: true, actions: actions
                ))
            }
            body.append(.note(BookmarkRules.hint))
        }
        return TVPanel(
            id: .bookmarks, title: BookmarkRules.title, body: body,
            footer: [.toggle(key: "ticks", label: BookmarkRules.showOnTimeline, on: ticksOn)], focusKey: "add"
        )
    }

    // MARK: Playback settings

    public static func playbackSettings(speed: Double, skip: SkipSeconds) -> TVPanel {
        TVPanel(
            id: .playbackSettings,
            title: "Playback settings",
            body: [
                .row(TVRow("speed", "Playback speed", trailing: "\(PlaybackSpeed.label(speed)) ›")),
                .row(TVRow("skip-back", "Skip back", trailing: "\(skip.back) s ›")),
                .row(TVRow("skip-forward", "Skip forward", trailing: "\(skip.forward) s ›")),
                .row(TVRow("info", "Playback information", trailing: "›")),
            ],
            footer: [.row(TVRow("reset-preferences", resetPreferences))],
            focusKey: "speed"
        )
    }

    /// The presets (ticked only when the speed equals one) and a fine row that Left and Right step by 0.05.
    public static func speed(_ speed: Double) -> TVPanel {
        var body: [TVItem] = [
            .label(PlaybackSpeed.currentSpeed),
            .row(TVRow("speed-fine", PlaybackSpeed.label(speed), trailing: "◂ ▸", adjustable: true)),
        ]
        body += PlaybackSpeed.presets.map {
            .row(TVRow("preset:\($0)", PlaybackSpeed.label($0), checked: PlaybackSpeed.isTicked($0, speed: speed)))
        }
        return TVPanel(
            id: .speed, title: "Playback speed", back: true, body: body,
            footer: [.row(TVRow("reset-speed", PlaybackSpeed.reset))], focusKey: "speed-fine"
        )
    }

    public static func skipChoices(forward: Bool, current: Int) -> TVPanel {
        TVPanel(
            id: forward ? .skipForward : .skipBack,
            title: forward ? "Skip forward" : "Skip back",
            back: true,
            body: PlayerSettingsRules.skipChoices(forward: forward, audio: false).map {
                .row(TVRow("seconds:\($0)", "\($0) s", checked: $0 == current))
            },
            focusKey: "seconds:\(current)"
        )
    }

    public static func playbackInformation(_ lines: [(String, String)]) -> TVPanel {
        TVPanel(
            id: .playbackInformation, title: "Playback information", back: true,
            body: lines.map { .info($0.0, $0.1) }
        )
    }

    // MARK: Chapters and Lyrics

    public static func chapters(_ chapters: [PlayerChapter], position: Double, duration: Double?, wholeBook: Bool) -> TVPanel {
        var body: [TVItem] = []
        if let identity = ChapterPanel.identity(chapters, position: position, duration: duration) {
            body += [.label(identity.0), .note(identity.1)]
        }
        let rows = ChapterPanel.rows(chapters, position: position, duration: duration)
        body += rows.map { .row(TVRow("ch:\($0.id)", $0.title, detail: $0.detail, checked: $0.finished, current: $0.current)) }
        body.append(.note(ChapterPanel.hint))
        return TVPanel(
            id: .chapters,
            title: "Chapters",
            body: body,
            footer: [
                .label(ChapterPanel.timelineShows),
                .segment(
                    key: "timeline",
                    options: [TVChoice("chapter", ChapterPanel.chapter), TVChoice("book", ChapterPanel.wholeBook)],
                    selected: wholeBook ? "book" : "chapter"
                ),
            ],
            focusKey: "ch:\(Chapters.index(chapters, position: position))"
        )
    }

    /// The lines follow the song by themselves; the one thing to select is the footer, shown only when a lyrics source
    /// is ready: "Find lyrics" while there are none, else "Find another".
    public static func lyrics(hasLyrics: Bool, canFind: Bool) -> TVPanel {
        let label = hasLyrics ? FindAnotherWording.findAnotherEntry : FindAnotherWording.findLyricsEntry
        return TVPanel(
            id: .lyrics, title: Lyrics.heading,
            footer: canFind ? [.row(TVRow("find", label, trailing: "›"))] : [],
            focusKey: "find"
        )
    }
}
