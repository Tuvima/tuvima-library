import AVFoundation
import Foundation
import TuvimaCore

// The side panels: opening and closing them, what their rows do, and bookmarks and lyrics.

extension TVPlayerController {
    func panel(_ id: TVPanelID) -> TVPanel {
        switch id {
        case .episodes:
            TVPanels.episodes(
                show, season: seasonIndex, lessons: kind == .lesson,
                now: TVPlayingNow(assetID: assetID, playing: wantsPlay, position: position, duration: duration),
                autoplay: autoplay
            )
        case .audioSubtitles:
            TVPanels.audioSubtitles(
                audio: audioTracks, subtitles: subtitleTracks, selectedSubtitle: selectedSubtitle, canFind: canFindSubtitles
            )
        case .subtitleAppearance:
            TVPanels.subtitleAppearance(
                style: SubtitleAppearance.style(preferences, device),
                background: SubtitleAppearance.background(preferences, device)
            )
        case .bookmarks:
            TVPanels.bookmarks(
                bookmarks, tab: bookmarkTab, position: position, loaded: bookmarksLoaded, failed: bookmarkFailed,
                confirmDelete: confirmDelete, ticksOn: device.showBookmarksOnTimeline ?? true
            )
        case .playbackSettings: TVPanels.playbackSettings(speed: speed, skip: skip)
        case .speed: TVPanels.speed(speed)
        case .skipBack: TVPanels.skipChoices(forward: false, current: skip.back)
        case .skipForward: TVPanels.skipChoices(forward: true, current: skip.forward)
        case .playbackInformation:
            TVPanels.playbackInformation(manifest?.informationLines(
                isDownload: false, deliveredHeight: Double(player.currentItem?.presentationSize.height ?? 0)
            ) ?? [])
        case .lyrics: TVPanels.lyrics(hasLyrics: hasLyrics, canFind: canFindLyrics)
        case .chapters:
            TVPanels.chapters(chapters, position: position, duration: duration, wholeBook: device.timelineWholeBook ?? false)
        case .chat: TVPanels.chat(chat?.state ?? WatchTogetherChatState())
        }
    }

    private var hasLyrics: Bool {
        if case .ready = lyrics { return true }
        return false
    }

    func openPanel(_ id: TVPanelID) {
        if panelID == id {
            focus.zone = .panel
            return
        }
        if panelID == .lyrics { closeLyrics() }
        panelID = id
        switch id {
        case .episodes:
            seasonIndex = show.seasons.firstIndex { $0.episodes.contains { $0.assetID == assetID } } ?? 0
        case .bookmarks:
            bookmarkTab = .mine
            bookmarkFailed = false
            confirmDelete = nil
            loadBookmarks()
        case .lyrics: openLyrics()
        case .chat: chat?.openPanel()
        default: break
        }
        panelFocus = TVPanelFocus(panel(id).initialIndex)
        focus.zone = .panel
        focus.panelOpen = true
        overlayVisible = true
    }

    /// Closing a panel never changes playback.
    func closePanel() {
        if panelID == .lyrics { closeLyrics() }
        if panelID == .chat { chat?.closePanel() }
        if let id = panelID {
            focus = TVControlsFocus.leavePanel(focus, panel: id, tools: screen.tools, closing: true)
        }
        panelID = nil
        scheduleHide()
    }

    /// Goes into a nested view of the open panel, focus on its starting row.
    private func enterPanel(_ id: TVPanelID) {
        panelID = id
        panelFocus = TVPanelFocus(panel(id).initialIndex)
    }

    func panelBack() {
        guard let parent = panelID?.parent else { return closePanel() }
        enterPanel(parent)
    }

    func panelPress(_ action: TVKeyAction) {
        guard let panelID else { return }
        let (next, effect) = TVPanelKeys.reduce(panel(panelID), panelFocus, action)
        panelFocus = next
        switch effect {
        case .activate(let key, let button): activate(key, button)
        case .choose(let segment, let option): choose(segment, option)
        case .adjust(let key, let delta): adjust(key, delta)
        case .leave: focus = TVControlsFocus.leavePanel(focus, panel: panelID, tools: screen.tools)
        case .none: break
        }
    }

    private func activate(_ key: String, _ button: String?) {
        if key == TVPanelKeys.headerClose { return closePanel() }
        if key == TVPanelKeys.headerBack { return panelBack() }
        let parts = key.split(separator: ":", maxSplits: 1).map(String.init)
        let value = parts.count > 1 ? parts[1] : ""
        switch panelID {
        case .episodes:
            if key == "season" {
                if !show.seasons.isEmpty { seasonIndex = (seasonIndex + 1) % show.seasons.count }
            } else if key == "autoplay" {
                let on = !autoplay
                updateDevice { $0.autoplay = on }
            } else if let id = UUID(uuidString: value), let episode = show.find(id) {
                switchEpisode(episode)
            }
        case .audioSubtitles:
            if key == "appearance" {
                enterPanel(.subtitleAppearance)
            } else if key == "find" {
                openFind(.subtitles)
            } else if key == "sub:off" {
                selectSubtitle(nil)
            } else if parts.first == "sub", let index = Int(value) {
                selectSubtitle(index)
            } else if parts.first == "audio", let index = Int(value) {
                selectAudio(index)
            }
        case .subtitleAppearance:
            if key == "reset-appearance" {
                updateDevice {
                    $0.subtitleStyle = nil
                    $0.subtitleBackground = nil
                }
            } else if parts.first == "style" {
                updateDevice { $0.subtitleStyle = value }
            } else if parts.first == "background" {
                updateDevice { $0.subtitleBackground = value }
            }
        case .bookmarks:
            if key == "add" {
                addBookmark()
            } else if key == "ticks" {
                updateDevice { $0.showBookmarksOnTimeline = !($0.showBookmarksOnTimeline ?? true) }
            } else if let id = UUID(uuidString: value), let bookmark = bookmarks.first(where: { $0.id == id }) {
                switch button {
                case "delete": confirmDelete = id
                case "delete-keep": confirmDelete = nil
                case "delete-yes": deleteBookmark(id)
                case "edit":
                    renaming = TVRenaming(id: id, note: bookmark.note ?? "", label: bookmark.label ?? "")
                default: seek(to: bookmark.positionSeconds)
                }
            }
        case .playbackSettings:
            switch key {
            case "speed": enterPanel(.speed)
            case "skip-back": enterPanel(.skipBack)
            case "skip-forward": enterPanel(.skipForward)
            case "info": enterPanel(.playbackInformation)
            case "reset-preferences": resetPlaybackPreferences()
            default: break
            }
        case .speed:
            if key == "reset-speed" {
                setSpeed(1)
            } else if parts.first == "preset", let preset = Double(value) {
                setSpeed(preset)
            }
        case .skipBack, .skipForward:
            if let seconds = Int(value) {
                let back = panelID == .skipBack
                updateDevice { if back { $0.skipBack = seconds } else { $0.skipForward = seconds } }
                panelBack()
            }
        case .chapters:
            if let index = Int(value), chapters.indices.contains(index) { seek(to: chapters[index].startSeconds) }
        case .lyrics:
            if key == "find" && canFindLyrics { openFind(.lyrics) }
        case .chat:
            activateChat(key)
        case .playbackInformation, nil:
            break
        }
    }

    private func choose(_ segment: String, _ option: String) {
        if segment == "tab" {
            bookmarkTab = option == "global" ? .global : .mine
            confirmDelete = nil
        } else if segment == "timeline" {
            updateDevice { $0.timelineWholeBook = option == "book" }
        }
    }

    private func adjust(_ key: String, _ delta: Int) {
        if key == "speed-fine" {
            setSpeed(TVPlayerLogic.steppedSpeed(speed, by: delta))
        } else if key == "season", !show.seasons.isEmpty {
            seasonIndex = min(max(seasonIndex + delta, 0), show.seasons.count - 1)
        }
    }

    // MARK: Playback settings

    func setSpeed(_ value: Double) {
        guard kind != .music else { return }
        speed = PlaybackSpeed.clamp(value)
        player.defaultRate = Float(speed)
        if wantsPlay { player.rate = Float(speed) }
        let chosen = speed
        let audiobook = kind == .audiobook
        updateDevice { if audiobook { $0.audiobookSpeed = chosen } else { $0.videoSpeed = chosen } }
        updateNowPlaying()
    }

    /// This television's choices go back to the profile's.
    private func resetPlaybackPreferences() {
        updateDevice { choices in
            choices.skipBack = nil
            choices.skipForward = nil
            choices.autoplay = nil
            choices.videoSpeed = nil
            choices.subtitleStyle = nil
            choices.subtitleBackground = nil
        }
        speed = PlayerSettingsRules.startSpeed(kind, preferences, device)
        player.defaultRate = Float(speed)
        if wantsPlay { player.rate = Float(speed) }
    }

    // MARK: Bookmarks

    func loadBookmarks() {
        guard canBookmark, let work = workID else { return }
        let wanted = generation
        Task {
            // A list that cannot be read shows as empty; the Engine decides what this profile may see.
            let list = try? await api.bookmarks(workID: work)
            guard wanted == generation else { return }
            bookmarks = list ?? []
            bookmarksLoaded = true
            rebuild()
        }
    }

    /// "Bookmark at {0}": saved at the moment it was pressed, at once, with no note.
    private func addBookmark() {
        guard canBookmark, let work = workID else { return }
        let wanted = generation
        let asset = assetID, at = position, length = duration
        bookmarkFailed = false
        Task {
            do {
                let added = try await api.addBookmark(workID: work, assetID: asset, position: at, duration: length, note: nil)
                if wanted == generation { bookmarks = bookmarks.filter { $0.id != added.id } + [added] }
            } catch {
                if wanted == generation { bookmarkFailed = true }
            }
            rebuild()
        }
    }

    private func deleteBookmark(_ id: UUID) {
        let wanted = generation
        confirmDelete = nil
        bookmarkFailed = false
        Task {
            do {
                try await api.deleteBookmark(id)
                if wanted == generation { bookmarks.removeAll { $0.id == id } }
            } catch {
                if wanted == generation { bookmarkFailed = true }
            }
            rebuild()
        }
    }

    /// The name typed on the system keyboard; the note stays as it was.
    func rename(_ change: TVRenaming) {
        let wanted = generation
        bookmarkFailed = false
        Task {
            do {
                guard BookmarkRules.fits(change.label) else {
                    bookmarkFailed = true
                    return rebuild()
                }
                let saved = try await api.updateBookmark(change.id, label: change.label, note: change.note)
                if wanted == generation { bookmarks = bookmarks.map { $0.id == saved.id ? saved : $0 } }
            } catch {
                if wanted == generation { bookmarkFailed = true }
            }
            rebuild()
        }
    }

    // MARK: Lyrics

    private func openLyrics() {
        canFindLyrics = false
        loadLyrics()
        let asset = assetID
        Task {
            // With no lyrics source switched on (or a profile that may not search) the footer row stays hidden.
            let ready = (try? await api.textTrackSources(assetID: asset, kind: .lyrics))?.isReady == true
            guard panelID == .lyrics, asset == assetID else { return }
            canFindLyrics = ready
            if focus.zone == .panel { panelFocus = TVPanelFocus(panel(.lyrics).initialIndex) }
            rebuild()
        }
    }

    private func closeLyrics() {
        canFindLyrics = false
        // A read still on its way is dropped.
        lyricsGeneration += 1
    }

    func loadLyrics(note: String? = nil) {
        lyricsGeneration += 1
        let wanted = lyricsGeneration
        let asset = assetID
        lyrics = .loading(note)
        Task {
            let answer: TVLyricsState
            do {
                if let track = PlayerTextTrack.lyrics(in: try await api.textTracks(assetID: asset)) {
                    let words = Lyrics.parse(try await api.textFile(
                        path: ClientRoutes.textTrackFile(assetID: asset, trackID: track.id)
                    ))
                    answer = words.lines.isEmpty ? .none : .ready(words)
                } else {
                    answer = .none
                }
            } catch {
                answer = .failed
            }
            guard wanted == lyricsGeneration else { return }
            lyrics = answer
            rebuild()
        }
    }
}
