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
            if value != .active { lens = nil; devices = []; reveal = nil }
            revision = UUID()
        }
    }

    private func choose(_ device: BeaconDevice?) {
        selected = device
        lens = nil
        mode = 0
        focus = nil
        reveal = nil
        hidden = []
        revision = UUID()
    }

    @ViewBuilder private func content(_ view: BeaconLens) -> some View {
        Section("Tuvima Lens") {
            Text(view.source)
            Picker("Explore", selection: $mode) {
                ForEach(modes.indices, id: \.self) { index in Text(modes[index]).tag(index) }
            }.onChange(of: mode) { _, _ in focus = nil }
            if mode != 0 {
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
            if links.isEmpty { Text("No confirmed connections here.") }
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
                    Button("Reveal detail " + String(index + 1)) { reveal = view.hidden[index]; revision = UUID() }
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
                    lens = next
                }
            } catch {
                guard ticket == revision, !Task.isCancelled else { return }
                lens = nil
                devices = []
                reveal = nil
                status = "Session unavailable. Retrying…"
                if await api.profileBinding != owner { choose(nil); binding = nil; return }
            }
            try? await Task.sleep(for: .seconds(4))
        }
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
