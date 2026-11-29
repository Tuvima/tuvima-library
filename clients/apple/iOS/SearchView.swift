import SwiftUI
import TuvimaCore

/// Search across the library; each result opens its details.
struct SearchView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @State private var query = ""
    @State private var state: LoadState<SearchResponse>?
    /// Set when Search covers the screen (iPhone): shows Cancel.
    var onCancel: (() -> Void)? = nil
    @FocusState private var typing: Bool

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                searchBar
                content.frame(maxWidth: .infinity, maxHeight: .infinity)
            }
            .background(TuvimaTokens.bgRoot.ignoresSafeArea())
            .toolbar(.hidden, for: .navigationBar)
            // On the root only: each pushed page brings its own bar.
            .miniPlayerInset()
            .appDestinations()
        }
        // Searches shortly after typing stops, once there are two characters, as the Android app does.
        .task(id: query) {
            let text = query.trimmingCharacters(in: .whitespacesAndNewlines)
            if text.count < SearchLogic.minQueryLength { state = nil }
            guard text.count >= SearchLogic.minQueryLength else { return }
            try? await Task.sleep(for: .milliseconds(350))
            if !Task.isCancelled { await search() }
        }
    }

    /// The box and, over the screen, Cancel: one press leaves Search even while the keyboard is up.
    private var searchBar: some View {
        HStack(spacing: TuvimaTokens.space2) {
            HStack(spacing: TuvimaTokens.space2) {
                Image(systemName: "magnifyingglass").foregroundStyle(TuvimaTokens.textMuted)
                TextField(SearchLogic.placeholder, text: $query)
                    .focused($typing)
                    .submitLabel(.search)
                    .autocorrectionDisabled()
                    .onSubmit { Task { await search() } }
                if !query.isEmpty {
                    Button { query = ""; typing = true } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundStyle(TuvimaTokens.textMuted)
                            .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(SearchLogic.clear)
                }
            }
            .padding(.leading, TuvimaTokens.space3)
            .frame(minHeight: TuvimaTokens.controlHeight)
            .background(TuvimaTokens.bgSurface, in: RoundedRectangle(cornerRadius: TuvimaTokens.controlRadius))
            if let onCancel {
                Button(SearchLogic.cancel, action: onCancel)
                    .frame(minHeight: TuvimaTokens.tapTarget)
            }
        }
        .padding(.horizontal, TuvimaTokens.pageMarginCompact)
        .padding(.vertical, TuvimaTokens.space2)
        .onAppear { if query.isEmpty { typing = true } }
    }

    @ViewBuilder
    private var content: some View {
        switch state {
        case .none:
            MessageBlock(message: SearchLogic.hint)
        case .some(.loading):
            ProgressView("Searching…")
        case .some(.failed(let message)):
            MessageBlock(message: message) { Task { await search() } }
        case .some(.loaded(let response)):
            let groups = SearchLogic.groups(response)
            if groups.isEmpty {
                MessageBlock(message: SearchLogic.noResults(response.query))
            } else {
                List {
                    ForEach(groups) { group in
                        Section(group.title) {
                            ForEach(group.results) { result in row(result) }
                        }
                    }
                }
                .scrollContentBackground(.hidden)
                .scrollDismissesKeyboard(.immediately)
            }
        }
    }

    @ViewBuilder
    private func row(_ result: SearchResult) -> some View {
        let line = SearchLogic.line(result)
        let label = HStack(spacing: TuvimaTokens.space3) {
            ArtworkImage(path: result.artworkUrl)
                .frame(width: 44, height: 56)
                .clipShape(RoundedRectangle(cornerRadius: TuvimaTokens.radiusSm))
            VStack(alignment: .leading) {
                Text(result.title).lineLimit(1)
                if !line.isEmpty {
                    Text(line).font(.caption).foregroundStyle(TuvimaTokens.textMuted).lineLimit(1)
                }
            }
        }
        // A playlist has its own page; the details page does not open one.
        if let playlist = SearchLogic.playlistID(result) {
            NavigationLink(value: PlaylistRoute(id: playlist, name: result.title)) { label }
        } else if let target = result.detailTarget {
            NavigationLink(value: DetailRoute(entityType: target.entityType, id: target.id)) { label }
        } else {
            label
        }
    }

    private func search() async {
        guard let text = SearchLogic.queryToSend(query), let api = environment.api else { return }
        if case .loaded = state {} else { state = .loading }
        do {
            let response = try await api.searchLibrary(text)
            // A newer query has been typed meanwhile: its own search answers.
            guard text == SearchLogic.queryToSend(query) else { return }
            state = .loaded(response)
        } catch {
            if isCancellation(error) { return }
            state = .failed(listErrorMessage(error))
        }
    }
}
