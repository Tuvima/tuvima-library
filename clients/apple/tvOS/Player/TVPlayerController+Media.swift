import AVFoundation
import TuvimaCore

// What is read beside the item in play (the details, the show's episodes, audio and subtitle tracks) and the Find
// another window.

extension TVPlayerController {
    /// None of this holds playback up.
    func loadAround(item: AVPlayerItem, generation wanted: Int) async {
        if kind.isVideo {
            await loadAudioTracks(item: item, generation: wanted)
        }
        guard wanted == generation else { return }
        Task { await loadDetails(generation: wanted) }
        if kind.isVideo {
            Task {
                // Asked once, from settings alone: with no source switched on the footer row is not shown.
                let ready = (try? await api.textTrackSources(assetID: assetID, kind: .subtitles))?.isReady == true
                guard wanted == generation else { return }
                canFindSubtitles = ready
                rebuild()
            }
            await loadSubtitles(generation: wanted)
        }
    }

    /// The details page of what plays (the lines under the title, the rating card, the cover) and, for a show, its
    /// episodes.
    private func loadDetails(generation wanted: Int) async {
        if detail == nil {
            // Without it the title and the file's own cover still show.
            if let data = try? await api.fetchData(
                path: ClientRoutes.details(entityType: request.entityType, id: request.entityID)
            ) {
                let read = try? TVDetail.parse(data)
                guard wanted == generation else { return }
                detail = read
            }
        }
        guard wanted == generation else { return }
        showID = showID ?? TVPlayback.showID(request, detail: detail)
        if let showID, show.seasons.isEmpty {
            // No episode list: Previous, Next and the Episodes panel stay absent or dimmed, and the video plays on.
            if let read = try? await api.showEpisodes(showID: showID), wanted == generation {
                show = read
                if kind == .film && !read.seasons.isEmpty { kind = .episode }
            }
        }
        guard wanted == generation else { return }
        workID = TVPlayback.workID(request, episode: show.find(assetID), hasEpisodes: !show.seasons.isEmpty)
        seasonIndex = show.seasons.firstIndex { $0.episodes.contains { $0.assetID == assetID } } ?? 0
        rebuild()
        loadBookmarks()
        await loadCardArtwork(generation: wanted)
    }

    private func loadCardArtwork(generation wanted: Int) async {
        let asset = assetID
        guard let image = await tvPicture(entry.artworkPath, api: api), wanted == generation else { return }
        cardArtwork = (asset, image)
        updateNowPlaying()
    }

    // MARK: Audio

    private func loadAudioTracks(item: AVPlayerItem, generation wanted: Int) async {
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
        audioTracks = group.options.enumerated().map { offset, option in
            let track = facts.count == group.options.count ? facts[offset] : nil
            return TVAudioTrack(
                id: offset,
                name: option.displayName,
                codec: track?.codec,
                channels: track?.channels,
                selected: option == selected,
                commentary: option.hasMediaCharacteristic(.isAuxiliaryContent),
                described: option.hasMediaCharacteristic(.describesVideoForAccessibility)
            )
        }
        rebuild()
    }

    /// Changing audio keeps the position.
    func selectAudio(_ id: Int) {
        guard let group = audioGroup, group.options.indices.contains(id), let item = player.currentItem else { return }
        item.select(group.options[id], in: group)
        audioTracks = audioTracks.map {
            TVAudioTrack(
                id: $0.id, name: $0.name, codec: $0.codec, channels: $0.channels, selected: $0.id == id,
                commentary: $0.commentary, described: $0.described
            )
        }
    }

    // MARK: Subtitles

    /// While the Engine is still reading the subtitles out of the video, it is asked again.
    private func loadSubtitles(generation wanted: Int) async {
        var answer = manifest
        for _ in 0..<24 where answer?.subtitlesPreparing == true {
            subtitleTracks = answer?.subtitleTracks ?? []
            try? await Task.sleep(for: .seconds(5))
            guard wanted == generation else { return }
            answer = try? await api.playerManifest(assetID: assetID)
        }
        guard wanted == generation else { return }
        subtitleTracks = answer?.subtitleTracks ?? subtitleTracks
        let audioLanguage = audioGroup.flatMap { group in
            player.currentItem?.currentMediaSelection.selectedMediaOption(in: group)?.extendedLanguageTag
        }
        if let start = SubtitleChoice.starting(
            remembered: device.rememberedSubtitle, prefs: preferences,
            audioLanguage: audioLanguage, tracks: subtitleTracks
        ) {
            await showSubtitle(start, generation: wanted)
        }
        rebuild()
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
        }
    }

    private func showSubtitle(_ index: Int, generation wanted: Int) async {
        guard subtitleTracks.indices.contains(index), let path = subtitleTracks[index].deliveryUrl,
              let own = ClientRoutes.serverPicturePath(path) else { return }
        selectedSubtitle = index
        cues = []
        rebuild()
        do {
            let text = try await api.textFile(path: own)
            guard wanted == generation, selectedSubtitle == index else { return }
            cues = SubtitleCues.parse(text)
        } catch {
            // The file could not be read: the row is unticked, so the panel does not claim subtitles that are not there.
            if wanted == generation && selectedSubtitle == index { selectedSubtitle = nil }
        }
        rebuild()
    }

    // MARK: Find another

    func openFind(_ findKind: TextTrackKind) {
        guard manifest != nil, find == nil else { return }
        // The video stays paused behind the window; closing the window puts it back as it was.
        resumeAfterFind = wantsPlay
        pause()
        let lyricsKind = findKind == .lyrics
        let preferred = preferences?.subtitleLanguage
        // Lyrics are searched in the song's own language: no Language button.
        let languages = lyricsKind ? [] : FindAnotherLanguages.choices(
            preferred: preferred, others: [preferences?.audioLanguage] + subtitleTracks.map(\.language)
        )
        let asset = assetID
        let model = FindAnotherModel(
            service: FindAnotherEngine(api: api, assetID: asset, kind: findKind),
            kind: findKind,
            language: lyricsKind ? "" : FindAnotherLanguages.initial(preferred: preferred),
            languageChoices: languages,
            isEpisode: showID != nil,
            onApplied: { [weak self] result, language in
                self?.applied(findKind, asset: asset, trackID: result.trackId, language: language)
            }
        )
        let item = entry
        let name = PlayerText.join([item.showTitle, item.title]) ?? item.title
        find = TVFindWindowState(
            model: model, kind: findKind, itemName: name,
            keys: .initial(rowCount: 0, languageCount: languages.count, languageAvailable: !lyricsKind)
        )
        search(model) { await model.search() }
    }

    /// Runs a search, then puts focus on its first row (or on Cancel when there are none).
    private func search(_ model: FindAnotherModel, _ run: @escaping @MainActor () async -> Void) {
        findTask?.cancel()
        if var window = find {
            window.keys = .initial(
                rowCount: 0, languageCount: model.languageChoices.count, languageAvailable: model.offersLanguage,
                languageIndex: window.keys.languageIndex
            )
            window.paneLine = 0
            find = window
        }
        findTask = Task { [weak self] in
            await run()
            guard let self, !Task.isCancelled, var window = self.find, window.model === model else { return }
            let chosen = model.languageChoices.firstIndex { $0.caseInsensitiveCompare(model.language) == .orderedSame }
            window.keys = .initial(
                rowCount: model.items.count, languageCount: model.languageChoices.count,
                languageAvailable: model.offersLanguage, languageIndex: chosen ?? 0
            )
            self.find = window
        }
    }

    func findPress(_ action: TVKeyAction) {
        guard var window = find else { return }
        let model = window.model
        if model.isApplying { return }
        switch action {
        case .up, .down, .left, .right, .select, .back: break
        default: return
        }
        let before = window.keys
        let (keys, effect) = TVFindKeys.reduce(before, action)
        window.keys = keys
        if case .scrollPane(let step) = effect {
            let count = model.items.indices.contains(keys.row) ? model.items[keys.row].previewLines.count : 0
            window.paneLine = min(max(window.paneLine + step, 0), max(count - 1, 0))
        }
        if keys.row != before.row { window.paneLine = 0 }
        find = window
        // A row's one-second wait lives only while focus rests on it in the list.
        if before.zone == .list && keys.zone != .list { model.leaveList() }
        if before.zone != .list && keys.zone == .list { model.focus(keys.row) }
        switch effect {
        case .rowFocused(let row): model.focus(row)
        case .openFullWords(let row): model.tap(row)
        case .apply(let row):
            model.tap(row)
            Task { await model.useSelected() }
        case .chooseLanguage(let index):
            if model.languageChoices.indices.contains(index) {
                let language = model.languageChoices[index]
                search(model) { await model.choose(language: language) }
            }
        case .close: closeFind()
        default: break
        }
    }

    private func dismissFind() {
        findTask?.cancel()
        find?.model.close()
        find = nil
    }

    /// Back or Cancel: the window goes, the panel stays, the video goes on as it was.
    private func closeFind() {
        dismissFind()
        if resumeAfterFind { resume() }
        showOverlay()
    }

    /// Use this worked: close the window, then play on from the same place with the new words or subtitles.
    private func applied(_ findKind: TextTrackKind, asset: UUID, trackID: UUID?, language: String?) {
        guard asset == assetID, find != nil else { return }
        dismissFind()
        if findKind == .lyrics {
            // The Lyrics panel stays open and reads the new lyrics.
            loadLyrics(note: TVPanels.updatingLyrics)
            if resumeAfterFind { resume() }
            showOverlay()
            return
        }
        closePanel()
        let wanted = generation
        Task {
            await reloadSubtitles(trackID: trackID, language: language, generation: wanted)
            guard wanted == generation else { return }
            if resumeAfterFind { resume() }
            showOverlay()
        }
    }

    /// Reads the Engine's subtitle files again and switches the new one on. The video itself is not reloaded (the app
    /// draws subtitles over it), so the position stays where it was.
    private func reloadSubtitles(trackID: UUID?, language: String?, generation wanted: Int) async {
        var answer: PlayerManifest?
        for _ in 0..<24 {
            answer = try? await api.playerManifest(assetID: assetID)
            guard wanted == generation else { return }
            if answer?.subtitlesPreparing != true { break }
            try? await Task.sleep(for: .seconds(5))
        }
        guard wanted == generation, let tracks = answer?.subtitleTracks else { return }
        manifest = answer
        // The old rows' numbers mean nothing in the new list.
        selectedSubtitle = nil
        cues = []
        subtitleTracks = tracks
        if let chosen = FindAnotherSheetRules.chosenSubtitle(
            tracks, trackID: trackID, language: language ?? preferences?.subtitleLanguage
        ) {
            selectSubtitle(chosen)
        }
    }
}
