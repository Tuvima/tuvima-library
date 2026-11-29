import SwiftUI
import TuvimaCore

/// The newest titles the profile may see, a page at a time by the Engine's cursor, optionally Watch, Read or Listen.
@MainActor
final class RecentlyAddedModel: ObservableObject {
    @Published private(set) var cards: [DisplayCard] = []
    @Published private(set) var type: String?
    @Published private(set) var availableTypes: [String]?
    @Published private(set) var isLoading = false
    @Published private(set) var error: String?
    private var cursor: String?
    private var hasMore = false
    private var generation = 0
    private var started = false

    func loadIfNeeded(api: TuvimaAPIClient?) {
        if !started { reload(api: api) }
    }

    func pick(_ value: String?, api: TuvimaAPIClient?) {
        guard value != type else { return }
        type = value
        reload(api: api)
    }

    func reload(api: TuvimaAPIClient?) {
        started = true
        generation += 1
        cards = []
        cursor = nil
        hasMore = true
        isLoading = false
        error = nil
        fetch(api: api)
    }

    func loadMore(api: TuvimaAPIClient?) {
        guard error == nil, !cards.isEmpty else { return }
        fetch(api: api)
    }

    func retryMore(api: TuvimaAPIClient?) {
        error = nil
        fetch(api: api)
    }

    private func fetch(api: TuvimaAPIClient?) {
        guard !isLoading, hasMore else { return }
        guard let api else {
            error = "This device is not connected to a server."
            return
        }
        let mine = generation
        let requested = type
        let after = cursor
        isLoading = true
        Task {
            do {
                let page = try await api.recentPage(type: requested, cursor: after)
                guard mine == generation else { return }
                cards = mergedByID(cards, page.cards)
                cursor = page.nextCursor
                hasMore = (page.hasMore ?? false) && page.nextCursor != nil
                // The filter list comes with the first page of the unfiltered view and stays while a filter is on.
                if requested == nil, after == nil { availableTypes = page.availableTypes }
            } catch {
                guard mine == generation else { return }
                if isCancellation(error) { started = false } else { self.error = listErrorMessage(error) }
            }
            isLoading = false
        }
    }
}

struct RecentlyAddedView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @StateObject private var model = RecentlyAddedModel()

    var body: some View {
        VStack(spacing: 0) {
            PageHeading(RecentlyAddedLogic.title)
            chips
            content.frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .task {
            environment.saved.ensureLoaded()
            model.loadIfNeeded(api: environment.api)
        }
    }

    @ViewBuilder
    private var chips: some View {
        let types = RecentlyAddedLogic.typeChips(model.availableTypes)
        if !types.isEmpty {
            HStack(spacing: TuvimaTokens.space2) {
                ChoiceChip(label: RecentlyAddedLogic.all, selected: model.type == nil) {
                    model.pick(nil, api: environment.api)
                }
                ForEach(types) { chip in
                    ChoiceChip(label: chip.label, selected: model.type == chip.value) {
                        model.pick(chip.value, api: environment.api)
                    }
                }
            }
            .padding(.horizontal, TuvimaTokens.pageMarginCompact)
        }
    }

    @ViewBuilder
    private var content: some View {
        if let message = model.error, model.cards.isEmpty {
            MessageBlock(message: message) { model.reload(api: environment.api) }
        } else if model.cards.isEmpty && model.isLoading {
            ProgressView()
        } else if model.cards.isEmpty {
            MessageBlock(message: RecentlyAddedLogic.empty)
        } else {
            ScrollView {
                LazyVGrid(columns: posterColumns, spacing: 16) {
                    ForEach(model.cards) { card in
                        PosterTile(card: card)
                            .onAppear {
                                if card.id == model.cards.suffix(6).first?.id { model.loadMore(api: environment.api) }
                            }
                    }
                }
                .padding()
                PageFooter(isLoading: model.isLoading, failure: model.error) { model.retryMore(api: environment.api) }
            }
            .refreshable { model.reload(api: environment.api) }
        }
    }
}
