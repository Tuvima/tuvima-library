import AVFoundation
import TuvimaCore
import UIKit

/// One audio track of the item in play.
struct AudioChoice: Identifiable, Equatable {
    let id: Int
    let name: String
    let detail: String?
    var selected: Bool
}

// What is read around the item in play, and what the panels change: preferences and this device's choices, the cover,
// audio and subtitle tracks, the show's episodes, the end card, bookmarks, Favorite and Like.

extension PlaybackCoordinator {
    // MARK: Preferences and this device's choices

    /// Reads the signed-in person's device choices and, with `fetch`, their preferences (briefly: playback never
    /// waits long on them; without an answer the ones last read for them stand).
    func loadPreferences(fetch: Bool) async {
        let signedIn = await api?.currentProfileID
        profileID = signedIn
        device = DeviceChoiceStore.load(signedIn)
        if preferencesProfile != signedIn {
            preferences = nil
            preferencesProfile = signedIn
        }
        if fetch, let fresh = await briefly({ [api] in try await api?.playbackPreferences() }) {
            preferences = fresh
        }
    }

    func updateDevice(_ change: (inout PlayerDeviceChoices) -> Void) {
        change(&device)
        DeviceChoiceStore.save(device, profile: profileID)
    }

    var autoplayOn: Bool { PlayerSettingsRules.autoplay(preferences, device) }

    /// "Reset playback preferences": this device's choices for the kind in play go back to the profile's.
    func resetPlaybackPreferences() {
        guard let kind = current?.kind else { return }
        updateDevice { choices in
            choices.skipBack = nil
            choices.skipForward = nil
            if kind.isVideo {
                choices.autoplay = nil
                choices.videoSpeed = nil
                choices.subtitleStyle = nil
                choices.subtitleBackground = nil
            } else {
                choices.audiobookSpeed = nil
                choices.timelineWholeBook = nil
                choices.showBookmarksOnTimeline = nil
            }
        }
        setSpeed(PlayerSettingsRules.startSpeed(kind, preferences, device), remember: false)
    }

    // MARK: After the item starts

    func loadExtras(generation wanted: Int, item: AVPlayerItem) async {
        if isDownload { await loadDownloadFacts(generation: wanted) }
        guard wanted == generation else { return }
        // Beside the rest: a picture that is slow to come holds nothing up.
        Task { await loadArtworkImage(generation: wanted) }
        guard wanted == generation, let entry = current else { return }
        if entry.kind == .music {
            await loadSongState(generation: wanted)
            if wanted == generation, chapters.isEmpty, let work = entry.workID,
               let container = manifest?.technical?.container?.lowercased(), ["flac", "ape", "wv"].contains(container),
               let tracks = await briefly({ [api] in try await api?.albumTracks(workID: work, assetID: entry.assetID) }),
               wanted == generation {
                chapters = tracks
            }
        }
        if entry.kind.isVideo {
            await loadAudioChoices(item: item, generation: wanted)
            await loadShow(generation: wanted)
        }
        await loadBookmarks()
        if entry.kind.isVideo { await loadSubtitles(generation: wanted) }
    }

    /// A download's chapters and the person's preferences, when the Engine can be reached.
    private func loadDownloadFacts(generation wanted: Int) async {
        guard let entry = current else { return }
        let assetID = entry.assetID
        let answer = await briefly { [api] in try await api?.playerManifest(assetID: assetID) }
        await loadPreferences(fetch: true)
        guard wanted == generation else { return }
        manifest = answer
        if let fresh = answer?.chapters, !fresh.isEmpty { chapters = fresh }
        setSpeed(PlayerSettingsRules.startSpeed(entry.kind, preferences, device), remember: false)
        updateNowPlaying()
    }

    private func loadArtworkImage(generation wanted: Int) async {
        guard let entry = current else { return }
        var image: UIImage?
        if let record = offline?.record(for: entry.assetID), let file = offline?.artworkFileURL(for: record) {
            image = UIImage(contentsOfFile: file.path)
        }
        if image == nil { image = await loadArtwork(path: entry.artworkPath, api: api) }
        guard wanted == generation, let image else { return }
        nowPlayingArtwork = (entry.assetID, image)
        updateNowPlaying()
    }

    // MARK: Audio tracks

    func loadAudioChoices(item: AVPlayerItem, generation wanted: Int) async {
        // The system's own captions stay off: the Engine's subtitle files are drawn over the picture.
        if let legible = try? await item.asset.loadMediaSelectionGroup(for: .legible) {
            item.select(nil, in: legible)
        }
        guard let group = try? await item.asset.loadMediaSelectionGroup(for: .audible), wanted == generation else { return }
        audioGroup = group
        if let preferred = preferences?.audioLanguage,
           let match = group.options.first(where: { TrackLanguage.matches($0.extendedLanguageTag, preferred) }) {
            item.select(match, in: group)
        }
        let selected = item.currentMediaSelection.selectedMediaOption(in: group)
        let facts = manifest?.audioTracks ?? []
        audioChoices = group.options.enumerated().map { offset, option in
            let track = facts.count == group.options.count ? facts[offset] : nil
            return AudioChoice(
                id: offset,
                name: option.displayName,
                detail: PlayerText.join([track?.codec?.uppercased(), track?.channels.map { "\($0) ch" }]),
                selected: option == selected
            )
        }
    }

    func selectAudio(_ id: Int) {
        guard let group = audioGroup, group.options.indices.contains(id), let item = player.currentItem else { return }
        item.select(group.options[id], in: group)
        audioChoices = audioChoices.map { AudioChoice(id: $0.id, name: $0.name, detail: $0.detail, selected: $0.id == id) }
    }

    // MARK: Subtitles

    /// A download holds no subtitle files. While the Engine is still reading them out of the video, it is asked again.
    private func loadSubtitles(generation wanted: Int) async {
        guard !isDownload, let assetID = current?.assetID else { return }
        var answer = manifest
        for _ in 0..<24 where answer?.subtitlesPreparing == true {
            subtitleTracks = answer?.subtitleTracks ?? []
            try? await Task.sleep(for: .seconds(5))
            guard wanted == generation, !Task.isCancelled else { return }
            answer = try? await api?.playerManifest(assetID: assetID)
        }
        guard wanted == generation else { return }
        subtitleTracks = answer?.subtitleTracks ?? subtitleTracks
        let audioLanguage = audioGroup.flatMap { group in
            player.currentItem?.currentMediaSelection.selectedMediaOption(in: group)?.extendedLanguageTag
        }
        let start = SubtitleChoice.starting(
            remembered: device.rememberedSubtitle, prefs: preferences,
            audioLanguage: audioLanguage, tracks: subtitleTracks
        )
        if let start { await showSubtitle(start, generation: wanted) }
    }

    /// The person's pick in Audio & subtitles (nil is Off), remembered for the next video.
    func selectSubtitle(_ index: Int?) {
        let wanted = generation
        if let index, subtitleTracks.indices.contains(index) {
            let language = subtitleTracks[index].language
            updateDevice { $0.rememberedSubtitle = SubtitleChoice.remember(language: language, previous: $0.rememberedSubtitle) }
            Task { await showSubtitle(index, generation: wanted) }
        } else {
            updateDevice { $0.rememberedSubtitle = SubtitleChoice.off }
            selectedSubtitle = nil
            cues = []
            clock.subtitleText = nil
        }
    }

    private func showSubtitle(_ index: Int, generation wanted: Int) async {
        guard subtitleTracks.indices.contains(index), let path = subtitleTracks[index].deliveryUrl, let api else { return }
        selectedSubtitle = index
        cues = []
        clock.subtitleText = nil
        do {
            let text = try await api.textFile(path: path)
            guard wanted == generation, selectedSubtitle == index else { return }
            cues = SubtitleCues.parse(text)
            clock.subtitleText = SubtitleCues.text(cues, at: clock.position)
        } catch {
            // The file could not be read: the row is unticked, so the panel does not claim subtitles that are not there.
            if wanted == generation && selectedSubtitle == index { selectedSubtitle = nil }
        }
    }

    // MARK: Episodes and the end card

    private func loadShow(generation wanted: Int) async {
        guard let entry = current, entry.kind != .film, let showID = entry.showID else {
            show = .none
            return
        }
        // A download may be playing with no connection, so it does not wait long.
        let patience: Double = isDownload ? 2 : 20
        let assetID = entry.assetID
        if show.find(assetID) == nil {
            // Offline or refused: no Episodes panel, and the next episode comes from the downloads.
            show = await briefly(seconds: patience) { [api] in try await api?.showEpisodes(showID: showID) } ?? .none
        }
        guard wanted == generation, let now = current else { return }
        if let episode = show.find(now.assetID) {
            // The episode's own title and numbers, now that they are known.
            showEpisode(self.entry(for: episode, after: now))
            updateNowPlaying()
        }
        let playing = now.assetID
        let answer = await briefly(seconds: patience) { [api] in
            try await api?.nextEpisodes(showID: showID, afterAssetID: playing, count: 3).episodes
        }
        guard wanted == generation else { return }
        upNext = answer ?? DownloadedEpisodes
            .after(offline?.records ?? [], showID: showID, currentAsset: playing, now: Date())
            .map { NextEpisode(download: $0) }
        updateNowPlaying()
    }

    func entry(for episode: ShowEpisode, after previous: PlaybackQueueEntry) -> PlaybackQueueEntry {
        PlaybackQueueEntry(
            assetID: episode.assetID, title: episode.title.isEmpty ? previous.title : episode.title,
            artworkPath: ClientRoutes.serverPicturePath(episode.stillPath) ?? previous.artworkPath, kind: previous.kind,
            durationSeconds: episode.durationSeconds, workID: episode.workID, showID: previous.showID,
            showTitle: show.showTitle ?? previous.showTitle, seasonNumber: episode.season, episodeNumber: episode.number
        )
    }

    /// What follows the video in play: the next of the queue, else the show's next episode.
    var nextVideo: PlaybackQueueEntry? {
        guard let current, current.kind.isVideo else { return nil }
        if let queued = playQueue.upcoming.first { return queued }
        guard current.kind != .film else { return nil }
        if let next = upNext.first(where: { $0.assetId != current.assetID }) {
            if let known = show.find(next.assetId) { return entry(for: known, after: current) }
            return PlaybackQueueEntry(
                assetID: next.assetId, title: next.title ?? "Next episode", artworkPath: ClientRoutes.serverPicturePath(next.stillUrl),
                kind: current.kind, workID: next.workId, showID: current.showID, showTitle: current.showTitle,
                seasonNumber: next.seasonNumber, episodeNumber: next.episodeNumber
            )
        }
        return show.neighbours(of: current.assetID).next.map { entry(for: $0, after: current) }
    }

    /// The end card offers the next episode or lesson.
    func refreshEndCard() {
        guard let current, current.kind == .episode || current.kind == .lesson, nextVideo != nil else {
            if endCardOffer != .none { endCardOffer = .none }
            return
        }
        let offer = NextEpisodeRules.offer(
            position: clock.position, duration: clock.duration, segments: manifest?.segments ?? [],
            autoplay: autoplayOn, ended: ended, cancelled: endCardCancelled
        )
        if offer == .none { endCardElapsed = 0 }
        if offer != endCardOffer { endCardOffer = offer }
        let left = offer == .countdown ? max(0, NextEpisodeRules.countdownSeconds - endCardElapsed) : nil
        if left != endCardSecondsLeft { endCardSecondsLeft = left }
    }

    func tickEndCard() {
        guard endCardOffer == .countdown, !endCardClosed else { return }
        let visible = pictureInPictureActive
            || (screen == .video && UIApplication.shared.applicationState == .active)
        guard NextEpisodeRules.shouldTick(visible: visible, playing: isPlaying, ended: ended) else { return }
        endCardElapsed += 1
        refreshEndCard()
        if endCardElapsed >= NextEpisodeRules.countdownSeconds { goToNextItem(afterEnd: true) }
    }

    /// Cancel stops a running countdown (the card stays); on a card with no countdown it closes the card.
    func cancelEndCard() {
        if endCardOffer == .countdown {
            endCardCancelled = true
            refreshEndCard()
        } else {
            endCardClosed = true
        }
    }

    // MARK: Bookmarks

    var canBookmark: Bool {
        current.map { PlayerControls.canBookmark(kind: $0.kind, workID: $0.workID) } ?? false
    }

    func loadBookmarks() async {
        guard canBookmark, let work = current?.workID, let api else { return }
        let wanted = generation
        do {
            let list = try await api.bookmarks(workID: work)
            guard wanted == generation else { return }
            bookmarks = list
            bookmarksLoaded = true
            bookmarkSaveFailed = false
        } catch {
            // Not read: the panel asks again when it opens.
            if wanted == generation { bookmarksLoaded = false }
        }
    }

    /// "Bookmark at {0}": saved at the moment it was pressed. True when the Engine kept it.
    func addBookmark(note: String) async -> Bool {
        guard canBookmark, let entry = current, let work = entry.workID, let api else { return false }
        let wanted = generation
        bookmarkSaveFailed = false
        do {
            let added = try await api.addBookmark(
                workID: work, assetID: entry.assetID, position: clock.position, duration: clock.duration, note: note
            )
            if wanted == generation { bookmarks = bookmarks.filter { $0.id != added.id } + [added] }
            return true
        } catch {
            if wanted == generation { bookmarkSaveFailed = true }
            return false
        }
    }

    func updateBookmark(_ id: UUID, label: String, note: String) async -> Bool {
        guard let api else { return false }
        bookmarkSaveFailed = false
        do {
            let changed = try await api.updateBookmark(id, label: label, note: note)
            bookmarks = bookmarks.map { $0.id == id ? changed : $0 }
            return true
        } catch {
            bookmarkSaveFailed = true
            return false
        }
    }

    func deleteBookmark(_ id: UUID) async {
        guard let api else { return }
        bookmarkSaveFailed = false
        do {
            try await api.deleteBookmark(id)
            bookmarks.removeAll { $0.id == id }
        } catch {
            bookmarkSaveFailed = true
        }
    }

    // MARK: Favorite, Like and Dislike

    private func loadSongState(generation wanted: Int) async {
        guard let song = current?.workID, let api else { return }
        // Unread, both buttons show as not chosen and a press still works.
        let saved = try? await api.isSongSaved(song)
        let chosen = try? await api.songReaction(song)
        guard wanted == generation else { return }
        songSaved = saved
        reaction = chosen
    }

    /// A press shows at once and goes back if the Engine said no.
    func toggleFavorite() {
        guard let song = current?.workID, let api else { return }
        let before = songSaved
        let after = !(before ?? false)
        songSaved = after
        let wanted = generation
        Task {
            do { try await api.setSongSaved(song, after) } catch { if wanted == generation { songSaved = before } }
        }
    }

    func press(_ pressed: SongReaction) {
        guard let song = current?.workID, let api else { return }
        let before = reaction
        let after = SongReaction.after(before, pressed: pressed)
        reaction = after
        let wanted = generation
        Task {
            do { try await api.setSongReaction(song, after) } catch { if wanted == generation { reaction = before } }
        }
    }
}

/// This device's player choices, one set per person (the phone is shared by the people who sign in on it).
enum DeviceChoiceStore {
    private static func key(_ profile: UUID?) -> String { "tuvima.player.\(profile?.uuidString.lowercased() ?? "none")" }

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
