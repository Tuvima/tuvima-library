import SwiftUI
import TuvimaCore

// View's People and Places, and one person's or place's photos. All of it is the signed-in person's own photos.

/// The people in the photos, as round pictures with a name and a count.
struct PeopleListView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @StateObject private var model = CursorListModel<ViewPerson>()

    private func fetch(cursor: String?, shown: Int) async throws -> CursorPage<ViewPerson> {
        let page = try await requireAPI(environment).viewPeoplePage(cursor: cursor)
        return CursorPage(
            items: page.items,
            nextCursor: page.nextCursor,
            hasMore: (page.hasMore ?? false) && page.nextCursor != nil,
            capability: page.capability
        )
    }

    var body: some View {
        Group {
            if let message = model.error, model.items.isEmpty {
                MessageBlock(message: message, retry: model.photosDenied ? nil : { model.retry(fetch) })
            } else if model.items.isEmpty && !model.isLoaded {
                ProgressView()
            } else if model.items.isEmpty {
                MessageBlock(message: ViewDiscoveryLogic.emptyText(model.capability, fallback: ViewDiscoveryLogic.emptyPeople))
            } else {
                ScrollView {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 100, maximum: 160), spacing: 12, alignment: .top)], spacing: 16) {
                        ForEach(model.items) { person in
                            let name = ViewDiscoveryLogic.name(person)
                            NavigationLink(value: PhotoGroupRoute(kind: .person, key: person.key, name: name)) {
                                VStack(spacing: 4) {
                                    Color.clear
                                        .aspectRatio(1, contentMode: .fit)
                                        .overlay {
                                            ArtworkImage(
                                                path: person.representativeAssetId.map { ClientRoutes.viewThumbnail($0, size: 320) },
                                                photo: true
                                            )
                                        }
                                        .clipShape(Circle())
                                    Text(name).font(.subheadline).lineLimit(1)
                                    Text(ViewDiscoveryLogic.countText(person.assetCount ?? 0))
                                        .font(.caption)
                                        .foregroundStyle(TuvimaTokens.textMuted)
                                        .lineLimit(1)
                                }
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                            .onAppear { if person.id == model.items.suffix(6).first?.id { model.loadMore(fetch) } }
                        }
                    }
                    .padding()
                    PageFooter(isLoading: model.isLoading, failure: model.error) { model.retry(fetch) }
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task { if !model.isLoaded { model.loadMore(fetch) } }
    }
}

/// The places the photos cluster around.
struct PlacesListView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @StateObject private var model = CursorListModel<ViewPlace>()

    private func fetch(cursor: String?, shown: Int) async throws -> CursorPage<ViewPlace> {
        let page = try await requireAPI(environment).viewPlacesPage(cursor: cursor)
        return CursorPage(
            items: page.items,
            nextCursor: page.nextCursor,
            hasMore: (page.hasMore ?? false) && page.nextCursor != nil,
            capability: page.capability
        )
    }

    var body: some View {
        Group {
            if let message = model.error, model.items.isEmpty {
                MessageBlock(message: message, retry: model.photosDenied ? nil : { model.retry(fetch) })
            } else if model.items.isEmpty && !model.isLoaded {
                ProgressView()
            } else if model.items.isEmpty {
                MessageBlock(message: ViewDiscoveryLogic.emptyText(model.capability, fallback: ViewDiscoveryLogic.emptyPlaces))
            } else {
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(model.items) { place in
                            let name = ViewDiscoveryLogic.name(place)
                            NavigationLink(value: PhotoGroupRoute(kind: .place, key: place.key, name: name)) {
                                HStack(spacing: TuvimaTokens.space3) {
                                    ArtworkImage(
                                        path: place.representativeAssetId.map { ClientRoutes.viewThumbnail($0, size: 160) },
                                        photo: true
                                    )
                                    .frame(width: 56, height: 56)
                                    .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusMd))
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(name).lineLimit(1)
                                        Text(ViewDiscoveryLogic.countText(place.assetCount ?? 0))
                                            .font(.caption)
                                            .foregroundStyle(TuvimaTokens.textMuted)
                                    }
                                    Spacer(minLength: 0)
                                }
                                .frame(minHeight: 64)
                                .padding(.horizontal, TuvimaTokens.pageMarginCompact)
                                .contentShape(Rectangle())
                            }
                            .buttonStyle(.plain)
                            .onAppear { if place.id == model.items.suffix(8).first?.id { model.loadMore(fetch) } }
                        }
                        PageFooter(isLoading: model.isLoading, failure: model.error) { model.retry(fetch) }
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task { if !model.isLoaded { model.loadMore(fetch) } }
    }
}

/// One person's or one place's photos and videos, newest first, as a grid.
struct PhotoGroupView: View {
    @EnvironmentObject private var environment: AppEnvironment
    let route: PhotoGroupRoute
    @StateObject private var model = CursorListModel<ViewItem>()
    @State private var viewer: ViewerSelection?

    private func fetch(cursor: String?, shown: Int) async throws -> CursorPage<ViewItem> {
        let api = try requireAPI(environment)
        let page: ViewItemPage
        switch route.kind {
        case .person: page = try await api.viewPersonItems(route.key, cursor: cursor)
        case .place: page = try await api.viewPlaceItems(route.key, cursor: cursor)
        }
        return CursorPage(
            items: page.items,
            nextCursor: page.nextCursor,
            hasMore: (page.hasMore ?? false) && page.nextCursor != nil
        )
    }

    var body: some View {
        Group {
            if let message = model.error, model.items.isEmpty {
                MessageBlock(message: message, retry: model.photosDenied ? nil : { model.retry(fetch) })
            } else if model.items.isEmpty && !model.isLoaded {
                ProgressView()
            } else if model.items.isEmpty {
                MessageBlock(message: route.kind == .person
                    ? ViewDiscoveryLogic.noPersonItems : ViewDiscoveryLogic.noPlaceItems)
            } else {
                ScrollView {
                    LazyVGrid(columns: photoColumns, spacing: 2) {
                        ForEach(model.items) { item in
                            Button {
                                if let index = model.items.firstIndex(where: { $0.id == item.id }) {
                                    viewer = ViewerSelection(items: model.items, index: index)
                                }
                            } label: { PhotoCell(item: item) }
                            .buttonStyle(.plain)
                            .onAppear { if item.id == model.items.suffix(12).first?.id { model.loadMore(fetch) } }
                        }
                    }
                    PageFooter(isLoading: model.isLoading, failure: model.error) { model.retry(fetch) }
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .navigationTitle(route.name)
        .navigationBarTitleDisplayMode(.inline)
        .fullScreenCover(item: $viewer) { selection in
            PhotoViewer(items: selection.items, startIndex: selection.index)
        }
        .task { if !model.isLoaded { model.loadMore(fetch) } }
    }
}
