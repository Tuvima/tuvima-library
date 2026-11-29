import SwiftUI
import TuvimaCore

/// The saved titles of My List's grid, a page at a time, with the sort and kind the person picked, Remove, Remove
/// finished and Undo.
@MainActor
final class MyListModel: ObservableObject {
    /// Nil until the person picks one: the Engine then answers with the sort it remembers for this profile.
    @Published private(set) var sort: MyListSort?
    @Published private(set) var shownSort = MyListSort.added
    @Published private(set) var kind: String?
    @Published private(set) var cards: [DisplayCard] = []
    @Published private(set) var kinds: [MyListKind] = []
    @Published private(set) var total = 0
    @Published private(set) var hasMore = false
    @Published private(set) var isLoading = true
    @Published private(set) var isLoadingMore = false
    @Published private(set) var moreFailed = false
    @Published private(set) var error: String?
    /// How many saved titles are finished (what Remove finished would take); nil until known.
    @Published private(set) var finishedCount: Int?
    @Published private(set) var continueShelf: DisplayShelf?
    /// What Undo would put back, with the words of the line.
    @Published private(set) var undo: (message: String, removed: [SavedItem])?
    @Published private(set) var changeFailed = false
    @Published var selection = MyListSelection.off
    @Published var notRemovable = false

    private var api: TuvimaAPIClient?
    private weak var store: SavedStore?
    private var generation = 0
    private var seenVersion: Int?
    private var undoTimer: Task<Void, Never>?

    /// First visit: read everything. Later visits and changes: read the grid again in place.
    func sync(api: TuvimaAPIClient?, store: SavedStore) {
        self.api = api
        self.store = store
        if seenVersion == nil {
            seenVersion = store.version
            store.load()
            reload()
            Task {
                // Best effort: without Continue the list is still complete.
                let page = try? await api?.continueAll()
                if let first = page?.shelves.first(where: { !$0.items.isEmpty }) {
                    continueShelf = DisplayShelf(key: "continue", title: MyListLogic.continueTitle, items: first.items)
                }
            }
        } else if seenVersion != store.version {
            seenVersion = store.version
            reload(silently: true)
        }
    }

    func pickKind(_ value: String?) {
        guard value != kind else { return }
        selection = selection.cleared()
        kind = value
        reload()
    }

    func pickSort(_ value: MyListSort) {
        guard value != sort else { return }
        sort = value
        reload()
    }

    /// Reads the first page. A silent read keeps the covers on screen until the new ones arrive.
    func reload(silently: Bool = false) {
        guard let api else { return }
        generation += 1
        let mine = generation
        let limit = silently ? min(max(cards.count, MyListLogic.pageSize), 100) : MyListLogic.pageSize
        if !silently {
            cards = []
            hasMore = false
            isLoading = true
        }
        error = nil
        moreFailed = false
        isLoadingMore = false
        let sort = sort, kind = kind
        Task {
            do {
                let page = try await api.myListPage(sort: sort, type: kind, offset: 0, limit: limit)
                guard mine == generation else { return }
                cards = page.items
                kinds = page.kinds
                total = page.totalCount ?? page.items.count
                hasMore = page.hasMore ?? false
                shownSort = MyListSort.fromWire(page.sort)
                selection = selection.retaining(cards.map(\.id))
            } catch {
                guard mine == generation, !isCancellation(error) else { return }
                self.error = listErrorMessage(error)
            }
            isLoading = false
            let finished = try? await api.finishedSavedItems()
            if mine == generation { finishedCount = finished?.count }
        }
    }

    func loadMore() {
        guard let api, !isLoading, !isLoadingMore, hasMore, error == nil, !cards.isEmpty else { return }
        let mine = generation
        let offset = cards.count
        isLoadingMore = true
        moreFailed = false
        let sort = sort, kind = kind
        Task {
            do {
                let page = try await api.myListPage(sort: sort, type: kind, offset: offset)
                guard mine == generation else { return }
                let before = cards.count
                cards = mergedByID(cards, page.items)
                hasMore = (page.hasMore ?? false) && cards.count > before
                total = page.totalCount ?? total
            } catch {
                guard mine == generation else { return }
                moreFailed = !isCancellation(error)
            }
            isLoadingMore = false
        }
    }

    /// Takes titles off My List and offers Undo for exactly what the Engine took.
    func remove(_ keys: [SavedKey]) {
        guard let api, !keys.isEmpty else { return }
        changeFailed = false
        let mine = store?.generation
        Task {
            // Never send one person's titles with another's sign-in.
            guard let mine, mine == store?.generation else { return }
            do {
                // The Engine takes at most 500 at once.
                offerUndo(try await api.removeSavedItems(Array(keys.prefix(500))), startedAs: mine)
            } catch {
                changeFailed = true
            }
        }
    }

    func removeSelected() {
        guard let store else { return }
        let keys = selection.keysToRemove(cards) { SavedLogic.key(for: $0, saved: store.titles) }
        if keys.isEmpty {
            // Nothing ticked has a saved key: say so and stay in Select mode.
            notRemovable = true
            return
        }
        selection = .off
        remove(keys)
    }

    func removeFinished() {
        guard let api else { return }
        changeFailed = false
        let mine = store?.generation
        Task {
            do {
                let finished = Array(try await api.finishedSavedItems().prefix(500))
                if finished.isEmpty {
                    reload(silently: true)
                    return
                }
                guard let mine, mine == store?.generation else { return }
                offerUndo(try await api.removeSavedItems(finished.map(\.key)), startedAs: mine)
            } catch {
                changeFailed = true
            }
        }
    }

    func undoNow() {
        guard let api, let offer = undo else { return }
        undo = nil
        changeFailed = false
        let mine = store?.generation
        Task {
            guard let mine, mine == store?.generation else { return }
            do {
                store?.applied(restored: try await api.restoreSavedItems(offer.removed), startedAs: mine)
            } catch {
                changeFailed = true
            }
        }
    }

    func startSelecting() {
        undo = nil
        notRemovable = false
        selection = selection.started()
    }

    private func offerUndo(_ removed: [SavedItem], startedAs: Int) {
        guard startedAs == store?.generation else { return }
        // The change bumps the saved version, which reads the grid again.
        store?.applied(removed: removed, startedAs: startedAs)
        guard !removed.isEmpty else { return }
        undo = (MyListLogic.removedText(removed.count), removed)
        undoTimer?.cancel()
        undoTimer = Task {
            try? await Task.sleep(for: .seconds(MyListLogic.undoSeconds))
            if !Task.isCancelled { undo = nil }
        }
    }
}

/// My List: Continue, kind chips, sort, Select, Remove finished, the poster grid and an Undo line after any removal.
struct MyListView: View {
    @EnvironmentObject private var environment: AppEnvironment

    var body: some View {
        MyListContent(store: environment.saved)
    }
}

private struct MyListContent: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var shell: ShellModel
    @ObservedObject var store: SavedStore
    @StateObject private var model = MyListModel()

    var body: some View {
        VStack(spacing: 0) {
            if model.selection.isActive { selectBar } else { header }
            ScrollView {
                LazyVStack(alignment: .leading, spacing: TuvimaTokens.space4) {
                    if !model.selection.isActive, let shelf = model.continueShelf { ShelfRow(shelf: shelf) }
                    chips
                    if !model.isLoading && model.error == nil && model.total > 0 {
                        Text(MyListLogic.countText(model.total, pickedKind: model.kind))
                            .font(.subheadline)
                            .foregroundStyle(TuvimaTokens.textSecondaryColor)
                            .padding(.horizontal)
                    }
                    if let offer = model.undo {
                        HStack {
                            Text(offer.message)
                            Spacer()
                            Button(MyListLogic.undo) { model.undoNow() }.frame(minHeight: TuvimaTokens.tapTarget)
                        }
                        .padding(.horizontal)
                    }
                    if model.changeFailed || store.changeFailed {
                        Text(MyListLogic.couldNotChange).foregroundStyle(.red).padding(.horizontal)
                    }
                    grid
                    PageFooter(
                        isLoading: model.isLoadingMore,
                        failure: model.moreFailed ? "\(MyListLogic.couldNotLoad)." : nil
                    ) { model.loadMore() }
                }
                .padding(.bottom, TuvimaTokens.space4)
            }
            .refreshable { model.reload(silently: true) }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task(id: store.version) { model.sync(api: environment.api, store: store) }
    }

    private var header: some View {
        HStack(spacing: 0) {
            PageHeading(MyListLogic.title)
            Menu {
                Picker(MyListLogic.sortBy, selection: Binding(get: { model.shownSort }, set: { model.pickSort($0) })) {
                    ForEach(MyListSort.allCases) { sort in Text(sort.label).tag(sort) }
                }
            } label: {
                Text("\(MyListLogic.sortBy): \(model.shownSort.label)")
                    .font(.subheadline)
                    .lineLimit(1)
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
            .fixedSize()
            Menu {
                Button(MyListSelection.select) { model.startSelecting() }
                    .disabled(model.cards.isEmpty)
                Button(model.finishedCount == 0 ? MyListLogic.nothingFinished : MyListLogic.removeFinished) {
                    model.removeFinished()
                }
                .disabled(model.finishedCount == 0)
            } label: {
                Image(systemName: "ellipsis")
                    .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                    .contentShape(Rectangle())
            }
            .accessibilityLabel(MyListLogic.moreActions)
            .padding(.trailing, TuvimaTokens.space1)
        }
    }

    private var selectBar: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack {
                Text(model.selection.label).font(.headline)
                Spacer()
                Button(MyListSelection.cancel) { model.selection = .off }.frame(minHeight: TuvimaTokens.tapTarget)
            }
            HStack(spacing: TuvimaTokens.space4) {
                let shown = model.cards.map(\.id)
                if model.selection.allSelected(shown) {
                    Button(MyListSelection.clear) { change(model.selection.cleared()) }
                        .frame(minHeight: TuvimaTokens.tapTarget)
                } else {
                    Button(MyListSelection.selectAll) { change(model.selection.selectingAll(shown)) }
                        .frame(minHeight: TuvimaTokens.tapTarget)
                }
                Button(MyListSelection.remove) { model.removeSelected() }
                    .buttonStyle(.borderedProminent)
                    .disabled(!model.selection.canRemove)
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
            if model.notRemovable {
                Text(MyListSelection.nothingToRemove)
                    .font(.subheadline)
                    .foregroundStyle(TuvimaTokens.textSecondaryColor)
            }
        }
        .padding(.horizontal, TuvimaTokens.pageMarginCompact)
        .padding(.vertical, TuvimaTokens.space1)
    }

    private func change(_ next: MyListSelection) {
        model.notRemovable = false
        model.selection = next
    }

    @ViewBuilder
    private var chips: some View {
        if MyListLogic.showsChips(model.kinds) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: TuvimaTokens.space2) {
                    ChoiceChip(
                        label: "\(MyListLogic.all) \(MyListLogic.allCount(model.kinds, total: model.total))",
                        selected: model.kind == nil
                    ) { model.pickKind(nil) }
                    .fixedSize()
                    ForEach(MyListLogic.visibleKinds(model.kinds)) { kind in
                        ChoiceChip(
                            label: "\(kind.label) \(kind.count)",
                            selected: model.kind?.caseInsensitiveCompare(kind.value) == .orderedSame
                        ) { model.pickKind(kind.value) }
                        .fixedSize()
                    }
                }
                .padding(.horizontal)
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Filter by kind")
        }
    }

    @ViewBuilder
    private var grid: some View {
        if let message = model.error {
            MessageBlock(message: "\(MyListLogic.couldNotLoad). \(message)") { model.reload() }
        } else if model.cards.isEmpty && model.isLoading {
            ProgressView().frame(maxWidth: .infinity).padding()
        } else if model.cards.isEmpty {
            VStack(spacing: TuvimaTokens.space2) {
                Text(MyListLogic.emptyTitle).font(.headline)
                Text(MyListLogic.emptyMessage).foregroundStyle(TuvimaTokens.textSecondaryColor)
                Button(MyListLogic.browseHome) { shell.go(to: .home) }
                    .buttonStyle(.borderedProminent)
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
            .frame(maxWidth: .infinity)
            .padding(TuvimaTokens.space6)
        } else {
            LazyVGrid(columns: posterColumns, spacing: 16) {
                ForEach(model.cards) { card in
                    PosterTile(
                        card: card,
                        selection: model.selection.isActive ? model.selection.ids.contains(card.id) : nil,
                        onSelect: { change(model.selection.toggled(card.id)) },
                        onSavedPress: { key in
                            // A tick removes (with Undo); a plus, on a card no longer saved, adds it back.
                            if store.titles?.contains(key) == true { model.remove([key]) } else { store.toggle(key) }
                        }
                    )
                    .onAppear {
                        if card.id == model.cards.suffix(6).first?.id { model.loadMore() }
                    }
                }
            }
            .padding(.horizontal)
        }
    }
}
