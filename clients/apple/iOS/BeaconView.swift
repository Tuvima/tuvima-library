import SwiftUI
import TuvimaCore

struct BeaconView: View {
    let api: TuvimaAPIClient
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    @State private var devices: [BeaconDevice] = []
    @State private var selected: BeaconDevice?
    @State private var lens: BeaconLens?
    @State private var binding: ProfileBinding?
    @State private var guideInitialized = false
    @State private var guide: UUID?
    @State private var mode = 0
    @State private var focus: UUID?
    @State private var reveal: UUID?
    @State private var hidden: Set<String> = []
    @State private var status = "Looking for sessions…"
    @State private var revision = UUID()
    private let modes = ["Quick view", "Explore this moment", "Explore the World", "Bookmarks"]

    var body: some View {
        NavigationStack {
            List {
                Text(status)
                if let selected {
                    Text(selected.deviceName ?? selected.client)
                    Text(selected.positionSeconds.formatted(.number.precision(.fractionLength(0))) + " s · " + selected.playbackState)
                    Button("Stop following") { choose(nil) }
                    if let lens { content(lens) }
                } else {
                    if let binding {
                        BeaconLookup(api: api, owner: binding, target: nil)
                    }
                    ForEach(devices) { device in
                        Section(device.deviceName ?? device.client) {
                            if let title = device.item?.title { Text(title) }
                            Button("Follow along") { choose(device) }
                        }
                    }
                }
            }
            .navigationTitle("Beacon")
            .toolbar { Button("Close") { dismiss() } }
        }
        .task(id: revision) { await refresh(revision) }
        .onChange(of: phase) { _, value in
            if value != .active { lens = nil; devices = []; reveal = nil; guide = nil; status = "Updates paused" }
            revision = UUID()
        }
    }

    private func choose(_ device: BeaconDevice?) {
        selected = device
        guideInitialized = false
        lens = nil
        mode = 0
        guide = nil
        focus = nil
        reveal = nil
        hidden = []
        revision = UUID()
    }

    @ViewBuilder private func content(_ view: BeaconLens) -> some View {
        Section("Lens") {
            Text(view.source)
            Text(view.mode == "everything" ? "Unrestricted" : view.mode == "up_to_progress" ? "Balanced" : "Strict")
            if mode == 0, let scene = view.scene {
                Text(scene.name).font(.headline)
                if let performer = scene.performer { Text(performer) }
                Text("Speaking · " + (scene.speaker ?? "Not identified"))
                if let family = scene.connections.first(where: { $0.kind == "Family" }) {
                    Text("Family · " + family.name)
                }
                Text(scene.line)
                if let earlier = scene.earlier.first { Text("Earlier · " + earlier.line).font(.footnote) }
            } else if mode == 0, let cast = view.cast, !cast.isEmpty { Text(cast.joined(separator: ", ")) }
            if let guides = view.guides, !guides.isEmpty {
                Menu("Guides") {
                    ForEach(guides.filter { item in guides.first { $0.collection == item.collection }?.target == item.target }, id: \.collection) { item in
                        Button(item.name) { guide = item.collection }
                    }
                }
                ForEach(guides.filter { $0.collection == guide }, id: \.target) { item in
                    Text(item.name).font(.headline)
                    Text("Personal connection")
                    Text(item.title)
                    Text(item.note)
                    if let binding { BeaconLookup(api: api, owner: binding, target: item.target) }
                }
                if guide != nil { Button("Back to live") { guide = nil; mode = 0; focus = nil; reveal = nil } }
            }
            Picker("Explore", selection: $mode) {
                ForEach(modes.indices, id: \.self) { index in Text(modes[index]).tag(index) }
            }.onChange(of: mode) { _, _ in focus = nil }
            if mode != 0 && guide == nil {
                Button("Back to live") { mode = 0; focus = nil; reveal = nil; revision = UUID() }
            }
        }
        if mode == 3 {
            ForEach(["Personal", "Shared", "Library", "World"], id: \.self) { category in
                Toggle(category, isOn: Binding(get: { !hidden.contains(category) }, set: { visible in
                    if visible { hidden.remove(category) } else { hidden.insert(category) }
                }))
                if !hidden.contains(category) {
                    let marks = (view.marks ?? []).filter { $0.category == category }
                    ForEach(marks.indices, id: \.self) { index in Text(marks[index].label) }
                }
            }
        } else {
            let links = view.links.filter { focus == nil ? $0.forward : $0.from == focus }
            if mode == 2, let article = links.first?.article, focus != nil {
                if !article.aliases.isEmpty { Text(article.aliases) }
                Text(article.introduction)
                Text(article.reference).font(.footnote)
            }
            if links.isEmpty && (mode != 0 || view.scene == nil) { Text("No confirmed connections here.") }
            if focus != nil { Button("All connections") { focus = nil } }
            ForEach(links.prefix(mode == 0 ? 3 : links.count), id: \.id) { link in
                if mode == 2 {
                    if focus == nil { Button(link.name) { focus = link.from } }
                    Button(link.text) { focus = link.to }
                }
                else { Text(link.text) }
                if mode == 1 { Text(link.reference).font(.footnote) }
            }
            if let reveal {
                if let link = view.detail, link.id == reveal { Text(link.text) }
                Button("Hide detail") { self.reveal = nil; revision = UUID() }
            } else {
                ForEach(view.hidden.indices, id: \.self) { index in
                    Button("Reveal this detail") { reveal = view.hidden[index]; revision = UUID() }
                }
            }
        }
    }

    @MainActor private func refresh(_ ticket: UUID) async {
        guard phase == .active, let owner = await api.profileBinding, ticket == revision else { return }
        if let binding, owner != binding { choose(nil); devices = []; self.binding = nil; return }
        binding = owner
        while !Task.isCancelled && ticket == revision {
            do {
                let list = try await api.beaconDevices(owner)
                guard ticket == revision, !Task.isCancelled else { return }
                devices = list
                status = list.isEmpty ? "Nothing playing" : "Now playing"
                if let previous = selected {
                    let matches = list.filter { $0.matches(previous) }
                    guard matches.count == 1, let device = matches.first else { choose(nil); return }
                    if device.positionSeconds < previous.positionSeconds { reveal = nil; lens = nil; focus = nil }
                    selected = device
                    let next = try await api.beaconLens(device, binding: owner, reveal: reveal)
                    guard ticket == revision, !Task.isCancelled else { return }
                    if lens?.mode != next.mode { reveal = nil }
                    if !guideInitialized { guide = next.initialGuide; guideInitialized = true }
                    if next.guides?.contains(where: { $0.collection == guide }) != true { guide = nil }
                    lens = next
                }
            } catch {
                guard ticket == revision, !Task.isCancelled else { return }
                lens = nil
                devices = []
                reveal = nil
                guide = nil
                status = "Updates paused. Retrying…"
                if await api.profileBinding != owner { choose(nil); binding = nil; return }
            }
            try? await Task.sleep(for: .seconds(4))
        }
    }
}

private struct BeaconPositionLookup: View {
    let api: TuvimaAPIClient
    let owner: ProfileBinding
    let title: BeaconTitle
    private struct Choice: Equatable { let kind: String; let number: Int? }
    @State private var choice: Choice?
    @State private var number = ""
    @State private var lens: BeaconLens?
    @State private var unavailable = false

    private var kinds: [String] {
        switch title.kind {
        case "book": ["chapter", "page"]
        case "comic": ["page"]
        case "audiobook": ["chapter"]
        case "episode": ["episode"]
        default: []
        }
    }

    private func use(_ next: Choice?) {
        guard next != choice else { return }
        lens = nil
        unavailable = false
        choice = next
    }

    var body: some View {
        VStack(alignment: .leading) {
            Button("Use last confirmed device position") { use(Choice(kind: "confirmed", number: nil)) }
            if !kinds.isEmpty {
                TextField("Number in this copy", text: $number).keyboardType(.numberPad)
                ForEach(kinds, id: \.self) { kind in
                    Button("Look up \(kind)") { use(Choice(kind: kind, number: Int(number))) }
                        .disabled(!(1...100000).contains(Int(number) ?? 0))
                }
            }
            if choice == nil {
                if !title.cast.isEmpty { Text(title.cast.joined(separator: ", ")) }
                Text(title.whosHere.characters.map(\.name).joined(separator: ", "))
            } else {
                Button("Back to title") { use(nil) }
                if unavailable { Text("No confirmed position for this copy.") }
                if let lens, let point = lens.position {
                    if let device = point.device, let recorded = point.recorded {
                        Text(device)
                        if let date = Self.date(recorded) { Text(date, style: .relative) }
                    } else { Text("Manual lookup") }
                    if let n = point.number { Text("\(point.kind) \(n)") }
                    else if let seconds = point.seconds { Text("\(seconds.formatted()) s") }
                    Text("Saved progress unchanged")
                    let links = lens.links.filter(\.forward)
                    if links.isEmpty { Text("No confirmed connections here.") }
                    ForEach(links.prefix(8), id: \.id) { link in Text(link.text) }
                    ForEach((lens.marks ?? []).indices, id: \.self) { index in
                        if let marks = lens.marks { Text(marks[index].label) }
                    }
                }
            }
        }.task(id: choice) {
            guard let selected = choice else { return }
            while !Task.isCancelled && selected == choice {
                do {
                    let next = try await api.beaconLookup(title.workId, binding: owner,
                        kind: selected.kind, number: selected.number)
                    guard !Task.isCancelled, selected == choice else { return }
                    lens = next
                    unavailable = false
                } catch {
                    guard !Task.isCancelled, selected == choice else { return }
                    lens = nil
                    unavailable = true
                }
                try? await Task.sleep(for: .seconds(8))
            }
        }
    }

    private static func date(_ raw: String) -> Date? {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter.date(from: raw) ?? ISO8601DateFormatter().date(from: raw)
    }
}

struct BeaconNowPlaying: View {
    let api: TuvimaAPIClient
    @Environment(\.scenePhase) private var phase
    @State private var showing = false
    @State private var available = false

    var body: some View {
        VStack {
            if available {
                Button("Now playing · Follow along in Beacon") { showing = true }
                    .buttonStyle(.bordered)
            }
        }
        .padding(.horizontal)
        .sheet(isPresented: $showing) { BeaconView(api: api) }
        .task(id: phase) {
            guard phase == .active else { available = false; return }
            while !Task.isCancelled {
                if !showing, let owner = await api.profileBinding {
                    let devices = try? await api.beaconDevices(owner)
                    if Task.isCancelled { return }
                    available = devices?.isEmpty == false
                }
                try? await Task.sleep(for: .seconds(15))
            }
        }
    }
}

private struct BeaconLookup: View {
    let api: TuvimaAPIClient
    let owner: ProfileBinding
    let target: UUID?
    @State private var query = ""
    @State private var hits: [TuvimaCore.SearchResult] = []
    @State private var work: UUID?
    @State private var context: BeaconTitle?
    @State private var unavailable = false

    var body: some View {
        Section {
            if let target {
                if work == nil { Button("Explore title") { work = target } }
            } else {
                TextField("Find a title", text: $query)
                    .onChange(of: query) { _, _ in work = nil }
                if work == nil {
                    ForEach(hits) { hit in Button(hit.title) { work = hit.id } }
                }
            }
            if work != nil { Button("Back") { work = nil } }
            if unavailable { Text("Title unavailable") }
            if let context, context.workId == work {
                Text(context.title + " · No live timing")
                BeaconPositionLookup(api: api, owner: owner, title: context).id(context.workId)
            }
        }
        .task(id: query) {
            hits = []
            unavailable = false
            guard query.count >= 2, await api.profileBinding == owner else { return }
            do {
                try await Task.sleep(for: .milliseconds(350))
                let result = try await api.search(query: query)
                guard !Task.isCancelled, await api.profileBinding == owner else { return }
                var seen = Set<UUID>()
                let all = [result.topResult].compactMap { $0 } + result.sections.flatMap(\.results)
                hits = Array(all.filter { ["work", "movie", "tv-show", "album", "audiobook", "comic", "book"].contains($0.entityType.lowercased()) && seen.insert($0.id).inserted }.prefix(10))
            } catch { if !Task.isCancelled { unavailable = true } }
        }
        .task(id: work) {
            context = nil
            unavailable = false
            guard let work else { return }
            do {
                let title = try await api.beaconTitle(work, binding: owner)
                if !Task.isCancelled { context = title }
            } catch { if !Task.isCancelled { unavailable = true } }
        }
    }
}
