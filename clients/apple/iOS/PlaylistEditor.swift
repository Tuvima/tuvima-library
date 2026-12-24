import SwiftUI
import TuvimaCore

extension Notification.Name {
    static let personalPlaylistChanged = Notification.Name("tuvima.personalPlaylistChanged")
}

private struct EditSession: Identifiable {
    let id = UUID()
    let binding: ProfileBinding
    let api: TuvimaAPIClient
    let initial: String
    let draft: PlaylistDraft
    let assets: [UUID]
    let namespace: String?
}

struct PlaylistActions: View {
    @EnvironmentObject private var environment: AppEnvironment
    var id: UUID? = nil
    var saved: () -> Void = {}
    @State private var session: EditSession?
    @State private var binding: ProfileBinding?
    @State private var canEdit = false
    @State private var keep = false
    @State private var namespace: String?
    @State private var message = ""

    var body: some View {
        VStack {
            HStack {
                if canEdit && id != PlaylistSync.favorites {
                    if id == nil {
                        Menu("New playlist") {
                            Button("Choose songs") { begin("new") }
                            Button("Smart playlist") { begin("smart") }
                            Button("Save queue") { begin("queue") }
                                .disabled(environment.playback.queue.isEmpty || environment.playback.queue.contains { $0.kind != .music })
                        }
                    } else {
                        Button("Edit playlist") { begin("load") }
                    }
                } else if id == nil && binding != nil {
                    Text("Pair with playlist editing enabled to make changes.").font(.footnote)
                }
                if let id, let namespace {
                    Button(keep ? "Stop syncing downloads" : "Keep downloaded") {
                        keep.toggle()
                        PlaylistSync.set(keep, id: id, namespace: namespace)
                        message = keep ? "Checking downloads…" : "Existing downloads are kept."
                    }
                    .task(id: keep) {
                        if keep { message = await PlaylistSync.refresh(id, environment: environment) }
                    }
                }
            }
            .buttonStyle(.bordered)
            if !message.isEmpty { Text(message).font(.footnote) }
        }
        .task(id: environment.sessionRevision) {
            guard let api = environment.api, let token = await api.currentToken else { return }
            binding = await api.profileBinding
            canEdit = token.scope.split(separator: " ").contains("playlists.write")
            let key = PlaylistSync.namespace(api, token)
            if let id { keep = PlaylistSync.ids(key).contains(id) }
            namespace = key
        }
        .sheet(item: $session) { edit in
            PlaylistEditor(session: edit) {
                NotificationCenter.default.post(name: .personalPlaylistChanged, object: nil)
                session = nil
                saved()
            }
        }
    }

    private func begin(_ action: String) {
        guard let api = environment.api, let binding else { return }
        session = EditSession(binding: binding, api: api, initial: action,
                              draft: PlaylistDraft(id: id ?? UUID(), smart: action == "smart"),
                              assets: action == "queue" ? environment.playback.queue.map(\.assetID) : [], namespace: namespace)
    }
}

private struct PlaylistEditor: View {
    @EnvironmentObject private var environment: AppEnvironment
    @Environment(\.dismiss) private var dismiss
    let session: EditSession
    let saved: () -> Void
    @State private var draft: PlaylistDraft
    @State private var base: PlaylistDraft
    @State private var undo: [PlaylistDraft] = []
    @State private var search = ""
    @State private var results: [PlaylistChoice] = []
    @State private var busy = false
    @State private var conflict = false
    @State private var loaded: Bool
    @State private var message: String?
    @State private var confirming = false

    init(session: EditSession, saved: @escaping () -> Void) {
        self.session = session
        self.saved = saved
        _draft = State(initialValue: session.draft)
        _base = State(initialValue: session.draft)
        _loaded = State(initialValue: session.initial == "new" || session.initial == "smart")
    }

    var body: some View {
        NavigationStack {
            Form {
                if let message { Text(message) }
                if busy {
                    ProgressView()
                } else if !loaded {
                    Button("Retry") { request(session.initial) }
                } else if draft.deleted {
                    Text("Deleted \(draft.name)")
                    Button("Undo delete") { request("restore") }
                } else if conflict {
                    Button("Reload") { request("load") }
                    Button("Review my edits") { request("reapply") }
                } else {
                    Section {
                        TextField("Playlist name", text: Binding(get: { draft.name }, set: { text in change { $0.name = text } }))
                        if !draft.revision.isEmpty {
                            Button("Duplicate") { change { $0 = $0.duplicate() } }
                            Button("Delete", role: .destructive) { confirming = true }
                        }
                    }
                    if draft.rules.isEmpty { songs } else { rules }
                }
            }
            .navigationTitle("Playlist")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(draft.deleted ? "Done" : "Cancel") {
                        if draft.deleted {
                            if let key = session.namespace { PlaylistSync.set(false, id: draft.id, namespace: key) }
                            saved()
                        } else { dismiss() }
                    }.disabled(busy)
                }
                ToolbarItemGroup(placement: .confirmationAction) {
                    if loaded && !draft.deleted && !conflict {
                        Button("Undo") { if let last = undo.popLast() { draft = last } }.disabled(busy || undo.isEmpty)
                        Button("Save") { request(draft.saveAction) }.disabled(busy || !draft.valid)
                    }
                }
            }
            .confirmationDialog("Delete \(draft.name)?", isPresented: $confirming, titleVisibility: .visible) {
                Button("Delete playlist", role: .destructive) { request("delete") }
            }
        }
        .interactiveDismissDisabled(busy || draft.deleted)
        .task { if !loaded { request(session.initial) } }
    }

    @ViewBuilder
    private var songs: some View {
        Section("Add songs") {
            TextField("Song or artist", text: $search).onSubmit { request("search") }
            Button("Search") { request("search") }
            ForEach(results, id: \.id) { result in
                Button("Add \(result.label)") {
                    change { $0.songs.append(result) }
                    results = []
                }
            }
        }
        Section("Songs · \(draft.songs.count)") {
            ForEach(Array(draft.songs.enumerated()), id: \.offset) { index, song in
                HStack {
                    Text(song.label)
                    Spacer()
                    Menu {
                        Button("Move up") { change { $0.songs.swapAt(index, index - 1) } }.disabled(index == 0)
                        Button("Move down") { change { $0.songs.swapAt(index, index + 1) } }.disabled(index + 1 == draft.songs.count)
                        Button("Remove", role: .destructive) { change { $0.songs.remove(at: index) } }
                    } label: { Image(systemName: "ellipsis.circle").accessibilityLabel("Edit song") }
                }
            }
            .onMove { from, to in change { $0.songs.move(fromOffsets: from, toOffset: to) } }
        }
    }

    @ViewBuilder
    private var rules: some View {
        Section("Include songs matching all rules") {
            ForEach(Array(draft.rules.enumerated()), id: \.offset) { index, rule in
                Picker("Field", selection: Binding(get: { rule.field }, set: { field in
                    change {
                        $0.rules[index].field = field
                        $0.rules[index].op = field == "year" ? "eq" : "contains"
                    }
                })) {
                    ForEach(["artist", "title", "album", "genre", "composer", "year"], id: \.self) { Text($0.capitalized).tag($0) }
                }
                Picker("Comparison", selection: Binding(get: { rule.op }, set: { op in change { $0.rules[index].op = op } })) {
                    ForEach(rule.operators, id: \.self) { op in
                        Text(["eq": "equals", "gte": "at least", "lte": "at most"][op] ?? op).tag(op)
                    }
                }
                TextField(rule.field.capitalized, text: Binding(get: { rule.value }, set: { text in
                    change { $0.rules[index].value = text }
                }))
                if draft.rules.count > 1 {
                    Button("Remove rule", role: .destructive) { change { $0.rules.remove(at: index) } }
                }
            }
            if draft.rules.count < 12 { Button("Add rule") { change { $0.rules.append(PlaylistCondition()) } } }
        }
    }

    private func change(_ action: (inout PlaylistDraft) -> Void) {
        if undo.count >= 25 { undo.removeFirst() }
        undo.append(draft)
        action(&draft)
    }

    private func request(_ action: String) {
        guard !busy else { return }
        busy = true
        message = nil
        Task { @MainActor in
            defer { busy = false }
            do {
                let reply = try await session.api.editPlaylist(draft, action: action == "reapply" ? "load" : action,
                    binding: session.binding, search: search, assets: session.assets)
                guard environment.api === session.api else { return }
                switch action {
                case "search":
                    results = reply.songs
                    if results.isEmpty { message = "No songs found." }
                case "load", "queue", "reapply":
                    draft = action == "reapply" ? draft.reapply(base: base, latest: reply) : reply
                    if action == "reapply" { message = "Review the updated order and any new songs before saving." }
                    base = reply
                    undo = []
                    loaded = true
                    conflict = false
                case "delete":
                    draft = reply
                default:
                    _ = await PlaylistSync.refresh(reply.id, environment: environment)
                    saved()
                }
            } catch TuvimaClientError.http(let status, _) {
                switch status {
                case 403: message = "Editing is unavailable for this profile or pairing."
                case 404: message = "This playlist or one of its songs is unavailable."
                case 409:
                    conflict = true
                    message = "Changed elsewhere. Reload or review your edits on the latest version. Your order and removals may replace other changes."
                case 422: message = "Edit these advanced rules on the Dashboard."
                case 400: message = "Check the name, songs and rules."
                default: message = "Could not finish. Try the same action again."
                }
            } catch { message = "Could not finish. Try the same action again." }
        }
    }
}
