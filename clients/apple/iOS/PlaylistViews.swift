import SwiftUI
import TuvimaCore

/// Listen's Playlists tab shows the profile's own playlists, pinned first.
struct PlaylistsPane: View {
    @State private var refresh = UUID()

    var body: some View {
        VStack {
            PlaylistActions()
            PlaylistGrid().id(refresh)
        }
        .onReceive(NotificationCenter.default.publisher(for: .personalPlaylistChanged)) { _ in refresh = UUID() }
    }
}

private struct PlaylistGrid: View {
    @EnvironmentObject private var environment: AppEnvironment
    @StateObject private var model = CursorListModel<Playlist>()
    @StateObject private var connection = ConnectivityWatch()

    private func fetch(cursor: String?, shown: Int) async throws -> CursorPage<Playlist> {
        let page = try await requireAPI(environment).playlistsPage(cursor: cursor)
        return CursorPage(items: page.items, nextCursor: page.nextCursor, hasMore: page.canLoadMore)
    }

    var body: some View {
        Group {
            if let message = model.error, model.items.isEmpty {
                MessageBlock(message: connection.isOnline ? message : PlaylistsLogic.offlineList) { model.retry(fetch) }
            } else if model.items.isEmpty && !model.isLoaded {
                ProgressView()
            } else if model.items.isEmpty {
                MessageBlock(message: PlaylistsLogic.emptyList)
            } else {
                ScrollView {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 150, maximum: 220), spacing: 12, alignment: .top)], spacing: 16) {
                        ForEach(model.items) { playlist in
                            NavigationLink(value: PlaylistRoute(id: playlist.id, name: playlist.name, isSmart: playlist.isSmart)) {
                                PlaylistTile(playlist: playlist)
                            }
                            .buttonStyle(.plain)
                            .onAppear { if playlist.id == model.items.suffix(4).first?.id { model.loadMore(fetch) } }
                        }
                    }
                    .padding()
                    PageFooter(isLoading: model.isLoading, failure: model.error) { model.retry(fetch) }
                }
            }
        }
        .task { if !model.isLoaded { model.loadMore(fetch) } }
    }
}

/// A square cover made from the first songs' covers (the list has no artwork), the name, and the count and length.
private struct PlaylistTile: View {
    @EnvironmentObject private var environment: AppEnvironment
    let playlist: Playlist
    @State private var covers: [String] = []

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Color.clear
                .aspectRatio(1, contentMode: .fit)
                .overlay { cover }
                .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusMd))
                .overlay(alignment: .topLeading) {
                    if playlist.isPinned == true {
                        Text(PlaylistsLogic.pinned)
                            .font(.caption2.weight(.semibold))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(TuvimaTokens.bgSurfaceElevated, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXs))
                            .padding(4)
                    }
                }
            Text(playlist.name).font(.subheadline).lineLimit(1)
            Text(PlaylistsLogic.tileLine(playlist)).font(.caption).foregroundStyle(TuvimaTokens.textMuted).lineLimit(1)
        }
        .contentShape(Rectangle())
        .task(id: playlist.id) {
            guard covers.isEmpty, (playlist.itemCount ?? 0) > 0 else { return }
            // A cover that cannot be read leaves the plain placeholder.
            let page = try? await environment.api?.playlistSongsPage(playlist.id, limit: PlaylistsLogic.coverRead)
            covers = PlaylistsLogic.coverLayout(mosaic: playlist.isMosaic, songCovers: (page?.items ?? []).map(\.coverUrl))
        }
    }

    @ViewBuilder
    private var cover: some View {
        if covers.count >= PlaylistsLogic.coverSample {
            VStack(spacing: 0) {
                ForEach([0, 2], id: \.self) { row in
                    HStack(spacing: 0) {
                        ForEach(covers[row..<(row + 2)], id: \.self) { path in
                            Color.clear.overlay(ArtworkImage(path: path)).clipped()
                        }
                    }
                }
            }
        } else {
            ArtworkImage(path: covers.first)
        }
    }
}

// MARK: One playlist

/// One playlist's songs read page after page until the end; a page that fails keeps what is shown.
@MainActor
final class PlaylistSongsModel: ObservableObject {
    @Published private(set) var songs: [PlaylistSong] = []
    @Published private(set) var total = 0
    @Published private(set) var isLoading = false
    @Published private(set) var isLoaded = false
    @Published private(set) var error: String?
    /// True when the page limit stopped the reading: what is shown is the first part only.
    @Published private(set) var isPartial = false
    private var cursor: String?
    private var hasMore = true
    private var pagesRead = 0

    /// Every page is read, so the length and Download all are complete. A partial list is never complete.
    var isComplete: Bool { isLoaded && !hasMore && !isPartial }

    func load(api: TuvimaAPIClient?, id: UUID) {
        guard !isLoading, hasMore else { return }
        guard let api else {
            error = "This device is not connected to a server."
            return
        }
        isLoading = true
        error = nil
        Task {
            do {
                while hasMore {
                    let page = try await api.playlistSongsPage(id, cursor: cursor)
                    let before = songs.count
                    songs = mergedByID(songs, page.items)
                    total = page.totalCount ?? songs.count
                    pagesRead += 1
                    cursor = page.nextCursor
                    // A page that added nothing, or gave no cursor, is the end, so paging can never loop.
                    let continues = page.canLoadMore && songs.count > before && pagesRead < PlaylistsLogic.maxSongPages
                    hasMore = continues
                    isPartial = (page.hasMore ?? false) && !continues
                    isLoaded = true
                }
            } catch {
                if !isCancellation(error) { self.error = PlaylistsLogic.errorMessage(error) }
            }
            isLoading = false
        }
    }
}

/// One playlist: its count and length, Play and Shuffle, Download all, and its songs in the saved order. A press on a
/// song plays the playlist from there. Offline, only the songs on the device play.
struct PlaylistView: View {
    @EnvironmentObject private var environment: AppEnvironment
    let route: PlaylistRoute

    var body: some View {
        PlaylistPage(route: route, downloads: environment.downloads)
    }
}

private struct PlaylistPage: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var playback: PlaybackCoordinator
    @Environment(\.dismiss) private var dismiss
    let route: PlaylistRoute
    @ObservedObject var downloads: OfflineDownloadManager
    @StateObject private var model = PlaylistSongsModel()
    @StateObject private var connection = ConnectivityWatch()
    @State private var note: String?

    var body: some View {
        let held = downloads.heldAssetIDs
        // Online every song with a file plays; offline only the downloaded ones (nil means no restriction).
        let playable: Set<UUID>? = connection.isOnline ? nil : held
        VStack(spacing: 0) {
            PlaylistActions(id: route.id) { dismiss() }
            header(held: held, playable: playable)
            content(held: held, playable: playable).frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .navigationTitle(route.name)
        .navigationBarTitleDisplayMode(.inline)
        .task { if !model.isLoaded { model.load(api: environment.api, id: route.id) } }
    }

    @ViewBuilder
    private func header(held: Set<UUID>, playable: Set<UUID>?) -> some View {
        let line = PlaylistsLogic.headerLine(
            totalCount: model.total, loaded: model.songs, allLoaded: model.isComplete, isSmart: route.isSmart
        )
        if !line.isEmpty { notice(line) }
        if !model.songs.isEmpty {
            let children = PlaylistsLogic.downloadChildren(model.songs)
            PlayShuffleRow {
                start(PlaylistsLogic.playFrom(model.songs, pressed: nil, source: route.name, held: playable))
            } shuffle: {
                start(PlaylistsLogic.shuffled(model.songs, source: route.name, held: playable))
            } extra: {
                if !children.isEmpty && model.isComplete {
                    Button(PlaylistsLogic.downloadAll) {
                        note = downloads.downloadBatch(
                            children,
                            parentTitle: route.name,
                            showID: nil
                        )
                    }
                    .frame(minHeight: TuvimaTokens.tapTarget)
                }
            }
        }
        if model.isPartial { notice(PlaylistsLogic.partialNote(shown: model.songs.count, total: model.total)) }
        let heldCount = model.songs.filter { $0.assetId.map(held.contains) ?? false }.count
        if let offline = PlaylistsLogic.offlineNote(online: connection.isOnline, heldCount: heldCount) { notice(offline) }
        if let note { notice(note) }
    }

    private func notice(_ text: String) -> some View {
        Text(text)
            .font(.footnote)
            .foregroundStyle(TuvimaTokens.textSecondaryColor)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, TuvimaTokens.pageMarginCompact)
            .padding(.vertical, 2)
    }

    @ViewBuilder
    private func content(held: Set<UUID>, playable: Set<UUID>?) -> some View {
        if let message = model.error, model.songs.isEmpty {
            MessageBlock(message: connection.isOnline ? message : PlaylistsLogic.offlineList) {
                model.load(api: environment.api, id: route.id)
            }
        } else if model.songs.isEmpty && !model.isLoaded {
            ProgressView()
        } else if model.songs.isEmpty {
            MessageBlock(message: PlaylistsLogic.emptyPlaylist)
        } else {
            ScrollView {
                LazyVStack(spacing: 0) {
                    ForEach(model.songs) { song in
                        let available = !PlaylistsLogic.playableSongs([song], held: playable).isEmpty
                        Button {
                            start(PlaylistsLogic.playFrom(model.songs, pressed: song, source: route.name, held: playable))
                        } label: {
                            TrackRowContent(
                                artworkPath: song.coverUrl,
                                title: song.title,
                                line: PlaylistsLogic.songLine(song),
                                length: PlaylistsLogic.songLength(song.durationSeconds),
                                note: song.assetId == nil ? PlaylistsLogic.noFileRow : nil,
                                downloaded: song.assetId.map(held.contains) ?? false
                            )
                            .padding(.horizontal, TuvimaTokens.pageMarginCompact)
                        }
                        .buttonStyle(.plain)
                        .disabled(!available)
                        .opacity(available ? 1 : 0.5)
                    }
                    PageFooter(isLoading: model.isLoading, failure: model.error) {
                        model.load(api: environment.api, id: route.id)
                    }
                }
            }
        }
    }

    private func start(_ request: ListPlayRequest?) {
        if let request {
            note = nil
            playback.play(request)
        } else {
            note = connection.isOnline ? PlaylistsLogic.noFile : PlaylistsLogic.offlineNothingHeld
        }
    }
}
