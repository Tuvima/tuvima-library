import SwiftUI
import TuvimaCore

// MARK: Loading

enum LoadState<Value> {
    case loading
    case loaded(Value)
    case failed(String)
}

/// True for the errors a cancelled `.task` produces; a screen leaving is not a failure to show.
func isCancellation(_ error: Error) -> Bool {
    error is CancellationError || (error as? URLError)?.code == .cancelled
}

struct LoadFailedView: View {
    let message: String
    let retry: () -> Void

    var body: some View {
        ContentUnavailableView {
            Label("Something went wrong", systemImage: "exclamationmark.triangle")
        } description: {
            Text(message)
        } actions: {
            Button("Try again", action: retry)
        }
    }
}

// MARK: Navigation routes

/// Opens a title's details. `assetID` is the file to play when the person arrived from a card that names it.
struct DetailRoute: Hashable {
    let entityType: String
    let id: UUID
    var assetID: UUID? = nil
}

extension DetailRoute {
    init(card: DisplayCard) {
        let target = cardDetailTarget(card)
        self.init(entityType: target.entityType, id: target.id, assetID: card.playAssetID)
    }
}

struct CollectionRoute: Hashable {
    let id: UUID
    let name: String
    let groupType: String
    var universeQid: String? = nil
}

struct UniverseRoute: Hashable {
    let qid: String
    let name: String
}

struct GalleryRoute: Hashable {
    let id: UUID
    let name: String
}

extension View {
    /// Registers every screen a card, collection or gallery can open, once per navigation stack.
    func appDestinations() -> some View {
        navigationDestination(for: DetailRoute.self) { route in DetailView(route: route).miniPlayerInset() }
            .navigationDestination(for: CollectionRoute.self) { route in
                CollectionDetailView(route: route).miniPlayerInset()
            }
            .navigationDestination(for: UniverseRoute.self) { route in UniverseView(route: route).miniPlayerInset() }
            .navigationDestination(for: GalleryRoute.self) { route in
                GalleryItemsView(route: route).miniPlayerInset()
            }
            .listDestinations()
    }

    /// Keeps the now-playing bar at the bottom of a pushed page while something is playing.
    func miniPlayerInset() -> some View { modifier(MiniPlayerInset()) }
}

// MARK: Now playing

struct MiniPlayerInset: ViewModifier {
    func body(content: Content) -> some View {
        content.safeAreaInset(edge: .bottom) { MiniPlayerBar() }
    }
}

/// The now-playing bar. It draws nothing while nothing is playing.
struct MiniPlayerBar: View {
    @EnvironmentObject private var playback: PlaybackCoordinator

    var body: some View {
        if let title = playback.title {
            HStack {
                VStack(alignment: .leading) {
                    Text(title).lineLimit(1)
                    if let error = playback.error {
                        Text(error).font(.caption).foregroundStyle(.red).lineLimit(1)
                    }
                }
                Spacer()
                Button(playback.isPlaying ? "Pause" : "Play") {
                    playback.isPlaying ? playback.pause() : playback.resume()
                }
                .frame(minHeight: TuvimaTokens.tapTarget)
            }
            .padding(.horizontal)
            .padding(.vertical, TuvimaTokens.space2)
            .background(.ultraThinMaterial)
        }
    }
}

// MARK: Cards and shelves

/// A poster with its title, a progress line once started, the My List plus or tick in its top corner (only for a title
/// My List can hold), and Play and Download for playable titles. In My List's Select mode (`selection` set) a press ticks
/// the poster instead of opening it.
struct PosterTile: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var playback: PlaybackCoordinator
    let card: DisplayCard
    var square = false
    var selection: Bool? = nil
    var onSelect: () -> Void = {}
    /// Replaces the plus or tick's save-or-remove (My List removes with Undo).
    var onSavedPress: ((SavedKey) -> Void)? = nil

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if let ticked = selection {
                Button(action: onSelect) { poster(ticked: ticked) }
                    .buttonStyle(.plain)
                    .accessibilityValue(ticked ? MyListSelection.selectedMark : MyListSelection.notSelectedMark)
            } else {
                Group {
                    if let playlist = card.actions.lazy.compactMap({ PlaylistsLogic.id(fromRoute: $0.webUrl) }).first {
                        NavigationLink(value: PlaylistRoute(id: playlist, name: card.title)) { poster(ticked: false) }
                    } else {
                        NavigationLink(value: DetailRoute(card: card)) { poster(ticked: false) }
                    }
                }
                .buttonStyle(.plain)
                .overlay(alignment: .topTrailing) {
                    PosterSavedToggle(store: environment.saved, card: card, onPress: onSavedPress)
                }
            }
            if selection == nil, let asset = card.playAssetID {
                HStack(spacing: 18) {
                    Button {
                        playback.play(assetID: asset, title: card.title, preferLocal: true)
                    } label: {
                        Image(systemName: "play.fill")
                    }
                    .accessibilityLabel("Play \(card.title)")
                    DownloadControl(
                        item: DownloadItem(
                            assetID: asset,
                            title: card.title,
                            subtitle: card.subtitle,
                            artworkPath: card.artworkPath,
                            entityType: detailEntityType(forMediaType: card.mediaType),
                            showID: nil
                        ),
                        compact: true
                    )
                }
                .buttonStyle(.borderless)
            }
        }
        // The plus and tick stay hidden until the saved list is read, so a poster asks for it.
        .task { environment.saved.ensureLoaded() }
    }
}

private extension PosterTile {
    func poster(ticked: Bool) -> some View {
        let ratio: CGFloat = square || card.preferredShape?.lowercased() == "square" ? 1 : 2.0 / 3.0
        return VStack(alignment: .leading, spacing: 4) {
            Color.clear
                .aspectRatio(ratio, contentMode: .fit)
                .overlay {
                    ArtworkImage(path: square ? card.artwork?.squareUrl ?? card.artworkPath : card.artworkPath)
                }
                .overlay(alignment: .bottom) {
                    if let percent = card.progress?.percent, percent > 0 {
                        ProgressView(value: min(percent, 100), total: 100).padding(6)
                    }
                }
                .clipShape(RoundedRectangle(cornerRadius: 8))
                .overlay {
                    if ticked {
                        RoundedRectangle(cornerRadius: 8).stroke(TuvimaTokens.accentPrimaryHover, lineWidth: 2)
                    }
                }
                .overlay(alignment: .topTrailing) {
                    if selection != nil {
                        Image(systemName: ticked ? "checkmark.circle.fill" : "circle")
                            .font(.title2)
                            .foregroundStyle(
                                TuvimaTokens.textOnAccent,
                                ticked ? TuvimaTokens.accentPrimary : TuvimaTokens.textPrimary
                            )
                            .shadow(radius: 2)
                            .padding(8)
                    }
                }
            Text(card.title).font(.subheadline).lineLimit(1)
            if let subtitle = card.subtitle {
                Text(subtitle).font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
        }
        .contentShape(Rectangle())
    }
}

/// The poster's plus or tick; watches the saved list, and asks for it when it has not been read.
private struct PosterSavedToggle: View {
    @ObservedObject var store: SavedStore
    let card: DisplayCard
    let onPress: ((SavedKey) -> Void)?

    var body: some View {
        SavedToggle(store: store, key: SavedLogic.key(for: card, saved: store.titles), onPress: onPress)
    }
}

/// One titled shelf that scrolls sideways.
struct ShelfRow: View {
    let shelf: DisplayShelf
    var title: String? = nil
    /// False when the caller draws its own heading above the row (the Universe screen).
    var showsTitle: Bool = true
    /// Makes the title open the full list behind the row (My List).
    var onTitle: (() -> Void)? = nil

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if showsTitle, let onTitle {
                Button(action: onTitle) {
                    HStack(spacing: TuvimaTokens.space2) {
                        Text(title ?? shelf.title).font(.title3.bold())
                        Image(systemName: "chevron.right").font(.footnote.bold())
                    }
                    .frame(minHeight: TuvimaTokens.tapTarget)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .padding(.horizontal)
            } else if showsTitle {
                Text(title ?? shelf.title).font(.title3.bold()).padding(.horizontal)
            }
            ScrollView(.horizontal, showsIndicators: false) {
                LazyHStack(alignment: .top, spacing: 12) {
                    ForEach(shelf.items) { card in
                        PosterTile(card: card).frame(width: 130)
                    }
                }
                .padding(.horizontal)
            }
        }
    }
}

/// Two-to-four column poster grid for a list of cards.
let posterColumns = [GridItem(.adaptive(minimum: 110, maximum: 170), spacing: 12, alignment: .top)]
