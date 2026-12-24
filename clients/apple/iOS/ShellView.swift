import SwiftUI
import TuvimaCore

/// The paired app, laid out as the Dashboard and the Android app are on a phone: a top bar, the section chips, the page,
/// and a floating dock of three tabs (Home, Search, My List). A wide window (a regular iPad) shows a sidebar with the
/// same names instead; a narrow iPad window falls back to the phone layout.
struct ShellView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @Environment(\.horizontalSizeClass) private var horizontalSizeClass
    @Environment(\.scenePhase) private var scenePhase
    @StateObject private var model = ShellModel()

    private var usesSidebar: Bool { horizontalSizeClass == .regular }

    var body: some View {
        Group {
            if usesSidebar {
                HStack(spacing: 0) {
                    ShellSidebar(model: model)
                    // Search brings its own navigation, so it replaces the page column instead of sitting inside it.
                    if model.destination == .search {
                        SearchView().id(environment.sessionRevision)
                    } else {
                        pages
                    }
                }
            } else {
                pages
            }
        }
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .overlay {
            if model.menuOpen && !usesSidebar { ShellMenu(model: model) }
        }
        // A Watch Together invitation floats over the page, whichever page it is.
        .overlay(alignment: .top) {
            if let room = environment.together { WatchTogetherInviteHost(room: room) }
        }
        .fullScreenCover(isPresented: $model.searchOpen) {
            SearchView(onCancel: { model.searchOpen = false })
                .id(environment.sessionRevision)
                // An alert on the screen underneath cannot show over Search.
                .modifier(DownloadNoticeModifier(manager: environment.downloads))
        }
        .environmentObject(model)
        .environment(\.treatAsKids, model.isKids)
        .task {
            openPendingDetail()
            // The person is paired by now: load their downloads and bring the Engine's list up to date.
            await environment.downloads.activate()
            await PlaylistSync.refreshAll(environment)
        }
        .task(id: environment.sessionRevision) { await model.loadProfiles(api: environment.api) }
        .modifier(DownloadNoticeModifier(manager: environment.downloads, isActive: !model.searchOpen))
        .onChange(of: environment.sessionRevision) { _, _ in model.profileSwitched() }
        .onChange(of: environment.pendingDetail) { _, _ in openPendingDetail() }
        .onChange(of: usesSidebar) { _, sidebar in
            model.menuOpen = false
            // The phone layout has no Search page: show Search over the screen instead.
            if !sidebar && model.destination == .search {
                model.go(to: .home)
                model.searchOpen = true
            }
        }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active {
                Task {
                    await model.loadProfiles(api: environment.api)
                    await PlaylistSync.refreshAll(environment)
                }
            }
        }
    }

    private var pages: some View {
        NavigationStack(path: $model.path) {
            VStack(spacing: 0) {
                if !usesSidebar {
                    ShellTopBar(model: model)
                    if model.destination.showsChips { ShellChipRow(model: model) }
                }
                page
                    .id(environment.sessionRevision)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    // Without a top bar the page would touch the status bar.
                    .padding(.top, usesSidebar ? TuvimaTokens.space3 : 0)
            }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                VStack(spacing: 0) {
                    MiniPlayerBar()
                    if !usesSidebar { ShellDock(model: model) }
                }
            }
            .background(TuvimaTokens.bgRoot.ignoresSafeArea())
            .toolbar(.hidden, for: .navigationBar)
            .appDestinations()
        }
    }

    @ViewBuilder
    private var page: some View {
        switch model.destination {
        case .home, .search:
            HomeView()
        case .myList:
            MyListView()
        case .recentlyAdded:
            RecentlyAddedView()
        case .downloads:
            DownloadsView()
        case .section(let section):
            SectionView(section: section)
        case .settings:
            SettingsView(limited: model.isKids, signOutAsked: $model.signOutAsked)
        }
    }

    /// A `tuvima://details/{type}/{id}` link opens its details over Home.
    private func openPendingDetail() {
        guard let link = environment.consumePendingDetail() else { return }
        model.openLink(DetailRoute(entityType: link.entityType, id: link.id))
    }
}
