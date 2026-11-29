import Network
import SwiftUI
import TuvimaCore

// The pieces the list pages share: routes, state blocks, chips, cursor paging, the connection watch and play.

// MARK: Routes

struct PlaylistRoute: Hashable {
    let id: UUID
    let name: String
    var isSmart = false
}

struct ArtistRoute: Hashable {
    let name: String
}

/// One person's or one place's photos and videos.
struct PhotoGroupRoute: Hashable {
    enum Kind: Hashable { case person, place }

    let kind: Kind
    let key: String
    let name: String
}

extension View {
    /// The pages the lists push; registered once per navigation stack by `appDestinations`.
    func listDestinations() -> some View {
        navigationDestination(for: PlaylistRoute.self) { route in PlaylistView(route: route).miniPlayerInset() }
            .navigationDestination(for: ArtistRoute.self) { route in ArtistSongsView(route: route).miniPlayerInset() }
            .navigationDestination(for: PhotoGroupRoute.self) { route in
                PhotoGroupView(route: route).miniPlayerInset()
            }
    }
}

// MARK: Playing

extension PlaybackCoordinator {
    func play(_ request: ListPlayRequest) {
        play(
            queue: request.entries,
            startIndex: request.startIndex,
            source: request.source,
            shuffled: request.shuffled
        )
    }
}

// MARK: States

/// The words of an empty or failed list, with Try again when asking again can help.
struct MessageBlock: View {
    let message: String
    var retry: (() -> Void)? = nil

    var body: some View {
        VStack(spacing: TuvimaTokens.space4) {
            Text(message)
                .multilineTextAlignment(.center)
                .foregroundStyle(TuvimaTokens.textSecondaryColor)
            if let retry {
                Button("Try again", action: retry)
                    .buttonStyle(.borderedProminent)
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
        }
        .padding(TuvimaTokens.space6)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

/// The foot of a paged list: a spinner while the next page loads, or the failure with a way to ask again.
struct PageFooter: View {
    let isLoading: Bool
    let failure: String?
    let retry: () -> Void

    var body: some View {
        if isLoading {
            ProgressView().frame(maxWidth: .infinity).padding()
        } else if let failure {
            VStack {
                Text(failure).foregroundStyle(.red)
                Button("Try again", action: retry).frame(minHeight: TuvimaTokens.tapTarget)
            }
            .frame(maxWidth: .infinity)
            .padding()
        }
    }
}

/// A selectable chip with a 44 pt target.
struct ChoiceChip: View {
    let label: String
    let selected: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(label)
                .font(.subheadline.weight(selected ? .semibold : .regular))
                .lineLimit(1)
                .minimumScaleFactor(0.8)
                .foregroundStyle(selected ? TuvimaTokens.textOnAccent : TuvimaTokens.textSecondaryColor)
                .padding(.horizontal, TuvimaTokens.space3)
                .frame(minHeight: 34)
                .frame(maxWidth: .infinity)
                .background(selected ? TuvimaTokens.accentPrimary : TuvimaTokens.bgSurface, in: Capsule())
                .frame(minHeight: TuvimaTokens.tapTarget)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

/// Chips that wrap onto more lines instead of scrolling sideways.
struct WrappingChips<Item: Identifiable & Equatable>: View {
    let items: [Item]
    let selected: Item
    let label: (Item) -> String
    let pick: (Item) -> Void

    var body: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: TuvimaTokens.space2), count: 3), spacing: 0) {
            ForEach(items) { item in
                ChoiceChip(label: label(item), selected: item == selected) { pick(item) }
            }
        }
        .padding(.horizontal, TuvimaTokens.pageMarginCompact)
    }
}

// MARK: Cursor paging

/// One page of a cursor-paged list. `hasMore` is false at the end.
struct CursorPage<Item> {
    let items: [Item]
    let nextCursor: String?
    let hasMore: Bool
    var capability: ViewDiscoveryCapability? = nil
}

/// A list read a page at a time. A page that adds nothing new ends the list, so scrolling can never loop.
@MainActor
final class CursorListModel<Item: Identifiable>: ObservableObject {
    @Published private(set) var items: [Item] = []
    @Published private(set) var isLoading = false
    @Published private(set) var isLoaded = false
    @Published private(set) var error: String?
    @Published private(set) var photosDenied = false
    private(set) var capability: ViewDiscoveryCapability?
    private var cursor: String?
    private var hasMore = true

    func loadMore(_ fetch: @escaping (_ cursor: String?, _ shown: Int) async throws -> CursorPage<Item>) {
        guard !isLoading, hasMore, error == nil else { return }
        isLoading = true
        Task {
            do {
                let page = try await fetch(cursor, items.count)
                let before = items.count
                items = mergedByID(items, page.items)
                capability = page.capability ?? capability
                cursor = page.nextCursor
                hasMore = page.hasMore && items.count > before
                isLoaded = true
            } catch {
                if !isCancellation(error) {
                    if case TuvimaClientError.photoAccessDenied = error { photosDenied = true }
                    self.error = listErrorMessage(error)
                }
            }
            isLoading = false
        }
    }

    func retry(_ fetch: @escaping (_ cursor: String?, _ shown: Int) async throws -> CursorPage<Item>) {
        error = nil
        loadMore(fetch)
    }
}

/// The signed-in client, or the words every screen uses when there is none.
@MainActor
func requireAPI(_ environment: AppEnvironment) throws -> TuvimaAPIClient {
    guard let api = environment.api else { throw TuvimaClientError.notPaired }
    return api
}

// MARK: Connection

/// Follows the device's connection while a screen is shown, so a page can say "You are offline".
@MainActor
final class ConnectivityWatch: ObservableObject {
    /// Unknown reads as online: nothing is hidden on a guess.
    @Published private(set) var isOnline = true
    private let monitor = NWPathMonitor()

    init() {
        monitor.pathUpdateHandler = { [weak self] path in
            let online = path.status == .satisfied
            Task { @MainActor in self?.isOnline = online }
        }
        monitor.start(queue: DispatchQueue(label: "com.tuvima.library.lists.network"))
    }

    deinit { monitor.cancel() }
}
