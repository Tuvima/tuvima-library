import SwiftUI
import TuvimaCore

/// A title's details: poster, title, year, runtime, synopsis, cast, editions, Play or Resume (an album plays its songs,
/// with Shuffle), Download and Download all, and the My List plus with a "..." menu (Edit in browser for an adult). The single-file Play and Download
/// appear when the page knows the file: from a card that names it, or from the page's own list of files.
struct DetailView: View {
    @EnvironmentObject private var environment: AppEnvironment
    let route: DetailRoute

    var body: some View {
        DetailPageView(route: route, store: environment.saved, downloads: environment.downloads)
    }
}

private struct DetailPageView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var playback: PlaybackCoordinator
    @Environment(\.treatAsKids) private var treatAsKids
    @Environment(\.openURL) private var openURL
    let route: DetailRoute
    @ObservedObject var store: SavedStore
    @ObservedObject var downloads: OfflineDownloadManager
    @State private var selectedChild: DetailChild?
    @State private var state: LoadState<DetailAnswer> = .loading
    /// What the last "Download all" did, said in a line of words.
    @State private var note: String?
    @State private var choosingBatch = false
    /// A film's Download sheet (state, size and what the copy holds); other titles download at once.
    @State private var choosingFilmDownload = false

    private var answer: DetailAnswer? {
        if case .loaded(let value) = state { return value }
        return nil
    }

    private var savedKey: SavedKey? {
        guard let answer else { return nil }
        return SavedLogic.key(
            entityType: route.entityType,
            id: route.id.uuidString,
            showID: answer.listing.showID?.uuidString
        )
    }

    var body: some View {
        content
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItemGroup(placement: .topBarTrailing) {
                    SavedToggle(store: store, key: savedKey)
                    menu
                }
            }
            .sheet(isPresented: Binding(get: { selectedChild != nil }, set: { if !$0 { selectedChild = nil } })) {
                if let child = selectedChild {
                    VStack(alignment: .leading, spacing: 16) {
                        Text(child.groupTitle).font(.caption)
                        Text(child.title).font(.headline)
                        if let subtitle = child.subtitle { Text(subtitle) }
                        Button("Play") {
                            selectedChild = nil
                            let entry = PlaybackQueueEntry(assetID: child.assetID, title: child.title,
                                subtitle: child.subtitle, artworkPath: child.artworkPath,
                                kind: child.entityType == "tvEpisode" ? .episode : child.entityType == "musicTrack" ? .music : .audiobook,
                                showID: child.showID)
                            playback.play(queue: [entry], source: child.groupTitle)
                        }.buttonStyle(.borderedProminent)
                    }.padding().presentationDetents([.medium, .large]).presentationDragIndicator(.visible)
                }
            }
            .sheet(isPresented: $choosingBatch) {
                if let answer {
                    DownloadAllSheet(groups: answer.listing.groups) { scope in
                        note = downloads.downloadBatch(
                            scope.children,
                            parentTitle: answer.page.title,
                            showID: answer.listing.showID
                                ?? (OfflineLogic.isShowEntity(route.entityType) ? route.id : nil)
                        )
                    }
                }
            }
            .sheet(isPresented: $choosingFilmDownload) {
                if let answer, let asset = route.assetID {
                    FilmDownloadSheetView(manager: downloads, item: item(asset, answer.page), workID: route.id)
                }
            }
            .task {
                store.ensureLoaded()
                if case .loaded = state { return }
                await load()
            }
    }

    @ViewBuilder
    private var menu: some View {
        let items = menuItems
        if !items.isEmpty {
            Menu {
                ForEach(items) { entry in
                    Button(entry.label) { pick(entry.action) }.disabled(!entry.enabled)
                }
            } label: {
                Image(systemName: "ellipsis")
                    .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                    .contentShape(Rectangle())
            }
            .accessibilityLabel("More actions")
        }
    }

    private var menuItems: [DetailMenuItem] {
        guard let answer else { return [] }
        let held = route.assetID.flatMap { downloads.record(for: $0) }
        let kind = OfflineLogic.downloadKind(forEntityType: route.entityType)
        let label: String
        switch held?.state {
        case nil: label = "Download"
        case .complete: label = "Downloaded"
        case .failed: label = "Retry download"
        default: label = "Downloading"
        }
        return DetailMenuLogic.items(
            canSave: savedKey != nil && store.titles != nil,
            isSaved: savedKey.map { store.titles?.contains($0) == true } ?? false,
            canDownload: route.assetID != nil && (kind != .excluded || ReadingManifest.supports(route.entityType)),
            downloadLabel: label,
            downloadEnabled: (held == nil || held?.state == .failed) && (!ReadingManifest.supports(route.entityType) || downloads.fetchingBook == nil),
            canDownloadNextEpisodes: OfflineLogic.isShowEntity(route.entityType),
            canDownloadAll: OfflineBatchLogic.offersBatch(answer.listing.groups),
            canEdit: editURL != nil
        )
    }

    /// This title's own page on the Dashboard; nil for a Kids profile and for a title the Dashboard cannot open. The
    /// link carries no sign-in.
    private var editURL: URL? {
        guard EditInBrowser.isOffered(treatAsKids: treatAsKids), let answer, let api = environment.api else { return nil }
        let showID = OfflineLogic.isShowEntity(route.entityType) ? route.id : answer.listing.showID
        return EditInBrowser.pageURL(
            serverAddress: api.origin.absoluteString,
            entityType: route.entityType,
            id: route.id.uuidString.lowercased(),
            showID: showID?.uuidString.lowercased()
        ).flatMap(URL.init(string:))
    }

    private func pick(_ action: DetailMenuAction) {
        switch action {
        case .toggleMyList:
            if let savedKey { store.toggle(savedKey) }
        case .download:
            guard let asset = route.assetID else { return }
            if ReadingManifest.supports(route.entityType) {
                downloads.keepBook(asset, entity: route.entityType)
            } else if downloads.record(for: asset)?.state == .failed {
                downloads.resume(asset)
                note = "Trying this download again. Track it under Downloads."
            } else if FilmVersionWords.isFilmEntity(route.entityType) {
                choosingFilmDownload = true
            } else if let answer {
                let kind = OfflineLogic.downloadKind(forEntityType: route.entityType)
                downloads.requestDownload(item(asset, answer.page).request(profileKey: OfflineLogic.profileKey(for: kind)))
            }
        case .downloadNextEpisodes:
            downloadNextEpisodes()
        case .downloadAll:
            choosingBatch = true
        case .editInBrowser:
            guard let url = editURL else { return }
            openURL(url) { opened in
                if !opened { note = EditInBrowser.noBrowser }
            }
        }
    }

    @ViewBuilder
    private var content: some View {
        switch state {
        case .loading:
            ProgressView("Loading details…")
        case .failed(let message):
            LoadFailedView(message: message) { Task { await load() } }
        case .loaded(let answer):
            let detail = answer.page
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    header(detail)
                    if let note {
                        Text(note).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
                    }
                    if store.changeFailed {
                        Text(MyListLogic.couldNotChange).font(.footnote).foregroundStyle(.red)
                    }
                    actions(answer)
                    if let tagline = detail.tagline, !tagline.isEmpty {
                        Text(tagline).font(.headline)
                    }
                    if let description = detail.description, !description.isEmpty {
                        Text(description)
                    }
                    ForEach(answer.listing.groups, id: \.key) { group in
                        let rows = group.children.filter { ["tvEpisode", "audiobook", "musicTrack"].contains($0.entityType) }
                        if !rows.isEmpty {
                            Text(group.title).font(.headline)
                            ForEach(rows, id: \.self) { child in
                                Button { selectedChild = child } label: {
                                    HStack {
                                        ArtworkImage(path: child.artworkPath)
                                            .frame(width: 110, height: 68).clipped()
                                        VStack(alignment: .leading) {
                                            Text(child.title).font(.body.bold())
                                            if let subtitle = child.subtitle { Text(subtitle).font(.caption) }
                                        }
                                        Spacer()
                                        Image(systemName: "ellipsis")
                                    }
                                }.buttonStyle(.plain)
                            }
                        }
                    }
                    cast(detail)
                    editions(detail)
                }
                .padding()
            }
        }
    }

    private func header(_ detail: DetailPage) -> some View {
        HStack(alignment: .top, spacing: 16) {
            ArtworkImage(path: detail.posterPath)
                .frame(width: 120, height: 180)
                .clipShape(RoundedRectangle(cornerRadius: 10))
            VStack(alignment: .leading, spacing: 6) {
                Text(detail.title).font(.title2.bold())
                if let subtitle = detail.subtitle, !subtitle.isEmpty {
                    Text(subtitle).font(.subheadline).foregroundStyle(.secondary)
                }
                if let summary = detail.facts?.summary, !summary.isEmpty {
                    Text(summary).font(.subheadline)
                }
                if let genres = detail.facts?.genres, !genres.isEmpty {
                    Text(genres.joined(separator: " · ")).font(.caption).foregroundStyle(.secondary)
                }
            }
        }
    }

    private func item(_ asset: UUID, _ detail: DetailPage) -> DownloadItem {
        DownloadItem(
            assetID: asset,
            title: detail.title,
            subtitle: detail.subtitle,
            artworkPath: detail.posterPath,
            entityType: route.entityType,
            showID: OfflineLogic.isShowEntity(route.entityType) ? route.id : nil,
            workID: FilmVersionWords.isFilmEntity(route.entityType) ? route.id : nil
        )
    }

    @ViewBuilder
    private func actions(_ answer: DetailAnswer) -> some View {
        let detail = answer.page
        let target = DetailPlayTarget.resolve(
            assetID: route.assetID,
            groups: answer.listing.groups,
            title: detail.title,
            artist: detail.subtitle,
            artworkPath: detail.posterPath
        )
        let offersBatch = OfflineBatchLogic.offersBatch(answer.listing.groups)
        HStack {
            if target != .nothing {
                Button {
                    play(target, detail, shuffled: false)
                } label: {
                    if case .oneFile = target, detail.isInProgress {
                        Label(HomeHeroLogic.resume, systemImage: "play.fill")
                    } else {
                        Label(ListPlay.play, systemImage: "play.fill")
                    }
                }
                .buttonStyle(.borderedProminent)
            }
            if target.offersShuffle {
                Button {
                    play(target, detail, shuffled: true)
                } label: {
                    Label(ListPlay.shuffle, systemImage: "shuffle")
                }
                .buttonStyle(.bordered)
                Button("Radio") {
                    Task {
                        guard let api = environment.api, let binding = await api.profileBinding else { return }
                        let tracks = try? await ProfileScope.$bound.withValue(binding) {
                            try await api.albumRadio(route.id)
                        }
                        guard !Task.isCancelled, environment.api === api, await api.profileBinding == binding else { return }
                        if let tracks, let request = ListPlay.request(tracks, source: "Album radio") {
                            playback.play(request)
                        } else {
                            note = "No radio songs available for this album."
                        }
                    }
                }.buttonStyle(.bordered)
            }
            if let asset = route.assetID {
                // On a film's page Download is one more icon in the icon row; its sheet carries the state and the Download button.
                DownloadControl(item: item(asset, detail), compact: FilmVersionWords.isFilmEntity(route.entityType))
                    .buttonStyle(.bordered)
            }
        }
        if target != .nothing {
            PlayElsewhereButton { play(target, detail, shuffled: false) }
        }
        if route.assetID != nil, OfflineLogic.isShowEntity(route.entityType) {
            Button {
                downloadNextEpisodes()
            } label: {
                Label("Download next episodes", systemImage: "arrow.down.circle")
            }
            .buttonStyle(.bordered)
        }
        if offersBatch {
            Button(DetailMenuLogic.downloadAllLabel) { choosingBatch = true }
                .buttonStyle(.bordered)
        }
        if target == .nothing && !offersBatch {
            Text("Play and Download appear when you open a title from Home, a Library or a Collection.")
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
    }

    private func play(_ target: DetailPlayTarget, _ detail: DetailPage, shuffled: Bool) {
        switch target {
        case .nothing:
            return
        case .songs(let songs):
            let request = shuffled
                ? ListPlay.shuffledRequest(songs, source: detail.title)
                : ListPlay.request(songs, source: detail.title)
            if let request { playback.play(request) }
        case .oneFile(let asset):
            playback.play(.details(
                // An audiobook found by search comes as a plain work; its file is still a book.
                entityType: route.assetID == nil ? "audiobook" : route.entityType,
                id: route.id,
                assetID: asset,
                page: detail
            ))
        }
    }

    private func downloadNextEpisodes() {
        guard let asset = route.assetID else { return }
        Task {
            await downloads.downloadNextEpisodes(
                showID: route.id,
                afterAssetID: asset,
                profileKey: OfflineLogic.qualityMobile
            )
        }
    }

    @ViewBuilder
    private func cast(_ detail: DetailPage) -> some View {
        let people = detail.cast
        if !people.isEmpty {
            VStack(alignment: .leading, spacing: 4) {
                Text("Cast").font(.title3.bold())
                ForEach(people) { person in
                    if let role = person.role, !role.isEmpty {
                        Text("\(person.name) · \(role)")
                    } else {
                        Text(person.name)
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func editions(_ detail: DetailPage) -> some View {
        let formats = detail.ownedFormats ?? []
        if !formats.isEmpty {
            VStack(alignment: .leading, spacing: 8) {
                Text("Editions").font(.title3.bold())
                ForEach(Array(formats.enumerated()), id: \.offset) { _, edition in
                    VStack(alignment: .leading, spacing: 2) {
                        Text(edition.title).font(.subheadline.bold())
                        if let details = edition.details {
                            Text(details).font(.caption).foregroundStyle(.secondary)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(12)
                    .background(.quaternary, in: RoundedRectangle(cornerRadius: 10))
                }
            }
        }
    }

    private func load() async {
        guard let api = environment.api else {
            state = .failed("This device is not connected to a server.")
            return
        }
        state = .loading
        do {
            state = .loaded(try await api.detailAnswer(entityType: route.entityType, id: route.id))
        } catch {
            if isCancellation(error) { return }
            state = .failed(listErrorMessage(error))
        }
    }
}
