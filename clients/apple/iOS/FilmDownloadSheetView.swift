import SwiftUI
import TuvimaCore

/// The film page's Download sheet (spec mobile-versions-of-films section 6): where the film's mobile copy stands in the Dashboard's own
/// words ("Ready to download · 0.7 GB", "Queued for tonight"), what the copy holds, and a Download button. There is no quality choice.
/// Only when a film has more than one version (Mobile and High) are they listed, each with its size, and one is chosen.
struct FilmDownloadSheetView: View {
    @EnvironmentObject private var environment: AppEnvironment
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var manager: OfflineDownloadManager
    let item: DownloadItem
    let workID: UUID
    @State private var film: FilmVersions?
    @State private var loading = true
    /// A plain line when the film's copies could not be read; Download stays usable.
    @State private var note: String?
    /// The version chosen when the film has more than one; nil asks for the one mobile size.
    @State private var chosen: String?

    private var canDownload: Bool {
        guard let held = manager.record(for: item.assetID) else { return true }
        return held.state == .failed
    }

    var body: some View {
        let sheet = FilmVersionWords.sheet(film)
        NavigationStack {
            Form {
                Section {
                    if loading {
                        ProgressView("Checking this film's copy\u{2026}")
                    } else {
                        if !sheet.stateText.isEmpty { Text(sheet.stateText) }
                        if let holds = sheet.holdsText {
                            Text(holds).font(.footnote).foregroundStyle(.secondary)
                        }
                    }
                    if let note {
                        Text(note).font(.footnote).foregroundStyle(.secondary)
                    }
                }
                if !sheet.versions.isEmpty {
                    Section {
                        Picker("Version", selection: $chosen) {
                            ForEach(sheet.versions) { row in
                                Text("\(row.name) \u{00B7} \(row.detail)").tag(Optional(row.label))
                            }
                        }
                        .pickerStyle(.inline)
                        .labelsHidden()
                    }
                }
                Section {} footer: {
                    Text("Copies use your storage limit. They expire after a while and can be downloaded again.")
                }
            }
            .navigationTitle("Download")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Download") {
                        manager.requestDownload(item.request(profileKey: FilmVersionWords.profileKey(for: chosen)))
                        dismiss()
                    }
                    .disabled(!canDownload)
                }
            }
        }
        .presentationDetents([.medium])
        .task { await load() }
    }

    private func load() async {
        guard let api = environment.api else {
            loading = false
            note = "This device is not connected to a server."
            return
        }
        do {
            film = try await api.filmVersions(workID: workID)
        } catch {
            if isCancellation(error) { return }
            note = listErrorMessage(error)
        }
        loading = false
    }
}
