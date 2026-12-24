import AVFoundation
import Combine
import Foundation
import Network
import TuvimaCore
import UIKit

/// The full-screen player that is showing.
enum PlayerScreen: Equatable {
    case nowPlaying, video
}

enum PlayerLoadState: Equatable {
    case idle, preparing, ready
    case failed(String)
}

/// What changes several times a second, kept apart so only the views that show time redraw with it.
@MainActor
final class PlayerClock: ObservableObject {
    @Published var position: Double = 0
    @Published var duration: Double?
    @Published var subtitleText: String?
}

/// The one player of the app: the queue, the stream or downloaded file in play, resume and progress, and the facts the
/// player screens, the lock screen and CarPlay read. The rules themselves are in `TuvimaCore`.
///
/// Progress: a downloaded file records where the person is on this device (the Engine gets it later, see
/// `OfflineDownloadManager`) and sends no live heartbeats; a stream sends a heartbeat every 15 seconds.
@MainActor
final class PlaybackCoordinator: ObservableObject {
    // MARK: What is playing

    @Published private(set) var title: String?
    @Published private(set) var isPlaying = false
    @Published private(set) var error: String?
    @Published var loadState: PlayerLoadState = .idle
    @Published var playQueue = PlayQueue()
    /// Where the queue plays from ("Playing from ...").
    @Published private(set) var queueSource: String?
    /// The entries of the queue, in play order.
    var queue: [PlaybackQueueEntry] { playQueue.entries }
    var current: PlaybackQueueEntry? { playQueue.current }
    /// False while the player does not yet know whether the item is a song, a book or a video.
    @Published private(set) var kindIsKnown = true
    @Published var screen: PlayerScreen?
    /// True while a car screen is connected: the card and the commands then also serve CarPlay.
    var inCar = false {
        didSet { if inCar != oldValue { updateNowPlaying() } }
    }

    // MARK: About the item in play

    @Published var manifest: PlayerManifest?
    @Published var isDownload = false
    @Published var chapters: [PlayerChapter] = []
    @Published var chapterIndex = 0
    @Published var ended = false

    // MARK: The person's settings

    @Published var preferences: PlayerPreferences?
    @Published var device = PlayerDeviceChoices()
    @Published var speed: Double = 1
    @Published var repeatChoice: RepeatChoice = .off
    @Published var sleepTimer: SleepTimer = .off {
        didSet { if oldValue != sleepTimer && recordable != nil { preloadMusic() } }
    }

    // MARK: Panels' facts (filled by the extensions)

    @Published var bookmarks: [PlayerBookmark] = []
    @Published var bookmarksLoaded = false
    @Published var bookmarkSaveFailed = false
    @Published var songSaved: Bool?
    @Published var reaction: SongReaction?
    @Published var show = ShowEpisodes.none
    @Published var upNext: [NextEpisode] = []
    @Published var audioChoices: [AudioChoice] = []
    @Published var subtitleTracks: [PlayerSubtitleTrack] = []
    @Published var selectedSubtitle: Int?
    @Published var endCardSecondsLeft: Int?
    @Published var endCardOffer: NextEpisodeOffer = .none
    @Published var endCardClosed = false
    @Published var pictureInPictureActive = false
    /// The Watch Together room this app is in, when the server is connected (spec watch-together-v5, WP6).
    @Published private(set) var together: TogetherLink?

    let clock = PlayerClock()
    let player = AVQueuePlayer(items: [])
    private var preloadTask: Task<Void, Never>?
    private var staged: (index: Int, item: AVPlayerItem, manifest: PlayerManifest?, local: Bool)?
    @Published private(set) var equalizer = UserDefaults.standard.string(forKey: "tuvima.musicEQ") ?? "Off"
    @Published private(set) var equalizerUnavailable = false

    var api: TuvimaAPIClient?
    var offline: OfflineDownloadManager?
    lazy var pictureInPicture = PictureInPictureSupport(playback: self)
    var presenter: PlayerPresenter?
    var cues: [SubtitleCue] = []
    var endCardElapsed = 0
    var endCardCancelled = false
    var audioGroup: AVMediaSelectionGroup?
    var nowPlayingArtwork: (asset: UUID, image: UIImage)?
    var interruptedWhilePlaying = false
    /// When something other than this app's own buttons last paused the player.
    var pausedBySystemAt = Date.distantPast
    var preferencesProfile: UUID?
    var profileID: UUID?

    /// Counts the items loaded, so late answers for an earlier one are dropped.
    private(set) var generation = 0
    /// The item whose position may be recorded: set once it is in the player and at its starting place.
    private var recordable: (assetID: UUID, isLocal: Bool)?
    private var preferLocal = true
    private var unresolvedKinds: Set<UUID> = []
    private var loadTask: Task<Void, Never>?
    private var extrasTask: Task<Void, Never>?
    private var ticker: Task<Void, Never>?
    private var timeObserver: Any?
    private var observers: Set<AnyCancellable> = []
    private var itemObservers: Set<AnyCancellable> = []
    private var recoveryAttempts = 0
    private var skippedFailures = 0
    private let pathMonitor = NWPathMonitor()
    private var networkWasSatisfied = true

    init() {
        player.appliesMediaSelectionCriteriaAutomatically = false
        observePlayer()
        configureRemoteCommands()
        observeSystem()
        presenter = PlayerPresenter(playback: self)
        pathMonitor.pathUpdateHandler = { [weak self] path in
            let satisfied = path.status == .satisfied
            Task { @MainActor in self?.networkChanged(satisfied: satisfied) }
        }
        pathMonitor.start(queue: DispatchQueue(label: "com.tuvima.library.network"))
    }

    /// Only a return from no connection reloads: a playing stream survives other changes on its own.
    private func networkChanged(satisfied: Bool) {
        let returned = satisfied && !networkWasSatisfied
        networkWasSatisfied = satisfied
        if returned { recoverAfterNetworkChange() }
    }

    func attach(_ api: TuvimaAPIClient) {
        self.api = api
        preferences = nil
        preferencesProfile = nil
    }

    func attachOffline(_ manager: OfflineDownloadManager) { offline = manager }

    /// The room of the server just connected to (nil after a sign-out). A link to an earlier room lets go of it first.
    func attachTogether(_ room: WatchTogetherRoom?, chat: WatchTogetherChat? = nil) {
        together?.closed(tellServer: false)
        together = room.map { room in
            TogetherLink(
                room: room,
                chat: chat,
                player: TogetherPlayer(playback: self),
                isLooking: { [weak self] in self?.togetherMayLook ?? false }
            )
        }
    }

    @Published var queueNotice: String?
    private var resumePoint: (generation: Int, seconds: Double)?
    private let musicWrites = DispatchQueue(label: "com.tuvima.library.music-checkpoint")
    private struct MusicCheckpoint: Codable, Sendable {
        let queue: PlayQueue
        let seconds: Double
        let origin: String
        let profile: UUID
    }

    private func musicFile(_ id: UUID) -> URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("music-\(id.uuidString).json")
    }

    func rememberMusic() {
        guard recordable?.assetID == current?.assetID, current?.kind == .music, playQueue.canRestoreMusic,
              let owner = profileID, let url = musicFile(owner), let api else { return }
        let seconds = player.currentTime().seconds
        guard seconds.isFinite else { return }
        let snapshot = MusicCheckpoint(queue: playQueue.localCheckpoint, seconds: max(0, seconds), origin: api.origin.absoluteString, profile: owner)
        musicWrites.async {
            do {
                try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
                try JSONEncoder().encode(snapshot).write(to: url, options: [.atomic, .completeFileProtectionUnlessOpen])
            } catch { return }
        }
    }

    func transferMusic(send: Bool = false, local: Bool = false) async {
        guard let api, let owner = await api.profileBinding, self.api === api else { return }
        let wanted = generation
        do {
            if send {
                guard profileID == owner.profileID else { throw TuvimaClientError.profileChanged }
                let queue = playQueue, seconds = clock.position
                try await ProfileScope.$bound.withValue(owner) { try await api.shareMusicQueue(queue, seconds: seconds) }
                if generation == wanted { queueNotice = "Queue saved to Library." }
                return
            }
            let restored: (PlayQueue, Double)
            if local {
                guard let file = musicFile(owner.profileID) else { return }
                let data: Data = try await withCheckedThrowingContinuation { reply in
                    musicWrites.async { reply.resume(with: Result { try Data(contentsOf: file) }) }
                }
                let saved = try JSONDecoder().decode(MusicCheckpoint.self, from: data)
                guard saved.origin == api.origin.absoluteString, saved.profile == owner.profileID,
                      saved.queue.canRestoreMusic, saved.seconds.isFinite else { throw TuvimaClientError.noPlayableDelivery }
                restored = (saved.queue, max(0, saved.seconds))
            } else {
                restored = try await ProfileScope.$bound.withValue(owner) { try await api.receiveMusicQueue() }
            }
            guard await api.profileBinding == owner, self.api === api, generation == wanted else { return }
            queueNotice = nil
            start(restored.0, source: local ? "This phone" : "Library queue", preferLocal: true, unresolved: [])
            resumePoint = (generation, restored.1)
        } catch {
            if generation == wanted {
                queueNotice = local ? "No saved music on this phone for this profile." :
                    (send ? "Could not save the queue. Check your connection, permissions and latest queue." : "No playable Library music queue was available.")
            }
        }
    }

    // MARK: Starting

    /// Plays an asset. With `preferLocal`, a finished download on this device plays from its file (no connection
    /// needed); otherwise, and for everything not downloaded, it streams from the server.
    func play(assetID: UUID, title: String, preferLocal: Bool = false) {
        let entry = PlaybackQueueEntry(assetID: assetID, title: title, kind: .film)
        start(PlayQueue([entry]), source: nil, preferLocal: preferLocal, unresolved: [assetID])
    }

    /// Plays one item a screen knows more about.
    func play(_ start: PlaybackStart, preferLocal: Bool = true) {
        self.start(
            PlayQueue([start.entry]), source: nil, preferLocal: preferLocal,
            unresolved: start.kindKnown ? [] : [start.entry.assetID]
        )
    }

    /// Plays a list from `startIndex`. `shuffled` starts it in a random order.
    func play(
        queue entries: [PlaybackQueueEntry], startIndex: Int = 0, source: String?, shuffled: Bool = false,
        preferLocal: Bool = true
    ) {
        var random = SystemRandomNumberGenerator()
        let queue = PlayQueue(entries, startIndex: startIndex, shuffled: shuffled, using: &random)
        guard queue.current != nil else { return }
        start(queue, source: source, preferLocal: preferLocal, unresolved: [])
    }

    /// Plays the title a Watch Together room is on. Its kind is read from the playback answer, and it always streams: everyone in
    /// the room plays from the Engine.
    func playRoom(_ entry: PlaybackQueueEntry) {
        start(PlayQueue([entry]), source: nil, preferLocal: false, unresolved: [entry.assetID])
    }

    private func start(_ queue: PlayQueue, source: String?, preferLocal: Bool, unresolved: Set<UUID>) {
        leaveCurrentItem()
        playQueue = queue
        queueSource = source
        self.preferLocal = preferLocal
        unresolvedKinds = unresolved
        sleepTimer = .off
        skippedFailures = 0
        loadCurrent(startedByPerson: true)
    }

    // MARK: Loading

    /// Loads the queue's current item. The caller has already left the item before it (`leaveCurrentItem`).
    func loadCurrent(startedByPerson: Bool = false, previousWasEnded: Bool = false) {
        guard let entry = playQueue.current else { return }
        generation += 1
        let wanted = generation
        loadTask?.cancel()
        extrasTask?.cancel()
        let previousAsset = manifest?.assetId
        recordable = nil
        itemObservers = []
        player.pause()
        cancelPreload()
        player.removeAllItems()
        resetItemState()
        isPlaying = false
        sleepTimer = SleepTimerRules.afterItemChange(sleepTimer, from: previousAsset, to: entry.assetID)
        title = entry.title
        kindIsKnown = !unresolvedKinds.contains(entry.assetID)
        loadState = .preparing
        recoveryAttempts = 0
        if kindIsKnown { present(for: entry.kind, startedByPerson: startedByPerson) }
        startTicker()
        updateNowPlaying()
        loadTask = Task { [weak self] in
            await self?.prepare(entry, generation: wanted, startedByPerson: startedByPerson, nextEpisode: previousWasEnded)
        }
    }

    private func resetItemState() {
        ended = false
        manifest = nil
        isDownload = false
        chapters = []
        chapterIndex = 0
        bookmarks = []
        bookmarksLoaded = false
        bookmarkSaveFailed = false
        songSaved = nil
        reaction = nil
        upNext = []
        audioChoices = []
        audioGroup = nil
        subtitleTracks = []
        selectedSubtitle = nil
        cues = []
        endCardElapsed = 0
        endCardCancelled = false
        endCardSecondsLeft = nil
        endCardOffer = .none
        endCardClosed = false
        error = nil
        clock.position = 0
        clock.duration = nil
        clock.subtitleText = nil
    }

    /// A video takes the screen; a song or a book leaves the video player.
    private func present(for kind: PlaybackKind, startedByPerson: Bool) {
        if kind.isVideo {
            // A video that follows by itself while the app is away waits for the person to come back.
            if startedByPerson || screen != nil || UIApplication.shared.applicationState == .active { screen = .video }
        } else if screen == .video {
            screen = nil
        }
    }

    private func prepare(_ original: PlaybackQueueEntry, generation wanted: Int, startedByPerson: Bool, nextEpisode: Bool) async {
        let assetID = original.assetID
        let record = offline?.record(for: assetID)
        let file = preferLocal ? offline?.playableLocalFile(assetID: assetID) : nil
        do {
            // A download starts at once; what the Engine can add to it (chapters) is asked for afterwards.
            var answer: PlayerManifest?
            if file == nil { answer = try await playableManifest(assetID, generation: wanted) }
            // A download never waits on preferences either: they arrive with the extras.
            await loadPreferences(fetch: file == nil)
            guard wanted == generation else { return }

            let entry = resolved(original, manifest: answer, record: record)
            playQueue.replace(at: playQueue.index, with: entry)
            unresolvedKinds.remove(assetID)
            title = entry.title
            kindIsKnown = true
            manifest = answer
            isDownload = file != nil
            player.volume = entry.kind == .music ? TransportRules.volume(
                mode: playQueue.gainMode(UserDefaults.standard.string(forKey: "tuvima.gainMode")),
                track: answer?.trackGainDb ?? (file == nil ? nil : record?.trackGainDb),
                album: answer?.albumGainDb ?? (file == nil ? nil : record?.albumGainDb)
            ) : 1
            chapters = answer?.chapters ?? (file == nil ? nil : record?.chapters) ?? []
            present(for: entry.kind, startedByPerson: startedByPerson)
            repeatChoice = device.repeatChoice ?? .off
            speed = PlayerSettingsRules.startSpeed(entry.kind, preferences, device)

            let item: AVPlayerItem
            if let file {
                item = AVPlayerItem(url: file)
            } else {
                guard let answer else { throw TuvimaClientError.noPlayableDelivery }
                item = try await streamItem(answer)
            }
            item.audioTimePitchAlgorithm = .timeDomain
            if entry.kind == .music { await applyEqualizer(item) }
            try activateAudioSession(for: entry.kind)
            guard wanted == generation else { return }
            install(item)
            let start = resumePoint?.generation == wanted ? (resumePoint?.seconds ?? 0)
                : startSeconds(entry, manifest: answer, isLocal: file != nil, record: record)
            resumePoint = nil
            if start > 0 { await player.seek(to: Self.time(start), toleranceBefore: .zero, toleranceAfter: .zero) }
            guard wanted == generation else { return }
            clock.position = start
            clock.duration = answer?.durationSeconds ?? entry.durationSeconds
            recordable = (assetID, file != nil)
            loadState = .ready
            skippedFailures = 0
            player.defaultRate = Float(speed)
            player.play()
            isPlaying = true
            if item.status == .failed { return streamFailed() }
            updateNowPlaying()
            preloadMusic()
            extrasTask = Task { [weak self] in await self?.loadExtras(generation: wanted, item: item) }
        } catch {
            guard wanted == generation, !isCancellation(error) else { return }
            fail(failureMessage(error, record: record, nextEpisode: nextEpisode), error: error)
        }
    }

    /// Fills in what the starting screen could not know.
    private func resolved(_ entry: PlaybackQueueEntry, manifest: PlayerManifest?, record: DownloadRecord?) -> PlaybackQueueEntry {
        let showID = entry.showID ?? record?.showId
        let kind = unresolvedKinds.contains(entry.assetID)
            ? PlaybackKind.of(mediaType: manifest?.mediaType ?? record?.entityType, hasShow: showID != nil)
            : entry.kind
        let title = entry.title == "Library" ? (record?.title ?? entry.title) : entry.title
        return entry.with(
            title: title,
            subtitle: entry.subtitle ?? record?.subtitle,
            artworkPath: entry.artworkPath ?? record?.artworkPath ?? ClientRoutes.assetCover(entry.assetID),
            kind: kind,
            showID: showID
        )
    }

    private func startSeconds(_ entry: PlaybackQueueEntry, manifest: PlayerManifest?, isLocal: Bool, record: DownloadRecord?) -> Double {
        // A song in a list starts at its beginning.
        if entry.kind == .music && playQueue.entries.count > 1 { return 0 }
        if entry.kind.isVideo && preferences?.resumePlayback == false { return 0 }
        if isLocal { return offline?.resumeSeconds(assetID: entry.assetID) ?? 0 }
        guard manifest?.resume?.completed != true else { return 0 }
        return TransportRules.resumeStart(
            position: manifest?.resume?.positionSeconds,
            duration: manifest?.resume?.durationSeconds ?? manifest?.durationSeconds
        )
    }

    /// Asks until the Engine has the stream ready: every 2 seconds, for up to 2 minutes.
    func playableManifest(_ assetID: UUID, delivery: String? = nil, generation wanted: Int) async throws -> PlayerManifest {
        guard let api else { throw TuvimaClientError.notPaired }
        for _ in 0..<60 {
            let answer = try await api.playerManifest(assetID: assetID, delivery: delivery)
            guard wanted == generation else { throw CancellationError() }
            if answer.playablePath != nil { return answer }
            if !answer.isPreparing { throw PlayerFailure(message: answer.failureText) }
            try await Task.sleep(for: .seconds(2))
        }
        throw PlayerFailure(message: "Preparing this title is taking too long. Try again in a moment.")
    }

    private func streamItem(_ answer: PlayerManifest) async throws -> AVPlayerItem {
        guard let api, let path = answer.playablePath else { throw TuvimaClientError.noPlayableDelivery }
        let address = ClientRoutes.clientPath(path)
        let url = try await api.absoluteURL(path: address)
        var options: [String: Any] = [:]
        // Both the file as it is and a converted (HLS) stream need this device's token: the Dashboard refuses an app's
        // stream request without one, even for an address that carries its own grant. `authorizedRequest` adds it only
        // for the person's own server.
        let request = try await api.authorizedRequest(path: address)
        options["AVURLAssetHTTPHeaderFieldsKey"] = request.allHTTPHeaderFields ?? [:]
        return AVPlayerItem(asset: AVURLAsset(url: url, options: options))
    }

    private func install(_ item: AVPlayerItem, advanced: Bool = false) {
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
                    if status == .readyToPlay { self?.recoveryAttempts = 0 }
                }
            }
            .store(in: &itemObservers)
        if !advanced {
            cancelPreload()
            player.removeAllItems()
            player.insert(item, after: nil)
        }
    }

    private func fail(_ message: String, error failure: Error) {
        leaveCurrentItem()
        player.pause()
        loadState = .failed(message)
        error = message
        isPlaying = false
        updateNowPlaying()
        // A song the Engine cannot give is passed over, as long as something in the list may still play.
        if current?.kind == .music, !(failure is URLError), skippedFailures < playQueue.upcoming.count,
           let next = playQueue.nextIndex(repeatChoice: .off) {
            skippedFailures += 1
            playQueue.jump(to: next)
            loadCurrent()
        }
    }

    private func failureMessage(_ failure: Error, record: DownloadRecord?, nextEpisode: Bool) -> String {
        if let known = failure as? PlayerFailure { return known.message }
        if failure is URLError {
            if let record, OfflineLogic.isExpired(record, now: Date()) {
                return "This download has expired. Connect to your Library server to keep watching."
            }
            return nextEpisode ? DownloadedEpisodes.notDownloaded : "Can't reach your Library server"
        }
        if case TuvimaClientError.http(let status, _) = failure, status == 403 || status == 404 {
            return "This title is not available for this profile."
        }
        return "This title could not be played."
    }

    func retry() {
        skippedFailures = 0
        loadCurrent(startedByPerson: true)
    }

    // MARK: Transport

    func pause() {
        player.pause()
        isPlaying = false
        persistPosition()
        updateNowPlaying()
    }

    func resume() {
        if case .failed = loadState { return retry() }
        guard player.currentItem != nil else { return }
        if ended {
            ended = false
            seek(to: 0)
        }
        // A timed sleep timer that ran out while the app was suspended is over.
        if case .after(let ends) = sleepTimer, ends <= Date() { sleepTimer = .off }
        player.defaultRate = Float(speed)
        player.play()
        isPlaying = true
        updateNowPlaying()
    }

    func togglePlay() { isPlaying ? pause() : resume() }

    func seek(to seconds: Double) {
        let target = TransportRules.skip(position: seconds, by: 0, duration: clock.duration)
        clock.position = target
        if ended, target < (clock.duration ?? 0) - 1 { ended = false }
        player.seek(to: Self.time(target), toleranceBefore: .zero, toleranceAfter: .zero) { [weak self] _ in
            Task { @MainActor in
                self?.positionChanged()
                self?.updateNowPlaying()
            }
        }
    }

    var skip: SkipSeconds {
        PlayerSettingsRules.skip(preferences, device, audio: current?.kind.isVideo != true)
    }

    func skipBack() { seek(to: TransportRules.skip(position: clock.position, by: -Double(skip.back), duration: clock.duration)) }
    func skipForward() { seek(to: TransportRules.skip(position: clock.position, by: Double(skip.forward), duration: clock.duration)) }

    var canPrevious: Bool {
        guard let current else { return false }
        return TransportRules.canPrevious(kind: current.kind, position: clock.position, hasPreviousItem: previousItemExists, chapters: chapters)
    }

    var canNext: Bool {
        guard let current else { return false }
        return TransportRules.canNext(kind: current.kind, position: clock.position, hasNextItem: nextItemExists, chapters: chapters)
    }

    func previous() {
        guard let current else { return }
        switch TransportRules.previous(kind: current.kind, position: clock.position, hasPreviousItem: previousItemExists, chapters: chapters) {
        case .seek(let seconds): seek(to: seconds)
        case .previousItem: goToPreviousItem()
        case .nextItem, .nothing: break
        }
    }

    func next() {
        guard let current else { return }
        switch TransportRules.next(kind: current.kind, position: clock.position, hasNextItem: nextItemExists, chapters: chapters) {
        case .seek(let seconds): seek(to: seconds)
        case .nextItem: goToNextItem()
        case .previousItem, .nothing: break
        }
    }

    private var previousItemExists: Bool {
        guard let current else { return false }
        if current.kind == .music { return playQueue.previousIndex(repeatChoice: repeatChoice) != nil }
        return playQueue.index > 0 || (current.kind.isVideo && show.neighbours(of: current.assetID).previous != nil)
    }

    private var nextItemExists: Bool {
        guard let current else { return false }
        if current.kind == .music { return playQueue.nextIndex(repeatChoice: repeatChoice) != nil }
        return nextVideo != nil
    }

    private func goToPreviousItem() {
        guard let current else { return }
        let index = current.kind == .music
            ? playQueue.previousIndex(repeatChoice: repeatChoice)
            : (playQueue.index > 0 ? playQueue.index - 1 : nil)
        if let index {
            jump(to: index)
        } else if let episode = show.neighbours(of: current.assetID).previous {
            replaceCurrent(with: entry(for: episode, after: current))
        }
    }

    func goToNextItem(afterEnd: Bool = false) {
        guard let current else { return }
        if current.kind == .music {
            if let index = playQueue.nextIndex(repeatChoice: repeatChoice) { jump(to: index) }
        } else if playQueue.index + 1 < playQueue.entries.count {
            jump(to: playQueue.index + 1, afterEnd: afterEnd)
        } else if let next = nextVideo {
            replaceCurrent(with: next, afterEnd: afterEnd)
        }
    }

    func jump(to index: Int, afterEnd: Bool = false) {
        guard playQueue.entries.indices.contains(index) else { return }
        leaveCurrentItem(finished: afterEnd)
        playQueue.jump(to: index)
        loadCurrent(previousWasEnded: afterEnd)
    }

    /// Moves to another episode of the show: it takes the place of the one in play.
    func replaceCurrent(with entry: PlaybackQueueEntry, afterEnd: Bool = false) {
        leaveCurrentItem(finished: afterEnd)
        playQueue.replace(at: playQueue.index, with: entry)
        loadCurrent(previousWasEnded: afterEnd)
    }

    // MARK: Queue changes

    /// Puts what the show's episode list says about the item in play in its place.
    func showEpisode(_ entry: PlaybackQueueEntry) {
        playQueue.replace(at: playQueue.index, with: entry)
        title = entry.title
    }

    func setShuffle(_ on: Bool) {
        playQueue.setShuffle(on)
        preloadMusic()
        updateNowPlaying()
    }

    func cycleRepeat() { setRepeat(repeatChoice.next) }

    func setRepeat(_ choice: RepeatChoice) {
        repeatChoice = choice
        preloadMusic()
        updateDevice { $0.repeatChoice = choice }
        updateNowPlaying()
    }

    func perform(_ action: QueueRowAction, at row: Int) {
        playQueue.perform(action, at: row)
        preloadMusic()
        updateNowPlaying()
    }

    func clearUpcoming() {
        playQueue.clearUpcoming()
        preloadMusic()
        updateNowPlaying()
    }

    func setSpeed(_ value: Double, remember: Bool = true) {
        speed = PlaybackSpeed.clamp(value)
        player.defaultRate = Float(speed)
        if player.timeControlStatus != .paused { player.rate = Float(speed) }
        if remember, let kind = current?.kind, kind != .music {
            let chosen = speed
            updateDevice { if kind == .audiobook { $0.audiobookSpeed = chosen } else { $0.videoSpeed = chosen } }
        }
        updateNowPlaying()
    }

    // MARK: Ending and leaving

    func selectEqualizer(_ preset: String) {
        equalizer = preset
        UserDefaults.standard.set(preset, forKey: "tuvima.musicEQ")
        guard current?.kind == .music, let item = player.currentItem else { return }
        Task { await applyEqualizer(item) }
        preloadMusic()
    }

    private func applyEqualizer(_ item: AVPlayerItem, preview: Bool = false) async {
        let selection = equalizer
        var mix: AVAudioMix?
        if selection != "Off", let asset = item.asset as? AVURLAsset,
           asset.url.pathExtension.lowercased() != "m3u8",
           let tracks = try? await asset.loadTracks(withMediaType: .audio), let track = tracks.first {
            mix = TVMusicMix(track, selection)
        }
        guard selection == equalizer, !Task.isCancelled else { return }
        item.audioMix = mix
        if !preview { equalizerUnavailable = selection != "Off" && mix == nil }
    }

    private func cancelPreload() {
        preloadTask?.cancel()
        preloadTask = nil
        player.actionAtItemEnd = .pause
        if let staged, player.currentItem !== staged.item { player.remove(staged.item) }
        staged = nil
    }

    /// AVQueuePlayer owns the boundary and uses the container's priming and remainder metadata.
    /// A failed preload leaves ordinary end handling available, without pausing the current track.
    private func preloadMusic() {
        cancelPreload()
        guard let playing = player.currentItem, recordable != nil, sleepTimer == .off,
              let index = playQueue.preloadIndex(repeatChoice: repeatChoice) else { return }
        let wanted = generation
        let entry = queue[index]
        preloadTask = Task { [weak self] in
            guard let self else { return }
            do {
                let local = preferLocal ? offline?.playableLocalFile(assetID: entry.assetID) : nil
                let item: AVPlayerItem
                var answer: PlayerManifest?
                if let local {
                    item = AVPlayerItem(url: local)
                } else {
                    let manifest = try await playableManifest(entry.assetID, generation: wanted)
                    try Task.checkCancellation()
                    answer = manifest
                    item = try await streamItem(manifest)
                }
                item.audioTimePitchAlgorithm = .timeDomain
                item.preferredForwardBufferDuration = 5
                await applyEqualizer(item, preview: true)
                guard !Task.isCancelled, wanted == generation, player.currentItem === playing, !ended,
                      playQueue.preloadIndex(repeatChoice: repeatChoice) == index, queue[index] == entry,
                      player.canInsert(item, after: playing) else { return }
                staged = (index, item, answer, local != nil)
                player.insert(item, after: playing)
                player.actionAtItemEnd = .advance
            } catch {
                // The normal playback path retries and reports a failure when this song is actually requested.
            }
        }
    }

    private func adoptNextSong() -> Bool {
        guard let next = staged, player.currentItem === next.item, next.item.status != .failed,
              playQueue.preloadIndex(repeatChoice: repeatChoice) == next.index else { return false }
        staged = nil
        player.actionAtItemEnd = .pause
        generation += 1
        let wanted = generation
        extrasTask?.cancel()
        resetItemState()
        playQueue.jump(to: next.index)
        let original = queue[next.index]
        let record = next.local ? offline?.record(for: original.assetID) : nil
        let entry = resolved(original, manifest: next.manifest, record: record)
        playQueue.replace(at: next.index, with: entry)
        title = entry.title
        kindIsKnown = true
        manifest = next.manifest
        isDownload = next.local
        chapters = manifest?.chapters ?? record?.chapters ?? []
        recordable = (entry.assetID, next.local)
        clock.duration = manifest?.durationSeconds ?? entry.durationSeconds
        loadState = .ready
        isPlaying = player.timeControlStatus != .paused
        player.volume = TransportRules.volume(
            mode: playQueue.gainMode(UserDefaults.standard.string(forKey: "tuvima.gainMode")),
            track: manifest?.trackGainDb ?? record?.trackGainDb, album: manifest?.albumGainDb ?? record?.albumGainDb)
        equalizerUnavailable = equalizer != "Off" && next.item.audioMix == nil
        install(next.item, advanced: true)
        updateNowPlaying()
        extrasTask = Task { [weak self] in await self?.loadExtras(generation: wanted, item: next.item) }
        preloadMusic()
        return true
    }

    private func itemEnded() {
        guard let current, !ended else { return }
        ended = true
        isPlaying = false
        if let duration = clock.duration { clock.position = duration }
        report(finished: true)
        if adoptNextSong() { return }
        if current.kind.isVideo {
            if current.kind == .film && !playQueue.upcoming.isEmpty {
                // A queue of films simply moves on.
                jump(to: playQueue.index + 1)
            } else {
                // The end card takes it from here (with autoplay on it counts down).
                refreshEndCard()
            }
        } else if case .endOfChapter = sleepTimer {
            sleepTimer = .off
        } else if let index = playQueue.indexAfterEnd(repeatChoice: current.kind == .music ? repeatChoice : .off) {
            if index == playQueue.index {
                resume()
            } else {
                jump(to: index)
            }
        }
        updateNowPlaying()
    }

    /// Records where the item in play got to, before it is replaced or the player is cleared. `finished` marks it as
    /// watched (the person moved on from the end card). Without `tellServer` only a download's place is kept: after a
    /// sign-out or profile switch a heartbeat would land on the wrong person.
    func leaveCurrentItem(finished: Bool = false, tellServer: Bool = true) {
        if tellServer && !ended { rememberMusic() }
        if !ended { report(finished: finished, leaving: true, tellServer: tellServer) }
        recordable = nil
    }

    /// On pause: a download keeps its place and asks for a sync; a stream tells the Engine.
    func persistPosition() {
        rememberMusic()
        // At the very end the finished report follows; a "paused here" sent beside it could overtake it.
        guard !ended, knownDuration.map({ player.currentTime().seconds < $0 - 0.5 }) ?? true else { return }
        report(finished: false)
    }

    private func report(finished: Bool, leaving: Bool = false, tellServer: Bool = true) {
        guard let recordable else { return }
        // AVQueuePlayer can already be on the next item by the time the previous item's end arrives.
        let advanced = finished && staged != nil && player.currentItem === staged?.item
        let raw = advanced ? (clock.duration ?? clock.position) : player.currentTime().seconds
        // The very start is not worth recording, and a failed item reads as zero.
        guard raw.isFinite, finished || raw >= 1 else { return }
        let duration = advanced ? clock.duration : knownDuration
        if recordable.isLocal {
            offline?.recordProgress(assetID: recordable.assetID, position: raw, duration: duration, finished: finished)
            offline?.scheduleSync()
        } else if let api, tellServer {
            let playing = !finished && !leaving && player.timeControlStatus != .paused
            let rate = speed
            Task {
                // Best effort: the next heartbeat carries the place again, and playback never waits on this.
                try? await api.playerHeartbeat(
                    assetID: recordable.assetID, isPlaying: playing, position: raw,
                    duration: duration, rate: rate, ended: finished
                )
            }
        }
    }

    private var knownDuration: Double? {
        if let seconds = player.currentItem?.duration.seconds, seconds.isFinite, seconds > 0 { return seconds }
        return manifest?.durationSeconds
    }

    /// Stops and clears the player: nothing is left for the lock screen or a headset to restart.
    func stop(tellServer: Bool = true) {
        let wasLoaded = current != nil
        // Closing the video is leaving the room: nothing is left to keep in step.
        together?.closed(tellServer: tellServer)
        leaveCurrentItem(tellServer: tellServer)
        generation += 1
        loadTask?.cancel()
        extrasTask?.cancel()
        ticker?.cancel()
        itemObservers = []
        pictureInPicture.stop()
        player.pause()
        cancelPreload()
        player.removeAllItems()
        resetItemState()
        playQueue = PlayQueue()
        queueSource = nil
        show = .none
        nowPlayingArtwork = nil
        sleepTimer = .off
        title = nil
        isPlaying = false
        loadState = .idle
        screen = nil
        clearNowPlaying()
        if wasLoaded { deactivateAudioSession() }
    }

    /// Closing Now playing carries on playing; closing the video player stops it (video never plays in the background).
    func closeScreen() {
        if screen == .video { stop() } else { screen = nil }
    }

    func openNowPlaying() {
        guard let current else { return }
        screen = current.kind.isVideo && kindIsKnown ? .video : .nowPlaying
    }

    // MARK: Observing

    private func observePlayer() {
        player.publisher(for: \.timeControlStatus)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] status in MainActor.assumeIsolated { self?.statusChanged(status) } }
            .store(in: &observers)
        player.publisher(for: \.isExternalPlaybackActive)
            .removeDuplicates()
            .receive(on: DispatchQueue.main)
            .sink { [weak self] active in MainActor.assumeIsolated { if active { self?.externalPlaybackStarted() } } }
            .store(in: &observers)
        timeObserver = player.addPeriodicTimeObserver(
            forInterval: CMTime(seconds: 0.25, preferredTimescale: 600), queue: .main
        ) { [weak self] _ in MainActor.assumeIsolated { self?.positionChanged() } }
    }

    private func statusChanged(_ status: AVPlayer.TimeControlStatus) {
        guard recordable != nil else { return }
        let playing = status != .paused
        guard playing != isPlaying else { return }
        isPlaying = playing
        // Paused by something else (headphones unplugged, a call, the Picture in Picture window).
        if !playing {
            pausedBySystemAt = Date()
            persistPosition()
        }
        updateNowPlaying()
    }

    private func positionChanged() {
        guard recordable != nil, !ended, staged == nil || player.currentItem !== staged?.item else { return }
        let seconds = player.currentTime().seconds
        guard seconds.isFinite else { return }
        clock.position = seconds
        if let duration = knownDuration, duration != clock.duration { clock.duration = duration }
        let index = Chapters.index(chapters, position: seconds)
        if index != chapterIndex {
            chapterIndex = index
            updateNowPlaying()
        }
        let words = SubtitleCues.text(cues, at: seconds)
        if words != clock.subtitleText { clock.subtitleText = words }
        checkSleepTimer()
        if current?.kind.isVideo == true { refreshEndCard() }
    }

    /// Once a second while something is loaded: progress, the lock screen, the Sleep timer and the end card.
    private func startTicker() {
        ticker?.cancel()
        ticker = Task { [weak self] in
            var seconds = 0
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(1))
                guard let self, !Task.isCancelled else { return }
                seconds += 1
                if self.isPlaying, let recordable = self.recordable {
                    if seconds % 10 == 0 { self.rememberMusic() }
                    if recordable.isLocal && seconds % 10 == 0 {
                        self.offline?.recordProgress(
                            assetID: recordable.assetID, position: self.player.currentTime().seconds, duration: self.knownDuration
                        )
                    }
                    if !recordable.isLocal && seconds % 15 == 0 { self.report(finished: false) }
                }
                self.checkSleepTimer()
                self.tickEndCard()
                if self.isPlaying { self.updateNowPlaying() }
            }
        }
    }

    private func checkSleepTimer() {
        guard sleepTimer != .off, isPlaying,
              SleepTimerRules.isDue(sleepTimer, now: Date(), position: clock.position) else { return }
        sleepTimer = .off
        pause()
    }

    // MARK: Recovering a stream

    private func streamFailed() {
        guard let recordable, !recordable.isLocal, recoveryAttempts < 1 else {
            if recordable != nil { fail("This title could not be played.", error: TuvimaClientError.noPlayableDelivery) }
            return
        }
        recoveryAttempts += 1
        reloadStream(play: isPlaying || current?.kind.isVideo != true)
    }

    private func recoverAfterNetworkChange() {
        guard isPlaying, recordable?.isLocal == false else { return }
        reloadStream(play: true)
    }

    /// Another device (an Apple TV) fetches a video by itself and cannot send this device's token, so a direct stream
    /// is exchanged for the converted one, whose address carries its own grant.
    private func externalPlaybackStarted() {
        guard current?.kind.isVideo == true, recordable?.isLocal == false,
              manifest?.recommendedDelivery == "direct-stream" else { return }
        reloadStream(delivery: "hls", play: true)
    }

    /// Puts a freshly asked-for stream of the same item back at the same place.
    func reloadStream(delivery: String? = nil, play: Bool) {
        guard let assetID = recordable?.assetID else { return }
        let wanted = generation
        let position = clock.position
        loadTask?.cancel()
        loadTask = Task { [weak self] in
            guard let self else { return }
            do {
                let answer = try await self.playableManifest(assetID, delivery: delivery, generation: wanted)
                let item = try await self.streamItem(answer)
                item.audioTimePitchAlgorithm = .timeDomain
                guard wanted == self.generation else { return }
                self.recordable = nil
                self.manifest = answer
                self.player.pause()
                self.install(item)
                await self.player.seek(to: Self.time(position), toleranceBefore: .zero, toleranceAfter: .zero)
                guard wanted == self.generation else { return }
                self.recordable = (assetID, false)
                self.loadState = .ready
                self.isPlaying = play
                if play { self.player.play() }
                if item.status == .failed { return self.streamFailed() }
                self.preloadMusic()
                await self.loadAudioChoices(item: item, generation: wanted)
            } catch {
                guard wanted == self.generation, !isCancellation(error) else { return }
                self.fail(self.failureMessage(error, record: nil, nextEpisode: false), error: error)
            }
        }
    }

    static func time(_ seconds: Double) -> CMTime { CMTime(seconds: seconds, preferredTimescale: 600) }
}

/// A failure whose words are already the ones to show.
struct PlayerFailure: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

@MainActor
private final class Once {
    var done = false
}

/// The answer of `work`, or nil when it fails or takes longer than `seconds`. The wait really ends then: with no
/// connection a request (or the token refresh before it) can otherwise sit for a very long time.
@MainActor
func briefly<T: Sendable>(seconds: Double = 2, _ work: @escaping @Sendable () async throws -> T?) async -> T? {
    let once = Once()
    return await withCheckedContinuation { (continuation: CheckedContinuation<T?, Never>) in
        let job = Task { @MainActor in
            // A failure and a late answer both read as "nothing to add".
            let value = (try? await work()) ?? nil
            guard !once.done else { return }
            once.done = true
            continuation.resume(returning: value)
        }
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(seconds))
            guard !once.done else { return }
            once.done = true
            job.cancel()
            continuation.resume(returning: nil)
        }
    }
}
