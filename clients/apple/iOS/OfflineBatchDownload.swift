import SwiftUI
import TuvimaCore

@MainActor
extension OfflineDownloadManager {
    /// The files of this person that are on the device now and play: complete, not expired, not a photo.
    var heldAssetIDs: Set<UUID> {
        let now = Date()
        return Set(records.filter { $0.isComplete && !$0.isPhoto && !OfflineLogic.isExpired($0, now: now) }.map(\.assetId))
    }

    /// Queues many files (a season, an album, a playlist), stopping at the storage limit and the server's list limit,
    /// and says in words what began.
    func downloadBatch(_ children: [DetailChild], parentTitle: String?, showID: UUID?) -> String {
        let audioProfile = OfflineLogic.audioProfile(UserDefaults.standard.string(forKey: "tuvima.audioDownloadProfile"))
        func profileKey(_ child: DetailChild) -> String {
            OfflineLogic.profileKey(for: OfflineLogic.downloadKind(forEntityType: child.entityType))
        }
        let now = Date()
        let plan = OfflineBatchLogic.plan(
            children,
            held: Set(records.filter { $0.state != .failed && !OfflineLogic.isExpired($0, now: now) }.map(\.assetId)),
            committedBytes: usedBytes,
            capBytes: Self.capBytes,
            listedCount: records.count,
            estimate: { OfflineBatchLogic.estimateBytes(entityType: $0.entityType, audioProfile: audioProfile) }
        )
        let parts = children.filter { $0.entityType == "audiobook" }.map(\.assetID)
        var started: [DetailChild] = []
        var held = plan.alreadyHeld
        var stop = plan.stop
        queueing: for child in plan.toQueue {
            let name = OfflineBatchLogic.name(
                parentTitle: parentTitle,
                child: child,
                partIndex: parts.firstIndex(of: child.assetID) ?? 0,
                partCount: parts.count
            )
            let result = enqueue(DownloadRequest(
                assetID: child.assetID,
                title: name.title,
                subtitle: name.subtitle,
                artworkPath: child.artworkPath,
                entityType: child.entityType,
                showID: child.entityType == "tvEpisode" ? (child.showID ?? showID) : nil,
                profileKey: profileKey(child)
            ))
            switch result {
            case .queued: started.append(child)
            case .alreadyHeld: held += 1
            case .overCap:
                stop = .storageCap
                break queueing
            case .listFull:
                stop = .listFull
                break queueing
            case .notPaired:
                return Self.message(for: .notPaired) ?? ""
            case .notOffered:
                continue
            }
        }
        let done = BatchPlan(toQueue: started, alreadyHeld: held, total: plan.total, stop: stop)
        return OfflineBatchLogic.message(done, noun: OfflineBatchLogic.noun(children, count: started.count))
    }
}

/// The "Download all…" choice: everything the page lists, or one season or group. There is no quality choice: video is the one mobile size.
struct DownloadAllSheet: View {
    @Environment(\.dismiss) private var dismiss
    let scopes: [BatchScope]
    let start: (BatchScope) -> Void
    @State private var selected: String

    init(groups: [DetailChildGroup], start: @escaping (BatchScope) -> Void) {
        let scopes = OfflineBatchLogic.scopes(groups)
        self.scopes = scopes
        self.start = start
        _selected = State(initialValue: scopes.first?.key ?? "")
    }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Picker("What to download", selection: $selected) {
                        ForEach(scopes) { scope in Text(scope.label).tag(scope.key) }
                    }
                    .pickerStyle(.inline)
                    .labelsHidden()
                }
                Section {} footer: { Text(OfflineBatchLogic.footnote) }
            }
            .navigationTitle("Download")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Download") {
                        if let scope = scopes.first(where: { $0.key == selected }) { start(scope) }
                        dismiss()
                    }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}
