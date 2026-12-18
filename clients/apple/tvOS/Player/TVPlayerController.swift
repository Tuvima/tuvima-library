import AVFoundation
import Combine
import MediaPlayer
import TuvimaCore
import UIKit

/// Everything the player screen draws. The controller replaces it as things change.
struct TVPlayerScreenState: Equatable {
    /// A sentence that replaces the player while there is nothing to play (starting, or a problem).
    var status: String? = "Starting…"
    var kind = PlaybackKind.film
    var title = ""
    var line = ""
    var description = ""
    var rating = ""
    var artworkPath: String?
    var overlayVisible = false
    var focus = TVFocus()
    var transport: [PlayerControl] = []
    var repeatChoice = RepeatChoice.off
    var tools: [PlayerControl] = []
    var selectedTool: String?
    var playing = false
    var finish: String?
    var timeline = PlayerTimeline(elapsed: "0:00", left: "", fraction: 0, start: 0, end: nil)
    var ticks: [Double] = []
    var panel: TVPanel?
    var panelFocus = TVPanelFocus()
    var lyrics = TVLyricsState.loading(nil)
    var lyricIndex: Int?
    var endCard: EndCard?
    var endFocus = TVPlayerLogic.endCardPlayNow
    var endCardImage: String?
    var subtitle: String?
    var subtitleStyle = SubtitleAppearance.styles[0]
    var subtitleBackground = SubtitleAppearance.backgrounds[0]
    var subtitleFraction = 0.0533
    /// The Watch Together room this player is in (or a note about one that just ended); nil when it plays alone.
    var together: WatchTogetherStrip?
    /// The latest few lines of the room's chat, read only (spec watch-together-v5, WP10); empty unless this television joined chat.
    var chatStrip: [String] = []
}

/// Where the Lyrics panel is in reading the song's lyrics.
enum TVLyricsState: Equatable {
    /// With a sentence of its own while new lyrics are read ("Updating lyrics…").
    case loading(String?)
    case none, failed
    case ready(Lyrics)
}

/// The Find another window that is open.
struct TVFindWindowState {
    let model: FindAnotherModel
    let kind: TextTrackKind
    let itemName: String
    var keys: TVFindKeyState
    /// How many lines the words pane has been scrolled down.
    var paneLine = 0
}

/// A bookmark being renamed with the system keyboard.
struct TVRenaming: Identifiable {
    let id: UUID
    let note: String
    var label: String
}

/// The television player. The rules (what each key does, where focus goes, which rows a panel has) are in `TuvimaCore`;
/// this class connects them to `AVPlayer`, the Engine and the system's Now playing card. A television plays one title:
/// an episode moves to the show's next or previous one, and there is no queue.
@MainActor
final class TVPlayerController: ObservableObject {
    @Published private(set) var screen = TVPlayerScreenState()
    @Published var find: TVFindWindowState?
    @Published var renaming: TVRenaming?

    let player = AVPlayer()
    let api: TuvimaAPIClient
    let request: TVPlayRequest
    /// The Watch Together room this player joined; nil when it plays alone (spec watch-together-v5, WP6).
    let room: WatchTogetherRoom?
    /// The room's chat, read only; nil when the television is not in a room or cannot chat.
    let chat: WatchTogetherChat?
    private let onClose: () -> Void

    // What is playing.
    var assetID: UUID
    var kind: PlaybackKind
    var manifest: PlayerManifest?
    var preferences: PlayerPreferences?
    var device = PlayerDeviceChoices()
    var profileID: UUID?
    var detail: TVDetail?
    var show = ShowEpisodes.none
    var showID: UUID?
    var workID: UUID?
    var chapters: [PlayerChapter] = []
    var speed = 1.0
    /// Whether the person wants it playing (Play reads "Pause").
    var wantsPlay = false
    var ended = false
    var problem: String?
    var visible = true

    // The controls and the open panel.
    var overlayVisible = true
    var focus = TVFocus()
    var panelID: TVPanelID?
    var panelFocus = TVPanelFocus()
    var seasonIndex = 0

    // Bookmarks.
    var bookmarks: [PlayerBookmark] = []
    var bookmarkTab = BookmarkTab.mine
    var bookmarksLoaded = false
    var bookmarkFailed = false
    var confirmDelete: UUID?

    // Lyrics.
    var lyrics = TVLyricsState.loading(nil)
    var canFindLyrics = false
    var lyricsGeneration = 0

    // Subtitles and audio.
    var subtitleTracks: [PlayerSubtitleTrack] = []
    var selectedSubtitle: Int?
    var cues: [SubtitleCue] = []
    var audioTracks: [TVAudioTrack] = []
    var audioGroup: AVMediaSelectionGroup?
    var canFindSubtitles = false

    // The end card.
    var endOffer = NextEpisodeOffer.none
    var endElapsed = 0.0
    var endFocus = TVPlayerLogic.endCardPlayNow
    var endCancelled = false
    var endClosed = false

    /// Whether the video was playing when the Find another window paused it.
    var resumeAfterFind = false
    var findTask: Task<Void, Never>?

    /// Counts what has been loaded, so an answer for an earlier title is dropped.
    var generation = 0
    private var closed = false
    private var loadTask: Task<Void, Never>?
    private var tickTask: Task<Void, Never>?
    private var hideTask: Task<Void, Never>?
    private var itemObservers: Set<AnyCancellable> = []
    private var systemObservers: Set<AnyCancellable> = []
    private var seekTarget: Double?
    private var seekCount = 0
    private var sinceHeartbeat = 0.0
    private var recoveries = 0
    private var playedSeconds = 0.0
    /// The look at the player and the room while this television is in one, and when the line about the room first showed.
    var togetherTask: Task<Void, Never>?
    var noticeShownAt: Date?
    var debounce = TVRemoteDebounce()
    var commandTokens: [(MPRemoteCommand, Any)] = []
    var cardArtwork: (asset: UUID, image: UIImage)?
    var lastCard: [String] = []

    static let tickSeconds = 0.25

    init(
        api: TuvimaAPIClient, request: TVPlayRequest, room: WatchTogetherRoom? = nil, chat: WatchTogetherChat? = nil,
        onClose: @escaping () -> Void
    ) {
        self.api = api
        self.request = request
        self.room = room
        self.chat = chat
        self.onClose = onClose
        assetID = request.assetID
        kind = PlaybackStart.kind(entityType: request.entityType) ?? .film
        configureRemoteCommands()
        observeSystem()
        load(request.assetID)
        tickTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(Self.tickSeconds))
                self?.tick()
            }
        }
        if let room, room.state.inSession { startTogether(room) }
    }

    // MARK: Starting and switching

    func load(_ id: UUID, atPosition: Double? = nil) {
        generation += 1
        let wanted = generation
        loadTask?.cancel()
        assetID = id
        itemObservers = []
        player.pause()
        player.replaceCurrentItem(with: nil)
        manifest = nil
        chapters = []
        ended = false
        wantsPlay = false
        problem = nil
        seekTarget = nil
        playedSeconds = 0
        endOffer = .none
        endElapsed = 0
        endCancelled = false
        endClosed = false
        canFindSubtitles = false
        subtitleTracks = []
        selectedSubtitle = nil
        cues = []
        audioTracks = []
        audioGroup = nil
        bookmarks = []
        bookmarksLoaded = false
        bookmarkFailed = false
        confirmDelete = nil
        rebuild()
        loadTask = Task { [weak self] in await self?.open(id, generation: wanted, atPosition: atPosition) }
    }

    private func open(_ id: UUID, generation wanted: Int, atPosition: Double?) async {
        do {
            let signedIn = await api.currentProfileID
            profileID = signedIn
            device = TVDeviceStore.load(signedIn)
            // Playback never waits long on the preferences; without an answer the ones last read stand.
            if let fresh = await briefly({ [api] in try await api.playbackPreferences() }) { preferences = fresh }
            let answer = try await playableManifest(id, generation: wanted)
            guard wanted == generation, let path = answer.playablePath else { return }
            manifest = answer
            let showHint = showID != nil || OfflineLogic.isShowEntity(request.entityType)
            kind = PlaybackKind.of(mediaType: answer.mediaType, hasShow: showHint)
            if kind == .audiobook { chapters = answer.chapters ?? [] }
            speed = PlayerSettingsRules.startSpeed(kind, preferences, device)
            let item = try await streamItem(path)
            try activateAudioSession()
            guard wanted == generation else { return }
            item.audioTimePitchAlgorithm = .timeDomain
            install(item)
            var start = atPosition ?? 0
            if atPosition == nil, !(kind.isVideo && preferences?.resumePlayback == false), answer.resume?.completed != true {
                start = TransportRules.resumeStart(
                    position: answer.resume?.positionSeconds,
                    duration: answer.resume?.durationSeconds ?? answer.durationSeconds
                )
            }
            if start > 0 { await player.seek(to: Self.time(start), toleranceBefore: .zero, toleranceAfter: .zero) }
            guard wanted == generation else { return }
            await matchDisplay(item: item, answer: answer)
            guard wanted == generation else { return }
            // A title that finished loading while the app was away waits.
            if visible && find == nil { resume() }
            showOverlay()
            Task { [weak self] in await self?.loadAround(item: item, generation: wanted) }
        } catch {
            guard wanted == generation, !Task.isCancelled else { return }
            fail(error)
        }
    }

    /// Asks until the Engine has the stream ready: every 2 seconds, for up to 2 minutes.
    private func playableManifest(_ id: UUID, generation wanted: Int) async throws -> PlayerManifest {
        for _ in 0..<60 {
            let answer = try await api.playerManifest(assetID: id)
            guard wanted == generation else { throw CancellationError() }
            if answer.playablePath != nil { return answer }
            if !answer.isPreparing { throw TVPlayerFailure(message: answer.failureText) }
            screen.status = PlayerWords.preparingVideo
            try await Task.sleep(for: .seconds(2))
        }
        throw TVPlayerFailure(message: "Media preparation timed out.")
    }

    private func streamItem(_ path: String) async throws -> AVPlayerItem {
        let address = ClientRoutes.clientPath(path)
        let url = try await api.absoluteURL(path: address)
        var options: [String: Any] = [:]
        // Both the file as it is and a converted (HLS) stream need this device's token: the Dashboard refuses an app's
        // stream request without one, even for an address that carries its own grant. It only ever goes to the
        // person's own server.
        if TVPlayback.isOwnServer(url, origin: api.origin) {
            let signed = try await api.authorizedRequest(path: address)
            options["AVURLAssetHTTPHeaderFieldsKey"] = signed.allHTTPHeaderFields ?? [:]
        }
        return AVPlayerItem(asset: AVURLAsset(url: url, options: options))
    }

    private func install(_ item: AVPlayerItem) {
        itemObservers = []
        NotificationCenter.default.publisher(for: .AVPlayerItemDidPlayToEndTime, object: item)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.itemEnded() } }
            .store(in: &itemObservers)
        NotificationCenter.default.publisher(for: .AVPlayerItemFailedToPlayToEndTime, object: item)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.streamFailed() } }
            .store(in: &itemObservers)
        item.publisher(for: \.status)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] status in
                MainActor.assumeIsolated {
                    if status == .failed { self?.streamFailed() }
                }
            }
            .store(in: &itemObservers)
        player.replaceCurrentItem(with: item)
    }

    /// The token lives about ten minutes, so a stream that stops is asked for again once, at the same place. A second
    /// failure is shown.
    private func streamFailed() {
        guard !closed, manifest != nil else { return }
        if recoveries < 1 {
            recoveries += 1
            let at = position
            load(assetID, atPosition: at)
        } else {
            fail(nil)
        }
    }

    private func fail(_ error: Error?) {
        if let known = error as? TVPlayerFailure {
            problem = known.message
        } else if case TuvimaClientError.http(let status, _)? = error, status == 403 {
            problem = "This profile cannot play this title."
        } else if case TuvimaClientError.http(let status, _)? = error, status == 404 {
            problem = "This title is no longer available."
        } else {
            problem = "Playback could not start. Check the connection to the server."
        }
        itemObservers = []
        player.pause()
        player.replaceCurrentItem(with: nil)
        manifest = nil
        wantsPlay = false
        rebuild()
    }

    // MARK: Position and transport

    var position: Double {
        if let seekTarget { return seekTarget }
        let seconds = player.currentItem == nil ? 0 : player.currentTime().seconds
        return seconds.isFinite ? max(0, seconds) : 0
    }

    var duration: Double? {
        if let seconds = player.currentItem?.duration.seconds, seconds.isFinite, seconds > 0 { return seconds }
        return manifest?.durationSeconds
    }

    var skip: SkipSeconds { PlayerSettingsRules.skip(preferences, device, audio: !kind.isVideo) }
    var autoplay: Bool { PlayerSettingsRules.autoplay(preferences, device) }
    var repeatChoice: RepeatChoice { device.repeatChoice ?? .off }

    /// Inside a Watch Together room the television follows the room and never picks an episode itself: Previous, Next, the Episodes
    /// list and the end card's auto-play are all off, so one remote cannot pull the others away.
    var inRoom: Bool { room?.state.inSession == true }

    var nextEpisode: ShowEpisode? { kind.isVideo && kind != .film && !inRoom ? show.neighbours(of: assetID).next : nil }
    var previousEpisode: ShowEpisode? { kind.isVideo && kind != .film && !inRoom ? show.neighbours(of: assetID).previous : nil }

    func resume() {
        guard player.currentItem != nil else { return }
        if ended { seek(to: 0) }
        wantsPlay = true
        player.defaultRate = Float(speed)
        player.play()
        updateNowPlaying()
    }

    func pause() {
        guard wantsPlay else { return }
        wantsPlay = false
        player.pause()
        report()
        updateNowPlaying()
    }

    func togglePlay() {
        if wantsPlay { pause() } else { resume() }
    }

    func seek(to seconds: Double) {
        guard player.currentItem != nil else { return }
        let target = TransportRules.skip(position: seconds, by: 0, duration: duration)
        if ended && target < (duration ?? .infinity) - 0.5 { ended = false }
        seekTarget = target
        seekCount += 1
        let mine = seekCount
        player.seek(to: Self.time(target), toleranceBefore: .zero, toleranceAfter: .zero) { [weak self] _ in
            Task { @MainActor in
                guard let self, mine == self.seekCount else { return }
                self.seekTarget = nil
                self.updateNowPlaying()
            }
        }
        rebuild()
    }

    func skip(by delta: Int) {
        seek(to: TransportRules.skip(position: position, by: Double(delta), duration: duration))
    }

    func previous() {
        if kind.isVideo {
            if let episode = previousEpisode { switchEpisode(episode) }
            return
        }
        // With no queue, Previous in music restarts the song once it has played a few seconds.
        let step = TransportRules.previous(kind: kind, position: position, hasPreviousItem: false, chapters: chapters)
        if case .seek(let seconds) = step { seek(to: seconds) }
    }

    func next() {
        if kind.isVideo {
            if let episode = nextEpisode { switchEpisode(episode) }
            return
        }
        let step = TransportRules.next(kind: kind, position: position, hasNextItem: false, chapters: chapters)
        if case .seek(let seconds) = step { seek(to: seconds) }
    }

    /// Plays another episode of the show on this screen: the place in the old one goes to the Engine first.
    func switchEpisode(_ episode: ShowEpisode, finished: Bool = false) {
        if episode.assetID == assetID { return resume() }
        if !ended { report(finished: finished, leaving: true) }
        workID = episode.workID
        recoveries = 0
        seasonIndex = show.seasons.firstIndex { $0.episodes.contains { $0.assetID == episode.assetID } } ?? 0
        load(episode.assetID)
    }

    /// The room moved to another file: this television follows it (the place in the old one goes to the Engine first).
    func followRoom(assetID wanted: UUID, workID wantedWork: UUID?) {
        guard wanted != assetID else { return }
        if !ended { report(leaving: true) }
        workID = wantedWork ?? show.find(wanted)?.workID
        recoveries = 0
        seasonIndex = show.seasons.firstIndex { $0.episodes.contains { $0.assetID == wanted } } ?? 0
        load(wanted)
    }

    private func itemEnded() {
        if TVPlayback.replaysAtEnd(kind: kind, repeatChoice: repeatChoice) {
            seek(to: 0)
            player.play()
            return
        }
        if inRoom {
            // Inside a room the end of an episode waits for the room's next title: the player does not close, and there is no end card.
            report(finished: true)
            ended = true
            wantsPlay = false
            rebuild()
            return
        }
        report(finished: true)
        ended = true
        wantsPlay = false
        // An episode with a next one keeps its end card; anything else closes the player.
        if nextEpisode == nil || endClosed { return close() }
        refreshEndCard()
        rebuild()
    }

    // MARK: Progress

    /// Best effort: the next heartbeat carries the place again, and playback never waits on this.
    func report(finished: Bool = false, leaving: Bool = false) {
        guard manifest != nil, player.currentItem != nil else { return }
        let at = position
        guard finished || at >= 1 else { return }
        sinceHeartbeat = 0
        let asset = assetID, length = duration, rate = speed, client = api
        let playing = wantsPlay && !finished && !leaving
        Task {
            try? await client.playerHeartbeat(
                assetID: asset, isPlaying: playing, position: at, duration: length, rate: rate, ended: finished
            )
        }
    }

    // MARK: Ticking

    private func tick() {
        guard !closed, player.currentItem != nil else { return }
        expireTogetherNotice()
        if wantsPlay {
            sinceHeartbeat += Self.tickSeconds
            if sinceHeartbeat >= 15 { report() }
        }
        // A stream that has played for a while may be recovered again.
        if player.timeControlStatus == .playing { playedSeconds += Self.tickSeconds }
        if playedSeconds >= 30 { recoveries = 0 }
        refreshEndCard()
        if endOffer == .countdown && !endClosed
            && NextEpisodeRules.shouldTick(visible: visible, playing: player.timeControlStatus == .playing, ended: ended) {
            endElapsed += Self.tickSeconds
            if endElapsed >= Double(NextEpisodeRules.countdownSeconds), let next = nextEpisode {
                return switchEpisode(next, finished: true)
            }
        }
        rebuild()
    }

    func refreshEndCard() {
        guard nextEpisode != nil, manifest != nil else {
            endOffer = .none
            return
        }
        let offer = NextEpisodeRules.offer(
            position: position, duration: duration, segments: manifest?.segments ?? [],
            autoplay: autoplay, ended: ended, cancelled: endCancelled
        )
        if offer == .none {
            endElapsed = 0
            endClosed = false
        } else if endOffer == .none {
            endFocus = TVPlayerLogic.endCardPlayNow
        }
        endOffer = offer
    }

    var endCardShown: Bool { endOffer != .none && !endClosed && nextEpisode != nil }

    /// Cancel stops a running countdown (the card stays); on a card with no countdown it closes the card.
    func cancelEndCard() {
        if endOffer == .countdown {
            endCancelled = true
            refreshEndCard()
        } else {
            endClosed = true
            if ended { close() }
        }
    }

    // MARK: The overlay

    func showOverlay() {
        overlayVisible = true
        scheduleHide()
        rebuild()
    }

    func scheduleHide() {
        hideTask?.cancel()
        hideTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(TVPlayerLogic.overlayHideSeconds))
            guard let self, !Task.isCancelled, !self.closed else { return }
            if TVPlayerLogic.overlayMayHide(
                kind: self.kind, paused: !self.wantsPlay, panelOpen: self.panelID != nil,
                finderOpen: self.find != nil, endCard: self.endCardShown
            ) {
                self.hideOverlay()
                self.rebuild()
            } else {
                self.scheduleHide()
            }
        }
    }

    func hideOverlay() {
        overlayVisible = false
        hideTask?.cancel()
        // The next press shows the controls with Play focused again.
        focus = TVFocus()
    }

    // MARK: What the screen draws

    var canBookmark: Bool { kind.isVideo && workID != nil }

    var entry: PlaybackQueueEntry {
        TVPlayback.entry(
            request, kind: kind, detail: detail, show: show, assetID: assetID, workID: workID, duration: duration
        )
    }

    func rebuild() {
        guard !closed else { return }
        var next = TVPlayerScreenState()
        let item = entry
        let at = position, length = duration
        next.status = problem ?? (manifest == nil ? (screen.status ?? "Starting…") : nil)
        next.kind = kind
        next.title = TVPlayback.title(item)
        next.line = TVPlayback.line(item, chapter: Chapters.name(chapters, at: at), duration: length)
        let episode = show.find(assetID)
        next.description = kind == .episode || kind == .lesson ? (episode?.description ?? "") : ""
        next.rating = TVPlayback.rating(contentRating: detail?.page.facts?.contentRating, episodeTitle: episode?.title)
        next.artworkPath = item.artworkPath
        next.playing = wantsPlay
        next.repeatChoice = repeatChoice
        let canPrevious = kind.isVideo ? previousEpisode != nil
            : TransportRules.canPrevious(kind: kind, position: at, hasPreviousItem: false, chapters: chapters)
        let canNext = kind.isVideo ? nextEpisode != nil
            : TransportRules.canNext(kind: kind, position: at, hasNextItem: false, chapters: chapters)
        next.transport = PlayerControls.transport(
            kind: kind, skip: skip, playing: wantsPlay, canPrevious: canPrevious, canNext: canNext,
            shuffle: shuffle, repeatChoice: repeatChoice
        )
        next.tools = TVPlayerLogic.tools(
            kind: kind, hasEpisodes: !show.all.isEmpty, canBookmark: canBookmark, hasChapters: !chapters.isEmpty, inRoom: inRoom,
            chat: chatOffered
        )
        focus = focus.kept(
            transportCount: next.transport.count, previousTools: screen.tools, tools: next.tools, panelOpen: panelID != nil
        )
        next.focus = focus
        next.overlayVisible = overlayVisible || !kind.isVideo
        next.selectedTool = panelID?.tool
        next.timeline = Chapters.timeline(
            chapters, position: at, duration: length, wholeBook: device.timelineWholeBook ?? false
        )
        next.finish = TVPlayerLogic.finishTime(
            position: at, duration: manifest?.hlsStatus == "streaming" ? manifest?.durationSeconds : length,
            rate: Double(player.rate),
            playing: next.overlayVisible && wantsPlay && !ended && seekTarget == nil && player.timeControlStatus == .playing
        ).map(TVPlayerLogic.finishLabel)
        next.ticks = BookmarkRules.ticks(
            bookmarks, timeline: next.timeline, show: device.showBookmarksOnTimeline ?? true
        )
        next.panel = panelID.map(panel)
        next.panelFocus = panelFocus
        next.lyrics = lyrics
        if case .ready(let words) = lyrics { next.lyricIndex = words.currentIndex(at: at) }
        if endCardShown, let following = nextEpisode {
            let left = endOffer == .countdown
                ? max(0, NextEpisodeRules.countdownSeconds - Int(endElapsed)) : nil
            next.endCard = NextEpisodeRules.card(nextTitle: following.title, kind: kind, secondsLeft: left)
            next.endCardImage = following.stillPath
        }
        next.endFocus = endFocus
        next.subtitle = SubtitleCues.text(cues, at: at)
        next.subtitleStyle = SubtitleAppearance.style(preferences, device)
        next.subtitleBackground = SubtitleAppearance.background(preferences, device)
        next.subtitleFraction = SubtitleAppearance.sizeFraction(
            style: next.subtitleStyle, profileSize: preferences?.subtitleSize
        )
        next.together = room.flatMap { WatchTogetherStripLogic.strip($0.state) }
        next.chatStrip = chat.map { TVPanels.chatStrip($0.state) } ?? []
        if next != screen { screen = next }
        updateNowPlayingIfCardChanged()
    }

    /// With one song and no queue Shuffle only shows its state.
    var shuffle = false

    func updateDevice(_ change: (inout PlayerDeviceChoices) -> Void) {
        change(&device)
        TVDeviceStore.save(device, profile: profileID)
    }

    // MARK: Leaving

    /// Video never plays in the background, and a television pauses its music too.
    func backgrounded() {
        visible = false
        pause()
    }

    func foregrounded() { visible = true }

    private func observeSystem() {
        NotificationCenter.default.publisher(for: AVAudioSession.interruptionNotification)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] note in
                let raw = note.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt
                guard raw.flatMap(AVAudioSession.InterruptionType.init) == .began else { return }
                MainActor.assumeIsolated { self?.pause() }
            }
            .store(in: &systemObservers)
    }

    private func activateAudioSession() throws {
        let session = AVAudioSession.sharedInstance()
        try session.setCategory(.playback, mode: kind.isVideo ? .moviePlayback : .default)
        try session.setActive(true)
    }

    /// Stops and clears the player: nothing is left for the system's card or a remote to restart.
    func close() {
        guard !closed else { return }
        if !ended { report(leaving: true) }
        closed = true
        // Closing the player is leaving the room.
        leaveTogether()
        generation += 1
        loadTask?.cancel()
        tickTask?.cancel()
        hideTask?.cancel()
        findTask?.cancel()
        find?.model.close()
        find = nil
        itemObservers = []
        systemObservers = []
        player.pause()
        player.replaceCurrentItem(with: nil)
        clearDisplayMatch()
        clearRemoteCommands()
        do { try AVAudioSession.sharedInstance().setActive(false, options: .notifyOthersOnDeactivation) } catch {
            NSLog("Audio session could not be released: %@", error.localizedDescription)
        }
        onClose()
    }

    static func time(_ seconds: Double) -> CMTime { CMTime(seconds: seconds, preferredTimescale: 600) }
}

struct TVPlayerFailure: Error {
    let message: String
}

/// What this television keeps for each person: the preferences have no write route for apps, so these stay here.
enum TVDeviceStore {
    private static func key(_ profile: UUID?) -> String { "tuvima.tv.player.\(profile?.uuidString.lowercased() ?? "none")" }

    static func load(_ profile: UUID?) -> PlayerDeviceChoices {
        guard let data = UserDefaults.standard.data(forKey: key(profile)),
              let value = try? JSONDecoder().decode(PlayerDeviceChoices.self, from: data) else { return PlayerDeviceChoices() }
        return value
    }

    static func save(_ value: PlayerDeviceChoices, profile: UUID?) {
        // Encoding a struct of plain values does not fail.
        guard let data = try? JSONEncoder().encode(value) else { return }
        UserDefaults.standard.set(data, forKey: key(profile))
    }
}

/// An answer that is nice to have: nil after `seconds`, or when it fails.
func briefly<T: Sendable>(seconds: Double = 2, _ work: @escaping @Sendable () async throws -> T) async -> T? {
    await withTaskGroup(of: T?.self) { group in
        group.addTask { try? await work() }
        group.addTask {
            try? await Task.sleep(for: .seconds(seconds))
            return nil
        }
        let first = await group.next() ?? nil
        group.cancelAll()
        return first
    }
}
