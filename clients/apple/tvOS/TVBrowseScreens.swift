import SwiftUI
import TuvimaCore

/// Home and the pages above it. The remote's Back button goes to the page before; on Home it leaves the app.
struct TVBrowseRoot: View {
    @EnvironmentObject private var model: TVAppModel

    var body: some View {
        NavigationStack(path: $model.path) {
            TVLibraryScreen(lane: nil)
                .navigationDestination(for: TVRoute.self) { route in
                    switch route {
                    case .lane(let lane): TVLibraryScreen(lane: lane)
                    case .search(let query): TVSearchScreen(initial: query)
                    case .detail(let target): TVDetailScreen(target: target)
                    case let .collection(id, name, kind): TVCollectionScreen(id: id, name: name, kind: kind)
                    case .universe(let qid): TVUniverseScreen(qid: qid)
                    case let .photos(items, index): TVPhotoScreen(items: items, index: index)
                    case .settings: TVSettingsScreen()
                    }
                }
        }
        .id(model.revision)
    }
}

/// Reads a page once, showing "Loading…" meanwhile and the error screen if it fails. What was read stays while the
/// person visits another page, so focus and place are kept.
struct TVLoaded<Value, Content: View>: View {
    @EnvironmentObject private var model: TVAppModel
    let message: String
    let load: (TuvimaAPIClient) async throws -> Value
    @ViewBuilder let content: (Value) -> Content

    @State private var value: Value?
    @State private var problem: String?
    @State private var attempt = 0

    var body: some View {
        Group {
            if let value {
                content(value)
            } else if let problem {
                // A page that did not load is tried again; it never costs the pairing.
                TVErrorScreen(message: problem) {
                    self.problem = nil
                    attempt += 1
                }
            } else {
                TVLoadingScreen(message: message)
            }
        }
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .task(id: attempt) {
            guard value == nil, problem == nil, let api = model.api else { return }
            do {
                value = try await load(api)
            } catch {
                if !Task.isCancelled { problem = tvMessage(error) }
            }
        }
    }
}

// MARK: Home and lanes

private struct LibraryPage {
    var title: String
    var subtitle: String?
    var shelves: [DisplayShelf]
    var collections: [CollectionEntry] = []
    var photos: [ViewItem] = []
    var photoNote: String?
}

struct TVLibraryScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let lane: String?
    @State private var query = ""

    var body: some View {
        TVLoaded(message: lane.map { "Loading \($0)…" } ?? TVWords.loadingLibrary, load: load) { page in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 40) {
                    header(page)
                    ForEach(page.shelves) { shelf in
                        TVPagedShelf(shelf: shelf)
                    }
                    if !page.collections.isEmpty {
                        TVShelfRow(title: TVWords.collections, subtitle: TVWords.collectionsLine) {
                            ForEach(page.collections) { TVCollectionCard(entry: $0) }
                        }
                    }
                    if !page.photos.isEmpty {
                        TVShelfRow(title: TVWords.view, subtitle: TVWords.viewLine) {
                            ForEach(Array(page.photos.enumerated()), id: \.element.id) { index, photo in
                                TVPhotoCard(photo: photo) { model.path.append(.photos(page.photos, index)) }
                            }
                        }
                    } else if let note = page.photoNote {
                        VStack(alignment: .leading, spacing: 8) {
                            Text(TVWords.view).font(.title3)
                            Text(note).foregroundStyle(.secondary)
                        }
                        .padding(.horizontal, 64)
                    }
                }
                .padding(.bottom, 64)
            }
        }
    }

    private func header(_ page: LibraryPage) -> some View {
        VStack(alignment: .leading, spacing: 24) {
            VStack(alignment: .leading) {
                Text(page.title.uppercased()).font(.system(size: 56, weight: .bold))
                if let subtitle = page.subtitle { Text(subtitle).foregroundStyle(.secondary) }
            }
            HStack(spacing: 24) {
                ForEach(TVWords.lanes, id: \.self) { name in
                    Button(name.uppercased()) { model.path.append(.lane(name)) }
                }
                Button(TVWords.settings.uppercased()) { model.path.append(.settings) }
            }
            HStack(spacing: 24) {
                TextField(TVWords.search, text: $query).frame(maxWidth: 900)
                Button(TVWords.search.uppercased()) {
                    let text = query.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !text.isEmpty { model.path.append(.search(text)) }
                }
            }
        }
        .padding(.horizontal, 64)
        .padding(.top, 32)
        .focusSection()
    }

    private func load(_ api: TuvimaAPIClient) async throws -> LibraryPage {
        if let lane {
            let page = try await api.browse(lane: lane)
            return LibraryPage(title: page.title, subtitle: page.subtitle, shelves: page.shelves.filter { !$0.items.isEmpty })
        }
        let home = try await api.homeShelves(limit: TVRowPaging.pageSize)
        // Continue, Collections and the photos are extras: Home shows without any that cannot be read.
        let continuing = try? await api.continueAll()
        let collections = (try? await api.collections(limit: 20))?.items ?? []
        var photos: [ViewItem] = []
        var note: String?
        if await api.hasPhotoAccess {
            do {
                photos = Array(try await api.viewTimeline(limit: 30).months.flatMap(\.items).prefix(30))
            } catch TuvimaClientError.photoAccessDenied {
                note = photoAccessDeniedMessage
            } catch {
                photos = []
            }
        } else {
            note = photoAccessDeniedMessage
        }
        return LibraryPage(
            title: home.title, subtitle: home.subtitle,
            shelves: TVBrowse.homeShelves(home, continuing: continuing),
            collections: collections, photos: photos, photoNote: note
        )
    }
}

/// One row of media cards. A Home row the Engine cut short (`hasMore`) reads its next page where it stands when the person nears
/// its end (spec tv-speed-and-remote-navigation D7): nothing is replaced, so the focused card keeps focus. A page that fails says
/// so on the row and is tried again when a card near the end is next drawn.
private struct TVPagedShelf: View {
    @EnvironmentObject private var model: TVAppModel
    @State private var shelf: DisplayShelf
    @State private var loading = false
    @State private var failed = false

    init(shelf: DisplayShelf) { _shelf = State(initialValue: shelf) }

    var body: some View {
        TVShelfRow(title: shelf.title, subtitle: failed ? TVWords.moreFailed : shelf.subtitle) {
            ForEach(Array(shelf.items.enumerated()), id: \.element.id) { index, card in
                TVMediaCard(card: card)
                    .onAppear { loadMore(near: index) }
            }
        }
    }

    @MainActor
    private func loadMore(near index: Int) {
        guard TVRowPaging.shouldLoadMore(index: index, count: shelf.items.count, hasMore: shelf.hasMore ?? false, loading: loading),
              let api = model.api else { return }
        loading = true
        let key = shelf.key
        let offset = shelf.items.count
        Task { @MainActor in
            do {
                let page = try await api.homeShelfPage(key, offset: offset)
                shelf = TVRowPaging.merge(shelf, page: page)
                failed = false
            } catch {
                if !Task.isCancelled { failed = true }
            }
            loading = false
        }
    }
}

struct TVShelfRow<Content: View>: View {
    let title: String
    var subtitle: String?
    @ViewBuilder let content: () -> Content

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            VStack(alignment: .leading) {
                Text(title).font(.title3.bold())
                if let subtitle, !subtitle.isEmpty { Text(subtitle).font(.caption).foregroundStyle(.secondary) }
            }
            .padding(.horizontal, 64)
            ScrollView(.horizontal) {
                LazyHStack(alignment: .top, spacing: 40) { content() }
                    .padding(.horizontal, 64)
                    .padding(.vertical, 24)
            }
            .scrollClipDisabled()
        }
        .focusSection()
    }
}

/// A picture with up to two lines over its foot.
struct TVTile: View {
    let path: String?
    let title: String?
    let line: String?
    var width: CGFloat = 400
    var height: CGFloat = 270
    var photo = false

    var body: some View {
        ZStack(alignment: .bottomLeading) {
            TVArtwork(path: path, photo: photo).frame(width: width, height: height)
            if title != nil || line != nil {
                VStack(alignment: .leading, spacing: 2) {
                    if let title { Text(title).font(.system(size: 28, weight: .semibold)).lineLimit(1) }
                    if let line, !line.isEmpty { Text(line).font(.system(size: 24)).lineLimit(1) }
                }
                .padding(16)
                .frame(width: width, alignment: .leading)
                .background(TuvimaTokens.bgRoot.opacity(0.82))
            }
        }
        .frame(width: width, height: height)
    }
}

struct TVMediaCard: View {
    @EnvironmentObject private var model: TVAppModel
    let card: DisplayCard

    var body: some View {
        Button { model.path.append(.detail(TVDetailTarget(card: card))) } label: {
            TVTile(path: card.artworkPath, title: card.title, line: card.facts.prefix(2).joined(separator: " · "))
        }
        .buttonStyle(.card)
    }
}

struct TVCollectionCard: View {
    @EnvironmentObject private var model: TVAppModel
    let entry: CollectionEntry

    var body: some View {
        Button {
            // A Universe entry carries a Wikidata QID and opens the Universe page; everything else opens its items.
            if let qid = entry.resolvedUniverseQid {
                model.path.append(.universe(qid: qid))
            } else {
                model.path.append(.collection(id: entry.id, name: entry.name, kind: entry.kindLabel))
            }
        } label: {
            TVTile(
                path: entry.coverPaths.first, title: entry.name,
                line: [entry.kindLabel, entry.itemCount.map(itemCountText)].compactMap { $0 }.joined(separator: " · ")
            )
        }
        .buttonStyle(.card)
    }
}

struct TVPhotoCard: View {
    let photo: ViewItem
    let open: () -> Void

    var body: some View {
        Button(action: open) {
            TVTile(
                path: ClientRoutes.viewThumbnail(photo.id, size: 320), title: nil,
                line: photo.isVideo ? TVWords.video : nil, width: 270, height: 270, photo: true
            )
        }
        .buttonStyle(.card)
        .accessibilityLabel(photo.displayTitle)
    }
}

// MARK: Search

struct TVSearchScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let initial: String
    @State private var query = ""
    @State private var searched = ""
    @State private var rows: [TVSearchRow]?
    @State private var problem: String?

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 24) {
                Text(TVWords.search.uppercased()).font(.system(size: 56, weight: .bold))
                HStack(spacing: 24) {
                    TextField(TVWords.search, text: $query).frame(maxWidth: 1000)
                    Button(TVWords.search.uppercased()) {
                        let text = query.trimmingCharacters(in: .whitespacesAndNewlines)
                        if !text.isEmpty { searched = text }
                    }
                }
                .focusSection()
                if let problem {
                    Text(problem)
                } else if let rows {
                    if rows.isEmpty { Text(TVWords.noResults(searched)) }
                    ForEach(rows) { row in
                        Button {
                            model.path.append(.detail(TVDetailTarget(entityType: row.entityType, id: row.entityID)))
                        } label: {
                            VStack(alignment: .leading) {
                                Text(row.title).font(.headline)
                                if let subtitle = row.subtitle { Text(subtitle).font(.caption) }
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(24)
                        }
                        .buttonStyle(.card)
                    }
                } else {
                    ProgressView("Searching…")
                }
            }
            .padding(64)
        }
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .onAppear {
            if searched.isEmpty {
                query = initial
                searched = initial
            }
        }
        .task(id: searched) {
            guard !searched.isEmpty, let api = model.api else { return }
            let wanted = searched
            problem = nil
            do {
                let found = try await api.search(query: wanted)
                if wanted == searched { rows = TVBrowse.searchRows(found) }
            } catch {
                if !Task.isCancelled { problem = tvMessage(error) }
            }
        }
    }
}

// MARK: Details

struct TVDetailScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let target: TVDetailTarget

    var body: some View {
        TVLoaded(message: "Loading details…") { api in
            try TVDetail.parse(try await api.fetchData(path: ClientRoutes.details(entityType: target.entityType, id: target.id)))
        } content: { detail in
            VStack(alignment: .leading, spacing: 20) {
                Text(detail.page.title).font(.system(size: 76, weight: .bold)).lineLimit(2)
                if let subtitle = detail.page.subtitle, !subtitle.isEmpty { Text(subtitle).font(.title3) }
                if let facts = detail.page.facts?.summary, !facts.isEmpty { Text(facts).foregroundStyle(.secondary) }
                if let description = detail.page.description, !description.isEmpty {
                    Text(description).lineLimit(8).frame(maxWidth: 1250, alignment: .leading)
                }
                HStack(spacing: 24) {
                    // A page with nothing to press still has to hold focus, so Back reaches it.
                    if target.playableAssetID == nil && detail.universeQID == nil {
                        Color.clear.frame(width: 1, height: 1).focusable()
                    }
                    if let asset = target.playableAssetID {
                        Button(TVWords.play) {
                            model.play(TVPlayRequest(
                                assetID: asset, title: detail.page.title, entityType: target.entityType, entityID: target.id
                            ))
                        }
                    }
                    if let qid = detail.universeQID {
                        Button(TVWords.universe) { model.path.append(.universe(qid: qid)) }
                    }
                }
                .padding(.top, 24)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
            .padding(72)
        }
    }
}

// MARK: One collection

struct TVCollectionScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let id: UUID
    let name: String
    let kind: String

    @State private var more: [CollectionItem] = []
    @State private var cursor: String?
    @State private var followed = false
    @State private var loadingMore = false
    @State private var moreProblem: String?

    var body: some View {
        TVLoaded(message: "Loading \(name)…") { api in
            let page = try await api.collectionItems(id: id, limit: 48)
            // Without the cards a title still opens; it just has no Play button.
            let cards = (try? await api.groupCards(collectionID: id))?.shelves.flatMap(\.items) ?? []
            return (page, playableAssets(byWork: cards))
        } content: { page, playable in
            ScrollView {
                VStack(alignment: .leading, spacing: 32) {
                    VStack(alignment: .leading) {
                        Text(name.uppercased()).font(.system(size: 56, weight: .bold))
                        Text(kind).foregroundStyle(.secondary)
                    }
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 300), spacing: 40)], spacing: 40) {
                        ForEach(page.items + more) { item in
                            Button {
                                let detail = item.detailTarget
                                model.path.append(.detail(TVDetailTarget(
                                    entityType: detail.entityType, id: detail.id,
                                    playableAssetID: item.workId.flatMap { playable[$0] }
                                )))
                            } label: {
                                TVTile(path: item.coverUrl, title: item.title, line: item.creator, width: 300, height: 450)
                            }
                            .buttonStyle(.card)
                        }
                    }
                    let next = followed ? cursor : (page.canLoadMore ? page.nextCursor : nil)
                    if let moreProblem { Text(moreProblem) }
                    if let next {
                        Button(TVWords.more) { loadMore(next) }.disabled(loadingMore)
                    }
                }
                .padding(.horizontal, 64)
                .padding(.vertical, 32)
            }
        }
    }

    private func loadMore(_ from: String) {
        guard let api = model.api, !loadingMore else { return }
        loadingMore = true
        moreProblem = nil
        Task {
            do {
                let page = try await api.collectionItems(id: id, cursor: from, limit: 48)
                more = mergedByID(more, page.items)
                cursor = page.canLoadMore ? page.nextCursor : nil
                followed = true
            } catch {
                moreProblem = tvMessage(error)
            }
            loadingMore = false
        }
    }
}

// MARK: Universe

/// The totals, each Series as a row (with its "Also in this world" row), then read-only Cast and Adaptations.
struct TVUniverseScreen: View {
    let qid: String

    var body: some View {
        TVLoaded(message: "Loading Universe…") { api in
            try await api.universe(qid: qid)
        } content: { universe in
            ScrollView {
                VStack(alignment: .leading, spacing: 40) {
                    VStack(alignment: .leading, spacing: 16) {
                        Text(universe.name.uppercased()).font(.system(size: 56, weight: .bold))
                        let totals = universeTotalsLine(universe)
                        if !totals.isEmpty { Text(totals) }
                        if let description = universe.description {
                            Text(description).foregroundStyle(.secondary).frame(maxWidth: 1400, alignment: .leading)
                        }
                    }
                    .padding(.horizontal, 64)
                    ForEach(universe.shelves) { member in
                        if let rows = universeShelfPresentation(member) { shelf(rows) }
                    }
                    if !universe.cast.isEmpty {
                        VStack(alignment: .leading, spacing: 16) {
                            Text("Cast").font(.title3.bold())
                            // Focusable without an action, so the remote can move down here and the page scrolls.
                            ForEach(universe.cast) { member in
                                TVReadOnlyLine(title: member.name, line: castCharactersLine(member))
                            }
                        }
                        .padding(.horizontal, 64)
                    }
                    if !universe.adaptations.isEmpty {
                        VStack(alignment: .leading, spacing: 16) {
                            Text("Adaptations").font(.title3.bold())
                            ForEach(universe.adaptations) { TVReadOnlyLine(title: adaptationLine($0), line: nil) }
                        }
                        .padding(.horizontal, 64)
                    }
                }
                .padding(.vertical, 32)
            }
        }
    }

    @ViewBuilder
    private func shelf(_ rows: UniverseShelfPresentation) -> some View {
        if rows.showsRun {
            TVShelfRow(title: rows.title, subtitle: rows.kindLine) {
                ForEach(rows.runShelf.items) { TVMediaCard(card: $0) }
            }
        }
        if let also = rows.alsoShelf {
            // With no numbered run, the Series heading already says "Also in this world" and carries the count.
            TVShelfRow(
                title: rows.showsRun ? (rows.alsoHeading ?? also.title) : rows.title,
                subtitle: rows.showsRun ? nil : rows.kindLine
            ) {
                ForEach(also.items) { TVMediaCard(card: $0) }
            }
        }
    }
}

private struct TVReadOnlyLine: View {
    let title: String
    let line: String?
    @FocusState private var focused: Bool

    var body: some View {
        VStack(alignment: .leading) {
            Text(title)
            if let line { Text(line).font(.caption).foregroundStyle(.secondary) }
        }
        .padding(12)
        .frame(maxWidth: 900, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 12).fill(focused ? TuvimaTokens.bgSurfaceHover : .clear))
        .focusable()
        .focused($focused)
    }
}

// MARK: Photos

struct TVPhotoScreen: View {
    @EnvironmentObject private var model: TVAppModel
    let items: [ViewItem]
    @State var index: Int
    @State private var image: UIImage?
    @State private var failed = false

    var body: some View {
        let item = items[min(max(index, 0), items.count - 1)]
        VStack(spacing: 24) {
            ZStack {
                if let image {
                    Image(uiImage: image).resizable().scaledToFit()
                } else if failed {
                    Text(TVWords.somethingWrong)
                } else {
                    ProgressView()
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .accessibilityLabel(item.displayTitle)
            HStack(spacing: 24) {
                // With one picture both buttons are off: something still has to hold focus, so Back reaches the page.
                if items.count <= 1 { Color.clear.frame(width: 1, height: 1).focusable() }
                Button(TVWords.previous) { index -= 1 }.disabled(index <= 0)
                Button(TVWords.next) { index += 1 }.disabled(index >= items.count - 1)
                Text([item.displayTitle, item.capturedAt.map { String($0.prefix(10)) }, item.locationName]
                    .compactMap { $0 }.joined(separator: " · "))
                    .lineLimit(1)
                Spacer()
            }
        }
        .padding(.horizontal, 64)
        .padding(.vertical, 32)
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .task(id: item.id) {
            image = nil
            failed = false
            image = await tvPicture(ClientRoutes.viewPreview(item.id, size: 1280), api: model.api, photo: true)
            failed = image == nil && !Task.isCancelled
        }
    }
}
