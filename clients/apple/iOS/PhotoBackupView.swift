import Photos
import SwiftUI
import TuvimaCore

struct PhotoBackupButton: View {
    @State private var showing = false

    var body: some View {
        Button { showing = true } label: {
            Label("Photo backup", systemImage: "icloud.and.arrow.up")
                .frame(minHeight: TuvimaTokens.tapTarget)
        }
        .sheet(isPresented: $showing) { PhotoBackupView() }
    }
}

private struct PhotoBackupView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    @Environment(\.openURL) private var openURL
    @ObservedObject private var backup = PhotoBackupController.shared

    @State private var remote: PhotoBackupState?
    @State private var browsing: UUID?
    @State private var owner: UUID?
    @State private var options = PhotoBackupOptions()
    @State private var editing = false
    @State private var working = false
    @State private var problem: String?
    @State private var permission = PHPhotoLibrary.authorizationStatus(for: .readWrite)
    @State private var albums: [BackupAlbum] = []
    @State private var preview: Int?
    @State private var refreshCount = 0

    private struct PreviewRequest: Equatable {
        let owner: UUID?
        let options: PhotoBackupOptions
        let refresh: Int
    }
    @State private var confirming = false
    @State private var turningOff = false
    @State private var askingPin = false
    @State private var pin = ""

    private var destination: PhotoBackupState.Profile? { remote?.profile(owner) }
    private var previous: String? {
        guard let value = backup.journal else { return nil }
        return remote?.profile(value.binding.owner)?.displayName ?? "Previous profile"
    }

    var body: some View {
        NavigationStack {
            Form {
                if let problem {
                    Section {
                        Text(problem)
                        Button("Reload") { Task { await refresh() } }
                    }
                }
                if let remote {
                    if editing { setup(remote) } else { summary(remote) }
                } else if problem == nil { ProgressView("Checking access…") }
            }
            .disabled(working)
            .safeAreaInset(edge: .bottom) {
                if remote == nil, backup.journal?.paused == false {
                    Button("Pause backup on this phone") { backup.pause() }
                        .frame(minHeight: TuvimaTokens.tapTarget)
                }
            }
            .scrollContentBackground(.hidden)
            .background(TuvimaTokens.bgRoot)
            .navigationTitle("Photo backup")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
            .task { await refresh() }
            .task(id: PreviewRequest(owner: editing ? owner : nil, options: options, refresh: refreshCount)) {
                await countSelection()
            }
            .onChange(of: backup.needsConfirmation) { _, changed in
                if changed && !working { Task { await refresh() } }
            }
            .onChange(of: phase) { _, phase in
                guard phase == .active, !working else { return }
                Task { await refresh(preserve: true) }
            }
            .confirmationDialog("Back up to \(destination?.displayName ?? "this profile")?",
                                isPresented: $confirming, titleVisibility: .visible) {
                Button("Enable backup") {
                    let current = backup.journal?.binding
                    let sameOwner = current != nil && current?.owner == owner && owner == browsing
                        && current?.revision == remote?.revision && current?.device == remote?.deviceId
                    if destination?.requiresPin == true && !sameOwner { askingPin = true }
                    else { start(nil) }
                }
                Button("Cancel", role: .cancel) {}
            } message: {
                Text("Only this profile receives the selected originals. Changing the browsing profile won’t move them. Previous backups stay with their owner.")
            }
            .confirmationDialog("Turn off backup on this phone?", isPresented: $turningOff, titleVisibility: .visible) {
                Button("Turn off backup", role: .destructive) {
                    backup.turnOff()
                    dismiss()
                }
                Button("Cancel", role: .cancel) {}
            } message: {
                Text("This removes the local queue. Your originals, server copies and device assignment stay in place.")
            }
            .profilePIN(isPresented: $askingPin, pin: $pin, name: destination?.displayName,
                        action: "Confirm", submit: { start($0) })
        }
    }

    @ViewBuilder
    private func summary(_ state: PhotoBackupState) -> some View {
        if let journal = backup.journal {
            Section {
                LabeledContent("Back up to", value: state.profile(journal.binding.owner)?.displayName ?? "Unavailable")
                LabeledContent("Status", value: backup.status)
                if journal.binding.owner == browsing {
                    if let checked = journal.checked {
                        LabeledContent("Last check", value: checked.formatted(date: .abbreviated, time: .shortened))
                    }
                    if backup.total > 0 {
                        LabeledContent("Verified items", value: "\(backup.filed) of \(backup.total) items")
                        LabeledContent("Verified files", value: String(backup.files))
                        LabeledContent("Pending", value: String(backup.total - backup.filed))
                        ProgressView(value: Double(backup.filed), total: Double(backup.total))
                            .accessibilityLabel("Items backed up")
                        if let progress = backup.progress {
                            ProgressView("Current file", value: progress)
                        }
                    }
                } else {
                    Text("Switch to the backup profile to see progress and individual items.").font(.footnote)
                }
            } footer: {
                Text("iOS chooses when background work runs. Open Library to check sooner. Your originals stay in Photos.")
            }
            if journal.binding.owner == browsing {
                Section("Selection") {
                    let settings = journal.options
                    LabeledContent("Source", value: settings.albumIds.isEmpty ? "Camera roll" : "\(settings.albumIds.count) albums")
                    if let cutoff = settings.cutoff {
                        LabeledContent("Created since", value: cutoff.formatted(date: .abbreviated, time: .shortened))
                    } else {
                        Text("Existing and new")
                    }
                    Text(settings.videos ? "Photos and videos" : "Photos only")
                    Text(settings.wifiOnly ? "Wi-Fi only" : "Wi-Fi and mobile data")
                    if settings.chargingOnly { Text("Only while charging") }
                }
                if !PhotoBackupLibrary.canRead || permission == .limited { access }
            }
            Section {
                if journal.paused {
                    Button("Resume") {
                        do { try backup.resume() } catch { problem = PhotoBackupController.message(error) }
                    }.disabled(journal.binding.owner != browsing)
                } else {
                    Button("Pause") { backup.pause() }
                    Button("Back up now") { backup.requestScan(now: true) }
                        .disabled(backup.running || journal.binding.owner != browsing)
                }
                if journal.binding.owner == browsing {
                    Button("Change backup settings") {
                        backup.pause()
                        editing = true
                        refreshCount += 1
                    }
                    Button("Turn off backup", role: .destructive) { turningOff = true }
                } else {
                    // An adult may need to reassign a phone backing up a restricted profile.
                    // Start fresh instead of exposing the previous person's albums or queue.
                    Button("Set up a destination") {
                        backup.pause()
                        owner = nil
                        options = state.initialOptions(previous: journal.binding, now: Date())
                        editing = true
                    }
                }
            } footer: {
                Text("Changing settings pauses the current backup until you confirm or resume it.")
            }
            if journal.binding.owner == browsing, !backup.issues.isEmpty {
                Section("Needs attention") {
                    ForEach(backup.issues) { issue in
                        VStack(alignment: .leading, spacing: TuvimaTokens.space1) {
                            Text(issue.name)
                            Text(issue.problem).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
                            Button("Retry") { backup.requestScan(now: true, only: issue.id) }
                                .disabled(backup.running || journal.paused)
                                .frame(minHeight: TuvimaTokens.tapTarget)
                        }
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func setup(_ state: PhotoBackupState) -> some View {
        Section {
            if let previous { LabeledContent("Previous destination", value: previous) }
            if state.profiles.isEmpty {
                Text("No eligible profile. Ask an administrator to check View access and the managed photo folder.")
            } else if let sole = state.profile(state.defaultProfileId), state.profileId == nil {
                LabeledContent("Back up to", value: sole.displayName)
            } else {
                Picker("Back up to", selection: $owner) {
                    Text("Choose profile").tag(nil as UUID?)
                    ForEach(state.profiles) { profile in
                        Label(profile.displayName, systemImage: profile.requiresPin ? "lock" : "person")
                            .tag(Optional(profile.id))
                    }
                }
                .onChange(of: owner) { _, next in
                    if let previous = backup.journal?.binding.owner ?? state.profileId, next != previous {
                        options = PhotoBackupOptions()
                        options.cutoff = Date()
                    }
                }
            }
        } header: {
            Text("Private destination")
        } footer: {
            Text("This choice stays fixed when you switch profiles. Protected profiles require their PIN.")
        }
        if destination != nil {
            access
            if PhotoBackupLibrary.canRead {
                selection
                Section {
                    if let preview { LabeledContent("Selected", value: "\(preview) items") }
                    else { ProgressView("Counting items…") }
                    Button { confirming = true } label: {
                        Text("Back up to \(destination?.displayName ?? "this profile")")
                            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
                    }
                    .buttonStyle(.borderedProminent)
                    .tint(TuvimaTokens.accentPrimary)
                    .disabled(preview == nil)
                } footer: {
                    Text("Original quality. Live Photos and RAW pairs can contain multiple files. Large backups use device storage and network data. Some edit sidecars cannot be filed.")
                }
            }
        }
    }

    private var access: some View {
        Section("Photos access") {
            switch permission {
            case .notDetermined:
                Text("Allow Library to find originals. Nothing uploads until you confirm backup.")
                Button("Choose Photos access") {
                    Task {
                        working = true
                        permission = await PHPhotoLibrary.requestAuthorization(for: .readWrite)
                        refreshCount += 1
                        working = false
                    }
                }
            case .authorized: Text("Full access")
            default:
                Text(permission == .limited ? "Limited to selected items. New photos may be missing." : "Photos access is off.")
                Button("Open Settings") {
                    if let settings = URL(string: UIApplication.openSettingsURLString) { openURL(settings) }
                }
            }
        }
    }

    @ViewBuilder private var selection: some View {
        Section("Originals") {
            Picker("Include", selection: Binding(
                get: { options.cutoff != nil },
                set: { options.cutoff = $0 ? Date() : nil }
            )) {
                Text("Existing and new").tag(false)
                Text("New only").tag(true)
            }
            if let cutoff = options.cutoff {
                LabeledContent("Created since", value: cutoff.formatted(date: .abbreviated, time: .shortened))
            }
            Toggle("Include videos", isOn: $options.videos)
            if albums.isEmpty && options.albumIds.isEmpty { Text("Camera roll") }
            else {
                NavigationLink {
                    List {
                        Button("Use entire camera roll") { options.albumIds = [] }
                        if options.albumIds.isEmpty {
                            Text("With no albums selected, all accessible camera roll items are included.")
                                .font(.footnote)
                        }
                        ForEach(albums) { album in
                            Toggle(album.title, isOn: Binding(
                                get: { options.albumIds.contains(album.id) },
                                set: { selected in
                                    if selected { options.albumIds.insert(album.id) }
                                    else { options.albumIds.remove(album.id) }
                                }
                            ))
                        }
                    }
                    .navigationTitle("Albums")
                } label: {
                    LabeledContent("Source", value: options.albumIds.isEmpty ? "Camera roll" : "\(options.albumIds.count) albums")
                }
            }
        }
        Section {
            Toggle("Wi-Fi only", isOn: $options.wifiOnly)
            Toggle("Only while charging", isOn: $options.chargingOnly)
            Toggle("Download iCloud originals", isOn: $options.downloadFromCloud)
        } footer: {
            Text("iCloud downloads also follow your iOS Photos data settings and may use mobile data.")
        }
    }

    private func refresh(preserve: Bool = false) async {
        guard let api = environment.api else { problem = "Connect to your server to set up backup."; return }
        working = true
        problem = nil
        defer { working = false }
        do {
            let state = try await backup.refresh(using: api)
            browsing = await api.currentProfileID
            if !preserve || remote?.revision != state.revision || remote?.deviceId != state.deviceId {
                let local = backup.journal
                let matching = local != nil && local?.binding == state.binding(origin: api.origin)
                editing = !matching
                owner = state.suggestion?.id
                if matching, let local { options = local.options }
                else { options = state.initialOptions(previous: local?.binding, now: Date()) }
            }
            remote = state
            permission = PHPhotoLibrary.authorizationStatus(for: .readWrite)
            refreshCount += 1
        } catch {
            remote = nil
            if !isCancellation(error) { problem = PhotoBackupController.message(error) }
        }
    }

    private func countSelection() async {
        preview = nil
        guard editing, owner != nil, PhotoBackupLibrary.canRead else { return }
        let snapshot = options
        let available = await PhotoBackupLibrary.albums()
        guard !Task.isCancelled else { return }
        albums = available
        do {
            let matches = try await PhotoBackupLibrary.scan(snapshot, countOnly: true)
            if !Task.isCancelled, snapshot == options { preview = matches.count }
        } catch {
            if !isCancellation(error) { problem = PhotoBackupController.message(error) }
        }
    }

    private func start(_ entered: String?) {
        guard let remote, let owner, let api = environment.api else { return }
        working = true
        Task {
            do {
                try await backup.enable(api: api, state: remote, owner: owner, pin: entered, options: options)
                await refresh()
            } catch {
                problem = PhotoBackupController.message(error)
                working = false
            }
        }
    }
}
