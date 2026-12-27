import SwiftUI
import TuvimaCore

/// What Home draws: the hero card's slides, Continue, and the Home shelves.
private struct HomeContentModel {
    let heroes: [HeroSlide]
    let continuing: [DisplayShelf]
    let shelves: [DisplayShelf]
}

/// Home: the hero card, Continue, a My List row (when the profile has saved titles) and the Home shelves in the order
/// the server gives them.
struct HomeView: View {
    @EnvironmentObject private var environment: AppEnvironment

    var body: some View {
        HomePage(store: environment.saved)
    }
}

private struct HomePage: View {
    @EnvironmentObject private var environment: AppEnvironment
    @EnvironmentObject private var shell: ShellModel
    @ObservedObject var store: SavedStore
    @State private var state: LoadState<HomeContentModel> = .loading
    @State private var myList: [DisplayCard] = []

    var body: some View {
        content
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .task {
                if case .loaded = state { return }
                await load()
            }
            // The row reads again after any plus or tick, so it never shows a title that was just removed.
            .task(id: store.version) {
                store.ensureLoaded()
                await loadMyList()
            }
    }

    /// Best effort: without the row Home is still whole.
    private func loadMyList() async {
        if let page = try? await environment.api?.myListPage(limit: MyListLogic.rowSize) { myList = page.items }
    }

    @ViewBuilder
    private var content: some View {
        switch state {
        case .loading:
            ProgressView("Loading Home…")
        case .failed(let message):
            MessageBlock(message: message) { Task { await load() } }
        case .loaded(let home):
            let shelves = HomeHeroLogic.shelves(continuing: home.continuing, home: home.shelves, myList: myList)
            if home.heroes.isEmpty && shelves.isEmpty {
                MessageBlock(message: HomeHeroLogic.emptyHome) { Task { await load() } }
            } else {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 24) {
                        if home.heroes.isEmpty {
                            PageHeading("Home")
                        } else {
                            HomeHeroCard(slides: home.heroes) { shell.go(to: .section(.listen)) }
                        }
                        if let api = environment.api { BeaconNowPlaying(api: api) }
                        ForEach(shelves) { shelf in
                            ShelfRow(shelf: shelf, onTitle: shelf.key == "my-list" ? { shell.go(to: .myList) } : nil)
                        }
                    }
                    .padding(.vertical)
                }
                .refreshable {
                    await load()
                    await loadMyList()
                }
            }
        }
    }

    private func load() async {
        guard let api = environment.api else {
            state = .failed("This device is not connected to a server.")
            return
        }
        do {
            // Continue is a bonus: if it cannot load, Home still shows its own shelves.
            let continuePage = try? await api.continueAll()
            let home = try await api.homeAnswer()
            state = .loaded(HomeContentModel(
                heroes: home.heroes,
                continuing: continuePage?.shelves ?? [],
                shelves: home.page.shelves
            ))
        } catch {
            if isCancellation(error) { return }
            state = .failed(listErrorMessage(error))
        }
    }
}
