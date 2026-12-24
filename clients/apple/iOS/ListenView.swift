import SwiftUI
import TuvimaCore

/// Listen: Songs, Albums, Artists, Audiobooks, Playlists and Favorites, as chips that wrap rather than scroll.
struct ListenView: View {
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var tab = ListenTab.songs

    var body: some View {
        VStack(spacing: 0) {
            WrappingChips(items: ListenTab.allCases, selected: tab, label: \.rawValue) { tab = $0 }
            if tab == .songs {
                HStack {
                    Button("Resume music") { Task { await playback.transferMusic(local: true) } }
                    Spacer()
                    Button("From Library") { Task { await playback.transferMusic() } }
                }.frame(minHeight: 44).padding(.horizontal)
                if let message = playback.queueNotice { Text(message).font(.caption) }
            }
            pane.frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    @ViewBuilder
    private var pane: some View {
        switch tab {
        case .songs: SongsPane(artist: nil)
        case .albums: AlbumsPane()
        case .artists: ArtistsPane()
        case .audiobooks:
            LaneTabGrid(lane: "listen", tab: LaneTab(label: "Audiobooks", mediaType: "Audiobooks"))
        case .playlists: PlaylistsPane()
        case .favorites: FavoritesPane()
        }
    }
}

// MARK: Songs

/// Songs a page at a time, with the search and sort applied by the Engine, optionally only one artist's.
@MainActor
final class SongsModel: ObservableObject {
    @Published private(set) var cards: [DisplayCard] = []
    @Published private(set) var total = 0
    @Published private(set) var isLoading = false
    @Published private(set) var error: String?
    private var search = ""
    private var sort = SongSort.title
    private var loadedKey: String?
    private var generation = 0
    /// Paging goes by what the Engine handed over, so dropping a near-miss artist never repeats or stops a page.
    private var fetched = 0
    private var available = 0

    func load(api: TuvimaAPIClient?, search: String, sort: SongSort, artist: String?) {
        let key = "\(sort.rawValue)|\(search)"
        guard key != loadedKey else { return }
        loadedKey = key
        self.search = search
        self.sort = sort
        cards = []
        total = 0
        fetched = 0
        available = 0
        isLoading = false
        generation += 1
        fetch(api: api, artist: artist)
    }

    func loadMore(api: TuvimaAPIClient?, artist: String?) {
        guard error == nil, !cards.isEmpty, fetched < available else { return }
        fetch(api: api, artist: artist)
    }

    func retry(api: TuvimaAPIClient?, artist: String?) { fetch(api: api, artist: artist) }

    private func fetch(api: TuvimaAPIClient?, artist: String?) {
        guard !isLoading else { return }
        guard let api else {
            error = "This device is not connected to a server."
            return
        }
        let mine = generation
        let search = search, sort = sort
        isLoading = true
        error = nil
        Task {
            do {
                while true {
                    let page = try await api.browsePage(
                        ListenLogic.songsQuery(search: search, sort: sort, artist: artist, offset: fetched)
                    )
                    guard mine == generation else { return }
                    fetched += page.cards.count
                    available = page.totalCount
                    let wanted = artist.map { name in page.cards.filter { ListenLogic.isByArtist($0, artist: name) } }
                        ?? page.cards
                    let before = cards.count
                    cards = mergedByID(cards, wanted)
                    // A page of only near-misses is skipped on to the next one.
                    if cards.count > before || page.cards.isEmpty || fetched >= available { break }
                }
                total = artist == nil || fetched < available ? available : cards.count
            } catch {
                guard mine == generation else { return }
                if isCancellation(error) { loadedKey = nil } else { self.error = listErrorMessage(error) }
            }
            isLoading = false
        }
    }
}

struct SongsPane: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var playback: PlaybackCoordinator
    let artist: String?
    @StateObject private var model = SongsModel()
    @State private var text = ""
    @State private var applied = ""
    @State private var field = "All"
    @State private var sort = SongSort.title

    init(artist: String?, edition: UUID? = nil) {
        self.artist = artist
        if let edition {
            _field = State(initialValue: "Edition")
            _text = State(initialValue: edition.uuidString)
            _applied = State(initialValue: edition.uuidString)
        }
    }

    private var source: String { artist ?? ListenLogic.songsSource }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Menu {
                    Picker("Search field", selection: $field) {
                        ForEach(["All", "Genre", "Mood", "Year", "Composer", "Label", "Release type", "Primary", "Appearances", "Edition"], id: \.self) { Text($0) }
                    }
                } label: {
                    Label(field, systemImage: "line.3.horizontal.decrease.circle")
                }.frame(minHeight: 44).padding(.leading)
                TextField(ListenLogic.searchSongs, text: $text)
                .submitLabel(.search)
                .autocorrectionDisabled()
                .onSubmit { applied = text }
                .padding(.horizontal, TuvimaTokens.space3)
                .frame(minHeight: TuvimaTokens.controlHeight)
                .background(TuvimaTokens.bgSurface, in: RoundedRectangle(cornerRadius: TuvimaTokens.controlRadius))
                .padding(.horizontal, TuvimaTokens.pageMarginCompact)
            }
            WrappingChips(items: SongSort.allCases, selected: sort, label: \.label) { sort = $0 }
            let count = ListenLogic.songCountText(model.total)
            if !count.isEmpty {
                Text(count)
                    .font(.subheadline)
                    .foregroundStyle(TuvimaTokens.textSecondaryColor)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, TuvimaTokens.pageMarginCompact)
            }
            if !model.cards.isEmpty {
                PlayShuffleRow {
                    start(ListPlay.request(model.cards.compactMap(ListPlay.entry), source: source))
                } shuffle: {
                    start(ListPlay.shuffledRequest(model.cards.compactMap(ListPlay.entry), source: source))
                }
            }
            content.frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        // Typing is sent once it pauses; the keyboard's search key sends it at once.
        .task(id: text) {
            if text == applied { return }
            try? await Task.sleep(for: .milliseconds(350))
            if !Task.isCancelled { applied = text }
        }
        .task(id: "\(sort.rawValue)|\(field)|\(applied)") {
            environment.saved.ensureLoaded()
            model.load(api: environment.api, search: field == "All" || applied.isEmpty ? applied : "\(field):\(applied)", sort: sort, artist: artist)
        }
    }

    @ViewBuilder
    private var content: some View {
        if let message = model.error, model.cards.isEmpty {
            MessageBlock(message: message) { model.retry(api: environment.api, artist: artist) }
        } else if model.cards.isEmpty && model.isLoading {
            ProgressView()
        } else if model.cards.isEmpty {
            MessageBlock(message: applied.trimmingCharacters(in: .whitespaces).isEmpty
                ? ListenLogic.emptySongs : ListenLogic.noMatches)
        } else {
            SongList(store: environment.saved, cards: model.cards) { card in
                if let asset = card.playableAssetID {
                    start(ListPlay.request(model.cards.compactMap(ListPlay.entry), startingAt: asset, source: source))
                }
            } onAppear: { card in
                if card.id == model.cards.suffix(8).first?.id {
                    model.loadMore(api: environment.api, artist: artist)
                }
            } footer: {
                PageFooter(isLoading: model.isLoading, failure: model.error) {
                    model.retry(api: environment.api, artist: artist)
                }
            }
        }
    }

    private func start(_ request: ListPlayRequest?) {
        if let request { playback.play(request) }
    }
}

/// An artist's songs, opened from the Artists tab.
struct ArtistSongsView: View {
    let route: ArtistRoute

    var body: some View {
        SongsPane(artist: route.name)
            .background(TuvimaTokens.bgRoot.ignoresSafeArea())
            .navigationTitle(route.name)
            .navigationBarTitleDisplayMode(.inline)
    }
}

/// The Play and Shuffle buttons of a list.
struct PlayShuffleRow<Extra: View>: View {
    let play: () -> Void
    let shuffle: () -> Void
    @ViewBuilder let extra: () -> Extra

    var body: some View {
        HStack(spacing: TuvimaTokens.space2) {
            Button(ListPlay.play, action: play).buttonStyle(.borderedProminent)
            Button(ListPlay.shuffle, action: shuffle).buttonStyle(.bordered)
            extra()
            Spacer(minLength: 0)
        }
        .frame(minHeight: TuvimaTokens.tapTarget)
        .padding(.horizontal, TuvimaTokens.pageMarginCompact)
        .padding(.vertical, TuvimaTokens.space1)
    }
}

extension PlayShuffleRow where Extra == EmptyView {
    init(play: @escaping () -> Void, shuffle: @escaping () -> Void) {
        self.init(play: play, shuffle: shuffle) { EmptyView() }
    }
}

/// Rows of songs: cover, title, artist and album, length and the Favorite heart. A press on a row plays it.
private struct SongList<Footer: View>: View {
    @ObservedObject var store: SavedStore
    let cards: [DisplayCard]
    let play: (DisplayCard) -> Void
    var onAppear: (DisplayCard) -> Void = { _ in }
    @ViewBuilder let footer: () -> Footer

    var body: some View {
        ScrollView {
            LazyVStack(spacing: 0) {
                if store.changeFailed {
                    Text(ListenLogic.couldNotChange).foregroundStyle(.red).padding()
                }
                ForEach(cards) { card in
                    HStack(spacing: 0) {
                        Button {
                            play(card)
                        } label: {
                            TrackRowContent(
                                artworkPath: card.artwork?.squareUrl ?? card.artworkPath,
                                title: card.title,
                                line: ListenLogic.songLine(card),
                                length: ListenLogic.songLength(card)
                            )
                        }
                        .buttonStyle(.plain)
                        .accessibilityHint("Plays this song")
                        HeartButton(store: store, card: card)
                    }
                    .padding(.leading, TuvimaTokens.pageMarginCompact)
                    .padding(.trailing, TuvimaTokens.space1)
                    .onAppear { onAppear(card) }
                }
                footer()
            }
        }
        .scrollDismissesKeyboard(.immediately)
    }
}

/// The inside of a song row.
struct TrackRowContent: View {
    let artworkPath: String?
    let title: String
    let line: String
    let length: String
    var note: String? = nil
    var downloaded = false

    var body: some View {
        HStack(spacing: TuvimaTokens.space3) {
            ArtworkImage(path: artworkPath)
                .frame(width: 48, height: 48)
                .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusXs))
            VStack(alignment: .leading, spacing: 2) {
                Text(title).lineLimit(1)
                if !line.isEmpty {
                    Text(line).font(.caption).foregroundStyle(TuvimaTokens.textMuted).lineLimit(1)
                }
                if let note {
                    Text(note).font(.caption).foregroundStyle(TuvimaTokens.textMuted).lineLimit(1)
                }
            }
            Spacer(minLength: 0)
            if downloaded {
                Image(systemName: "arrow.down.circle.fill")
                    .foregroundStyle(TuvimaTokens.textSecondaryColor)
                    .accessibilityLabel("Downloaded")
            }
            if !length.isEmpty {
                Text(length).font(.caption).foregroundStyle(TuvimaTokens.textMuted)
            }
        }
        .frame(minHeight: 60)
        .contentShape(Rectangle())
    }
}

// MARK: Albums and Artists

private func shelfFetch(
    _ environment: AppEnvironment,
    key: String
) -> (String?, Int) async throws -> CursorPage<DisplayCard> {
    { cursor, shown in
        let page = try await requireAPI(environment).listenShelfPage(key, cursor: cursor, offset: shown)
        return CursorPage(
            items: page.shelf.items,
            nextCursor: page.nextCursor,
            hasMore: (page.hasMore ?? false) && !page.shelf.items.isEmpty
        )
    }
}

private struct AlbumsPane: View {
    @EnvironmentObject private var environment: AppEnvironment
    @StateObject private var model = CursorListModel<DisplayCard>()

    var body: some View {
        let fetch = shelfFetch(environment, key: "albums")
        Group {
            if let message = model.error, model.items.isEmpty {
                MessageBlock(message: message) { model.retry(fetch) }
            } else if model.items.isEmpty && !model.isLoaded {
                ProgressView()
            } else if model.items.isEmpty {
                MessageBlock(message: ListenLogic.emptyAlbums)
            } else {
                ScrollView {
                    LazyVGrid(columns: posterColumns, spacing: 16) {
                        ForEach(model.items) { card in
                            VStack {
                                PosterTile(card: card, square: true)
                                    .onAppear { if card.id == model.items.suffix(6).first?.id { model.loadMore(fetch) } }
                                let editions = card.actions.filter { $0.type == "albumEdition" }
                                if !editions.isEmpty {
                                    Menu("Editions") {
                                        ForEach(Array(editions.enumerated()), id: \.offset) { _, action in
                                            if let url = action.webUrl, url.contains("q=edition%3A"),
                                               let release = UUID(uuidString: String(url.suffix(36))) {
                                                NavigationLink(action.label) { SongsPane(artist: nil, edition: release) }
                                            } else if let id = action.workId {
                                                NavigationLink(action.label, value: DetailRoute(entityType: "musicAlbum", id: id))
                                            }
                                        }
                                    }.frame(minHeight: 44)
                                }
                            }
                        }
                    }
                    .padding()
                    PageFooter(isLoading: model.isLoading, failure: model.error) { model.retry(fetch) }
                }
            }
        }
        .task {
            environment.saved.ensureLoaded()
            if !model.isLoaded { model.loadMore(fetch) }
        }
    }
}

private struct ArtistsPane: View {
    @EnvironmentObject private var environment: AppEnvironment
    @StateObject private var model = CursorListModel<DisplayCard>()

    var body: some View {
        let fetch = shelfFetch(environment, key: "artists")
        Group {
            if let message = model.error, model.items.isEmpty {
                MessageBlock(message: message) { model.retry(fetch) }
            } else if model.items.isEmpty && !model.isLoaded {
                ProgressView()
            } else if model.items.isEmpty {
                MessageBlock(message: ListenLogic.emptyArtists)
            } else {
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(model.items) { card in
                            NavigationLink(value: ArtistRoute(name: card.title)) {
                                HStack(spacing: TuvimaTokens.space3) {
                                    ArtworkImage(path: card.artwork?.squareUrl ?? card.artworkPath)
                                        .frame(width: 56, height: 56)
                                        .clipShape(Circle())
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(card.title).lineLimit(1)
                                        if let line = card.subtitle, !line.isEmpty {
                                            Text(line).font(.caption).foregroundStyle(TuvimaTokens.textMuted).lineLimit(1)
                                        }
                                    }
                                    Spacer(minLength: 0)
                                }
                                .frame(minHeight: 64)
                                .padding(.horizontal, TuvimaTokens.pageMarginCompact)
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                            .onAppear { if card.id == model.items.suffix(8).first?.id { model.loadMore(fetch) } }
                        }
                        PageFooter(isLoading: model.isLoading, failure: model.error) { model.retry(fetch) }
                    }
                }
            }
        }
        .task { if !model.isLoaded { model.loadMore(fetch) } }
    }
}

// MARK: Favorites

private struct FavoritesPane: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var playback: PlaybackCoordinator
    @State private var state: LoadState<[DisplayCard]> = .loading

    var body: some View {
        VStack {
            PlaylistActions(id: PlaylistSync.favorites)
            switch state {
            case .loading:
                ProgressView()
            case .failed(let message):
                MessageBlock(message: message) { Task { await load() } }
            case .loaded(let songs):
                if songs.isEmpty {
                    MessageBlock(message: ListenLogic.emptyFavorites)
                } else {
                    SongList(store: environment.saved, cards: songs) { card in
                        guard let asset = card.playableAssetID,
                              let request = ListPlay.request(
                                  songs.compactMap(ListPlay.entry),
                                  startingAt: asset,
                                  source: ListenLogic.favoritesSource
                              ) else { return }
                        playback.play(request)
                    } footer: { EmptyView() }
                }
            }
        }
        .task {
            environment.saved.ensureLoaded()
            await load()
        }
    }

    private func load() async {
        do {
            state = .loaded(try await requireAPI(environment).favoriteSongs())
        } catch {
            if isCancellation(error) { return }
            state = .failed(listErrorMessage(error))
        }
    }
}
