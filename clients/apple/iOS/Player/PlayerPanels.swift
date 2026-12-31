import SwiftUI
import TuvimaCore

// The panels of the players as iOS bottom sheets (contract "Panels"): a fixed header with the panel's name and Close
// (and the system's back arrow in a nested view), a scrolling middle and a fixed footer. Closing one never changes
// playback. The words and rows come from `TuvimaCore`.

struct PlayerPanelSheet: View {
    let panel: PlayerPanel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            content
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .topBarTrailing) { Button("Close") { dismiss() } }
                }
        }
        .presentationDetents([.medium, .large])
        .presentationDragIndicator(.visible)
        // Solid, so the words stay readable over a bright picture.
        .presentationBackground(TuvimaTokens.bgSurfaceRaised)
    }

    @ViewBuilder
    private var content: some View {
        switch panel {
        case .queue: QueuePanel()
        case .lyrics: LyricsPanel()
        case .chapters: ChaptersPanel()
        case .speed: SpeedPanel()
        case .sleepTimer: SleepTimerPanel()
        case .bookmarks: BookmarksPanel()
        case .settings: PlaybackSettingsPanel()
        case .audioSubtitles: AudioSubtitlesPanel()
        case .episodes: EpisodesPanel()
        }
    }
}

/// A selectable row with a check when it is the one in use.
struct CheckRow: View {
    let title: String
    var detail: String? = nil
    var checked = false
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).foregroundStyle(TuvimaTokens.textPrimary)
                    if let detail {
                        Text(detail).font(.caption).foregroundStyle(TuvimaTokens.textSecondaryColor)
                    }
                }
                Spacer()
                if checked { Image(systemName: "checkmark").foregroundStyle(TuvimaTokens.accentPrimaryHover) }
            }
            .frame(minHeight: TuvimaTokens.tapTarget)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(checked ? .isSelected : [])
    }
}

private extension View {
    /// The fixed footer of a panel.
    func panelFooter<Footer: View>(@ViewBuilder _ footer: () -> Footer) -> some View {
        safeAreaInset(edge: .bottom, spacing: 0) {
            footer()
                .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget)
                .padding(.horizontal, TuvimaTokens.space4)
                .padding(.vertical, TuvimaTokens.space2)
                .background(.bar)
        }
    }
}

// MARK: Queue

struct QueuePanel: View {
    @State private var confirmShare = false
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var localHistory = false
    var selection: Binding<Bool>? = nil
    private var history: Bool { selection?.wrappedValue ?? localHistory }

    var body: some View {
        let queue = playback.playQueue
        List {
            if queue.current?.kind == .music {
                Button("Save to Library queue") { confirmShare = true }
                    .confirmationDialog("Replace the queue on your other devices?", isPresented: $confirmShare) {
                        Button("Replace Library queue") { Task { await playback.transferMusic(send: true) } }
                    }
                if let message = playback.queueNotice { Text(message).font(.caption) }
            }
            Picker("List", selection: selection ?? $localHistory) {
                Text(queue.upNextLabel).tag(false)
                Text(QueueWords.history).tag(true)
            }
            .pickerStyle(.segmented)
            if !history && selection == nil {
                HStack {
                    Button { playback.setShuffle(!queue.isShuffled) } label: {
                        Image(systemName: "shuffle").frame(maxWidth: .infinity, minHeight: 48)
                    }
                    .accessibilityLabel("Shuffle")
                    .accessibilityValue(queue.isShuffled ? "On" : "Off")
                    .foregroundStyle(queue.isShuffled ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                    Button { playback.cycleRepeat() } label: {
                        Image(systemName: playback.repeatChoice == .one ? "repeat.1" : "repeat")
                            .frame(maxWidth: .infinity, minHeight: 48)
                    }
                    .accessibilityLabel("Repeat")
                    .accessibilityValue(String(describing: playback.repeatChoice))
                    .foregroundStyle(playback.repeatChoice == .off ? TuvimaTokens.textPrimary : TuvimaTokens.accentPrimaryHover)
                }
                .buttonStyle(.plain)
            }
            if history {
                ForEach(queue.history, id: \.index) { row(at: $0.index, $0.entry) }
            } else {
                if let current = queue.current {
                    Section(PlayerWords.nowPlaying) { row(at: queue.index, current) }
                }
                Section {
                    if !queue.upcoming.isEmpty {
                        Button(QueueWords.clear) { playback.clearUpcoming() }
                            .frame(minHeight: TuvimaTokens.tapTarget)
                    }
                    ForEach(Array(queue.upcoming.enumerated()), id: \.offset) { offset, entry in
                        row(at: queue.index + 1 + offset, entry)
                    }
                }
            }
        }
        .navigationTitle(QueueWords.title)
        .panelFooter {
            if let footer = QueueWords.footer(source: playback.queueSource) {
                Text(footer).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
            }
        }
    }

    private func row(at index: Int, _ entry: PlaybackQueueEntry) -> some View {
        HStack(spacing: TuvimaTokens.space3) {
            Button { if index != playback.playQueue.index { playback.jump(to: index) } } label: {
                HStack(spacing: TuvimaTokens.space3) {
                    ArtworkImage(path: entry.artworkPath)
                        .frame(width: 44, height: 44)
                        .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusSm))
                    VStack(alignment: .leading, spacing: 2) {
                        Text(entry.title).lineLimit(1)
                            .foregroundStyle(index == playback.playQueue.index
                                ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                        if let line = LockScreen.line2(entry) {
                            Text(line).font(.caption).foregroundStyle(TuvimaTokens.textSecondaryColor).lineLimit(1)
                        }
                    }
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            let actions = playback.playQueue.actions(at: index)
            if !actions.isEmpty {
                Menu {
                    ForEach(actions, id: \.self) { action in
                        Button(action.label, role: action == .remove ? .destructive : nil) {
                            playback.perform(action, at: index)
                        }
                    }
                } label: {
                    Image(systemName: "ellipsis")
                        .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                        .contentShape(Rectangle())
                }
                .accessibilityLabel("More actions for \(entry.title)")
            }
        }
    }
}

// MARK: Chapters

struct ChaptersPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock

    var reveal = 0

    var body: some View {
        let rows = ChapterPanel.rows(playback.chapters, position: clock.position, duration: clock.duration)
        ScrollViewReader { proxy in
            List {
                if let identity = ChapterPanel.identity(playback.chapters, position: clock.position, duration: clock.duration) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(identity.0).font(.headline)
                        Text(identity.1).font(.caption).foregroundStyle(TuvimaTokens.textSecondaryColor)
                    }
                }
                Section {
                    ForEach(rows) { row in
                        CheckRow(title: row.title, detail: row.detail, checked: row.finished) {
                            playback.seek(to: row.startSeconds)
                        }
                        .id(row.id)
                        .listRowBackground(row.current ? TuvimaTokens.bgSurfaceHover : nil)
                    }
                } footer: {
                    Text(ChapterPanel.hint)
                }
            }
            .onChange(of: reveal, initial: true) { _, _ in
                if let current = rows.first(where: \.current) {
                    proxy.scrollTo(current.id, anchor: .center)
                }
            }
        }
        .navigationTitle("Chapters")
        .panelFooter {
            HStack {
                Text(ChapterPanel.timelineShows).font(.footnote)
                Picker(ChapterPanel.timelineShows, selection: Binding(
                    get: { playback.device.timelineWholeBook == true },
                    set: { value in playback.updateDevice { $0.timelineWholeBook = value } }
                )) {
                    Text(ChapterPanel.chapter).tag(false)
                    Text(ChapterPanel.wholeBook).tag(true)
                }
                .pickerStyle(.segmented)
            }
        }
    }
}

// MARK: Playback speed

struct SpeedPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator

    var body: some View {
        List {
            Section(PlaybackSpeed.currentSpeed) {
                Text(PlaybackSpeed.label(playback.speed)).font(.title2.bold().monospacedDigit())
                Slider(
                    value: Binding(get: { playback.speed }, set: { playback.setSpeed($0) }),
                    in: PlaybackSpeed.minimum...PlaybackSpeed.maximum,
                    step: PlaybackSpeed.step
                )
                .accessibilityLabel("Playback speed")
                .accessibilityValue(PlaybackSpeed.label(playback.speed))
            }
            Section {
                ForEach(PlaybackSpeed.presets, id: \.self) { preset in
                    CheckRow(title: PlaybackSpeed.label(preset), checked: PlaybackSpeed.isTicked(preset, speed: playback.speed)) {
                        playback.setSpeed(preset)
                    }
                }
            }
        }
        .navigationTitle("Playback speed")
        .panelFooter { Button(PlaybackSpeed.reset) { playback.setSpeed(1) } }
    }
}

// MARK: Sleep timer

struct SleepTimerPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    @State private var customOpen = false
    @State private var custom = ""

    var body: some View {
        List {
            if playback.sleepTimer != .off {
                TimelineView(.periodic(from: .now, by: 1)) { context in
                    VStack(alignment: .leading, spacing: 4) {
                        Text(SleepTimerRules.lead(playback.sleepTimer, now: context.date) ?? "")
                            .font(.title3.bold().monospacedDigit())
                        Text(SleepTimerRules.runningNote)
                            .font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
                    }
                }
            }
            Section {
                ForEach(SleepTimerRules.choices(hasChapters: !playback.chapters.isEmpty)) { choice in
                    CheckRow(title: choice.label, checked: isChecked(choice)) { choose(choice) }
                }
                if customOpen {
                    HStack {
                        TextField("Minutes", text: $custom).keyboardType(.numberPad)
                        Button("Start") {
                            if let minutes = SleepTimerRules.parseCustomMinutes(custom) {
                                playback.sleepTimer = SleepTimerRules.after(minutes: minutes, now: Date())
                                customOpen = false
                                custom = ""
                            }
                        }
                        .disabled(SleepTimerRules.parseCustomMinutes(custom) == nil)
                    }
                    .frame(minHeight: TuvimaTokens.tapTarget)
                }
            } footer: {
                if customOpen { Text("Up to \(SleepTimerRules.maximumCustomMinutes) minutes") }
            }
        }
        .navigationTitle("Sleep timer")
        .panelFooter {
            if playback.sleepTimer != .off {
                HStack {
                    Button(SleepTimerRules.plusFive) {
                        playback.sleepTimer = SleepTimerRules.addingFive(playback.sleepTimer, now: Date())
                    }
                    .frame(maxWidth: .infinity)
                    Button(SleepTimerRules.cancel) { playback.sleepTimer = .off }
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.bordered)
            }
        }
    }

    private func isChecked(_ choice: SleepChoice) -> Bool {
        if case .endOfChapter = playback.sleepTimer { return choice.key == SleepTimerRules.endOfChapterKey }
        return false
    }

    private func choose(_ choice: SleepChoice) {
        if choice.key == SleepTimerRules.customKey {
            customOpen = true
        } else if choice.key == SleepTimerRules.endOfChapterKey {
            playback.sleepTimer = SleepTimerRules.endOfChapter(playback.chapters, position: clock.position, duration: clock.duration)
        } else if let minutes = Int(choice.key) {
            playback.sleepTimer = SleepTimerRules.after(minutes: minutes, now: Date())
        }
    }
}

// MARK: Bookmarks

struct BookmarksPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @Environment(\.dismiss) private var dismiss
    @State private var tab = BookmarkTab.mine
    @State private var note = ""
    @State private var query = ""
    @State private var editing: PlayerBookmark?
    @State private var editName = ""
    @State private var editNote = ""
    @State private var deleting: PlayerBookmark?

    var body: some View {
        let list = BookmarkRules.list(playback.bookmarks, tab: tab, query: query, loaded: playback.bookmarksLoaded)
        List {
            Section {
                AddBookmarkButton(note: $note)
                TextField(BookmarkRules.addNote, text: $note)
                    .frame(minHeight: TuvimaTokens.tapTarget)
                if !BookmarkRules.fits(note) {
                    Text("\(note.count) / \(BookmarkRules.maximumText)").font(.caption).foregroundStyle(.red)
                }
                if playback.bookmarkSaveFailed {
                    Text(BookmarkRules.couldNotSave).foregroundStyle(.red)
                }
            }
            if list.showChoice {
                Picker("Whose", selection: $tab) {
                    Text(list.mineLabel).tag(BookmarkTab.mine)
                    Text(list.globalLabel).tag(BookmarkTab.global)
                }
                .pickerStyle(.segmented)
            }
            if list.showSearch {
                TextField(BookmarkRules.search, text: $query)
                    .autocorrectionDisabled()
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
            Section {
                ForEach(list.rows) { row($0) }
                if let empty = list.emptyText {
                    Text(empty).foregroundStyle(TuvimaTokens.textSecondaryColor)
                }
            } footer: {
                if !list.rows.isEmpty { Text(BookmarkRules.hint) }
            }
        }
        .navigationTitle(BookmarkRules.title)
        .panelFooter {
            Toggle(BookmarkRules.showOnTimeline, isOn: Binding(
                get: { playback.device.showBookmarksOnTimeline != false },
                set: { value in playback.updateDevice { $0.showBookmarksOnTimeline = value } }
            ))
        }
        .task { await playback.loadBookmarks() }
        .navigationDestination(item: Binding(
            get: { editing?.id },
            set: { if $0 == nil { editing = nil } }
        )) { id in editor(id) }
        .confirmationDialog(
            "Delete this bookmark?",
            isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
            titleVisibility: .visible
        ) {
            Button("Delete", role: .destructive) {
                if let held = deleting { Task { await playback.deleteBookmark(held.id) } }
                deleting = nil
            }
            Button("Keep", role: .cancel) { deleting = nil }
        }
    }

    private func row(_ row: BookmarkRow) -> some View {
        HStack(spacing: TuvimaTokens.space3) {
            Button {
                playback.seek(to: row.bookmark.positionSeconds)
                dismiss()
            } label: {
                HStack(spacing: TuvimaTokens.space3) {
                    ArtworkImage(path: ClientRoutes.serverPicturePath(row.bookmark.frameUrl) ?? playback.current?.artworkPath)
                        .frame(width: playback.current?.kind.isVideo == true ? 78 : 44, height: 44)
                        .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusSm))
                    VStack(alignment: .leading, spacing: 2) {
                        Text(row.time).font(.subheadline.bold().monospacedDigit())
                        Text(PlayerText.join([row.words, row.byline]) ?? row.words)
                            .font(.caption).foregroundStyle(TuvimaTokens.textSecondaryColor).lineLimit(2)
                    }
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            if row.canChange {
                Menu {
                    Button("Edit") {
                        editName = row.bookmark.label ?? ""
                        editNote = row.bookmark.note ?? ""
                        editing = row.bookmark
                    }
                    Button("Delete", role: .destructive) { deleting = row.bookmark }
                } label: {
                    Image(systemName: "ellipsis")
                        .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                        .contentShape(Rectangle())
                }
                .accessibilityLabel("More actions for the bookmark at \(row.time)")
            }
        }
    }

    private func editor(_ id: UUID) -> some View {
        Form {
            TextField("Name", text: $editName)
            TextField("Note", text: $editNote, axis: .vertical)
            if playback.bookmarkSaveFailed { Text(BookmarkRules.couldNotSave).foregroundStyle(.red) }
        }
        .navigationTitle("Edit")
        .panelFooter {
            HStack {
                Button("Cancel") { editing = nil }.frame(maxWidth: .infinity)
                Button("Save") {
                    Task { if await playback.updateBookmark(id, label: editName, note: editNote) { editing = nil } }
                }
                .frame(maxWidth: .infinity)
                .disabled(!BookmarkRules.fits(editName) || !BookmarkRules.fits(editNote))
            }
            .buttonStyle(.bordered)
        }
    }
}

/// "Bookmark at 34:12": the one part of the panel that follows the clock.
private struct AddBookmarkButton: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    @Binding var note: String

    var body: some View {
        Button {
            let typed = note
            Task { if await playback.addBookmark(note: typed) { note = "" } }
        } label: {
            Label(BookmarkRules.bookmarkAt(clock.position), systemImage: "plus")
                .frame(maxWidth: .infinity, minHeight: TuvimaTokens.tapTarget)
        }
        .buttonStyle(.borderedProminent)
        .disabled(!BookmarkRules.fits(note))
    }
}

// MARK: Playback settings

/// A row appears only when the media and the app support it: music has neither speed nor skips.
struct PlaybackSettingsPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let kind = playback.current?.kind ?? .music
        List {
            if kind != .music {
                link("Playback speed", value: PlaybackSpeed.label(playback.speed)) { SpeedPanel() }
                link("Skip back", value: "\(playback.skip.back) s") { SkipChoicesPanel(forward: false) }
                link("Skip forward", value: "\(playback.skip.forward) s") { SkipChoicesPanel(forward: true) }
            }
            if kind.isVideo && PictureInPictureSupport.isSupported {
                Button("Picture-in-picture") {
                    dismiss()
                    playback.pictureInPicture.start()
                }
                .frame(minHeight: TuvimaTokens.tapTarget)
            }
            if kind != .audiobook {
                NavigationLink("Playback information") { PlaybackInformationPanel() }
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
        }
        .navigationTitle("Playback settings")
        .panelFooter {
            if kind != .music { Button("Reset playback preferences") { playback.resetPlaybackPreferences() } }
        }
    }

    private func link<Destination: View>(
        _ title: String, value: String, @ViewBuilder destination: () -> Destination
    ) -> some View {
        NavigationLink(destination: destination) { LabeledContent(title, value: value) }
            .frame(minHeight: TuvimaTokens.tapTarget)
    }
}

private struct SkipChoicesPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @Environment(\.dismiss) private var dismiss
    let forward: Bool

    var body: some View {
        let audio = playback.current?.kind.isVideo != true
        List {
            ForEach(PlayerSettingsRules.skipChoices(forward: forward, audio: audio), id: \.self) { seconds in
                CheckRow(title: "\(seconds) s", checked: seconds == (forward ? playback.skip.forward : playback.skip.back)) {
                    playback.updateDevice { if forward { $0.skipForward = seconds } else { $0.skipBack = seconds } }
                    playback.updateNowPlaying()
                    dismiss()
                }
            }
        }
        .navigationTitle(forward ? "Skip forward" : "Skip back")
    }
}

private struct PlaybackInformationPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator

    var body: some View {
        List {
            ForEach(playback.manifest?.informationLines(isDownload: playback.isDownload) ?? [], id: \.0) { line in
                LabeledContent(line.0, value: line.1)
            }
            LabeledContent("Source", value: playback.isDownload ? "Downloaded on this device" : "Streamed from your Library")
        }
        .navigationTitle("Playback information")
    }
}

// MARK: Audio & subtitles

struct AudioSubtitlesPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var canFind = false
    @State private var finding: FindAnotherRequest?
    /// Whether the video was playing when Find another opened: it pauses behind the sheet and goes back as it was.
    @State private var resumeAfterFind = false

    var body: some View {
        List {
            if playback.audioChoices.count > 1 {
                Section("Audio") {
                    ForEach(playback.audioChoices) { choice in
                        CheckRow(title: choice.name, detail: choice.detail, checked: choice.selected) {
                            playback.selectAudio(choice.id)
                        }
                    }
                }
            }
            Section("Subtitles") {
                CheckRow(title: "Off", checked: playback.selectedSubtitle == nil) { playback.selectSubtitle(nil) }
                ForEach(Array(playback.subtitleTracks.enumerated()), id: \.offset) { index, track in
                    if track.deliveryUrl == nil {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(track.rowName)
                            Text(PlayerWords.notSwitchable).font(.caption)
                        }
                        .foregroundStyle(TuvimaTokens.textMuted)
                        .frame(minHeight: TuvimaTokens.tapTarget)
                    } else {
                        CheckRow(title: track.rowName, checked: playback.selectedSubtitle == index) {
                            playback.selectSubtitle(index)
                        }
                    }
                }
                if playback.isDownload {
                    Text(PlayerWords.notInDownload).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
                }
            }
        }
        .navigationTitle("Audio & subtitles")
        .panelFooter {
            VStack(spacing: 0) {
                NavigationLink("Subtitle appearance") { SubtitleAppearancePanel() }
                    .frame(minHeight: TuvimaTokens.tapTarget)
                if canFind {
                    Button(FindAnotherWording.findSubtitlesEntry) { openFind() }
                        .frame(minHeight: TuvimaTokens.tapTarget)
                }
            }
        }
        .task(id: "\(playback.current?.assetID.uuidString ?? "")-\(playback.isDownload)") {
            canFind = false
            let answer = await playback.canFindAnother(.subtitles)
            if !Task.isCancelled { canFind = answer }
        }
        .onChange(of: playback.current?.assetID) { _, _ in finding = nil }
        .sheet(item: $finding, onDismiss: {
            if resumeAfterFind { playback.resume() }
            resumeAfterFind = false
        }) { request in
            FindAnotherSheetView(itemName: request.itemName, model: request.model)
        }
    }

    private func openFind() {
        guard let request = playback.findSubtitlesRequest() else { return }
        resumeAfterFind = playback.isPlaying
        playback.pause()
        finding = request
    }
}

private struct SubtitleAppearancePanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator

    var body: some View {
        let style = SubtitleAppearance.style(playback.preferences, playback.device)
        let background = SubtitleAppearance.background(playback.preferences, playback.device)
        List {
            Section("Style") {
                ForEach(SubtitleAppearance.styles, id: \.self) { value in
                    CheckRow(title: value, checked: value == style) { playback.updateDevice { $0.subtitleStyle = value } }
                }
            }
            Section {
                ForEach(SubtitleAppearance.backgrounds, id: \.self) { value in
                    CheckRow(title: value, checked: value == background) {
                        playback.updateDevice { $0.subtitleBackground = value }
                    }
                }
            } header: {
                Text("Background")
            } footer: {
                Text("Changes saved automatically")
            }
        }
        .navigationTitle("Subtitle appearance")
        .panelFooter {
            Button("Reset to default") {
                playback.updateDevice {
                    $0.subtitleStyle = nil
                    $0.subtitleBackground = nil
                }
            }
        }
    }
}

// MARK: Episodes and Lessons

struct EpisodesPanel: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @EnvironmentObject private var clock: PlayerClock
    @Environment(\.dismiss) private var dismiss
    @State private var seasonID: String?

    var body: some View {
        let lessons = playback.current?.kind == .lesson
        let seasons = playback.show.seasons
        let asset = playback.current?.assetID
        let season = seasons.first { $0.id == seasonID }
            ?? seasons.first { season in season.episodes.contains { $0.assetID == asset } }
            ?? seasons.first
        List {
            if let season {
                if !lessons && seasons.count > 1 {
                    Picker("Season", selection: Binding(get: { season.id }, set: { seasonID = $0 })) {
                        ForEach(seasons) { Text($0.title).tag($0.id) }
                    }
                }
                Section {
                    ForEach(season.episodes) { row($0) }
                } header: {
                    Text(EpisodePanel.count(season.episodes.count, lessons: lessons))
                }
            }
        }
        .navigationTitle(lessons ? "Lessons" : "Episodes")
        .panelFooter {
            Toggle(EpisodePanel.autoplay, isOn: Binding(
                get: { playback.autoplayOn },
                set: { value in
                    playback.updateDevice { $0.autoplay = value }
                    playback.refreshEndCard()
                }
            ))
        }
    }

    @ViewBuilder
    private func row(_ episode: ShowEpisode) -> some View {
        if let current = playback.current {
            let isCurrent = episode.assetID == current.assetID
            Button {
                if !isCurrent { playback.replaceCurrent(with: playback.entry(for: episode, after: current)) }
                dismiss()
            } label: {
                HStack(spacing: TuvimaTokens.space3) {
                    ArtworkImage(path: ClientRoutes.serverPicturePath(episode.stillPath) ?? current.artworkPath)
                        .frame(width: 96, height: 54)
                        .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusSm))
                    VStack(alignment: .leading, spacing: 2) {
                        Text(PlayerText.join([episode.number.map(String.init), episode.title]) ?? episode.title)
                            .foregroundStyle(isCurrent ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textPrimary)
                            .lineLimit(2)
                        if let detail = EpisodePanel.detail(
                            episode, currentAsset: current.assetID, playing: playback.isPlaying,
                            position: clock.position, duration: clock.duration
                        ) {
                            Text(detail).font(.caption).foregroundStyle(TuvimaTokens.textSecondaryColor).lineLimit(2)
                        }
                        if !isCurrent && playback.nextVideo?.assetID == episode.assetID {
                            Text("Up next").font(.caption2.bold()).foregroundStyle(TuvimaTokens.accentPrimaryHover)
                        }
                    }
                    Spacer(minLength: 0)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
        }
    }
}
