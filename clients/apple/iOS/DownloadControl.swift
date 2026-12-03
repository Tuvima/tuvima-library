import SwiftUI
import TuvimaCore

/// The title a download control acts on. The artwork path and title are kept with the download so the Downloads
/// list can show it without a connection.
struct DownloadItem {
    let assetID: UUID
    let title: String
    let subtitle: String?
    let artworkPath: String?
    let entityType: String
    /// The show's id when the item is a show, so Downloads can offer "Download next episodes".
    let showID: UUID?
    /// The film's work id when the item is a film, which opens its Download sheet (state, size and what the copy holds).
    var workID: UUID? = nil

    func request(profileKey: String) -> DownloadRequest {
        DownloadRequest(
            assetID: assetID,
            title: title,
            subtitle: subtitle,
            artworkPath: artworkPath,
            entityType: entityType,
            showID: showID,
            profileKey: profileKey
        )
    }
}

/// Starts an offline download (there is no quality choice: video is the one mobile size) and shows where the download is. A film
/// opens its Download sheet first. Books, comics and photos are not offered: the control draws nothing for them.
struct DownloadControl: View {
    @EnvironmentObject private var environment: AppEnvironment
    let item: DownloadItem
    var compact = false

    var body: some View {
        DownloadControlBody(manager: environment.downloads, item: item, compact: compact)
    }
}

private struct DownloadControlBody: View {
    @ObservedObject var manager: OfflineDownloadManager
    let item: DownloadItem
    let compact: Bool
    @State private var showingFilmSheet = false

    var body: some View {
        let kind = OfflineLogic.downloadKind(forEntityType: item.entityType)
        if let held = manager.record(for: item.assetID) {
            status(held)
        } else if kind != .excluded {
            Button {
                if FilmVersionWords.isFilmEntity(item.entityType), item.workID != nil {
                    showingFilmSheet = true
                } else {
                    manager.requestDownload(item.request(profileKey: OfflineLogic.profileKey(for: kind)))
                }
            } label: {
                if compact {
                    Image(systemName: "arrow.down.circle")
                } else {
                    Label("Download", systemImage: "arrow.down.circle")
                }
            }
            .accessibilityLabel("Download \(item.title)")
            .sheet(isPresented: $showingFilmSheet) {
                if let workID = item.workID {
                    FilmDownloadSheetView(manager: manager, item: item, workID: workID)
                }
            }
        }
    }

    @ViewBuilder
    private func status(_ held: DownloadRecord) -> some View {
        switch held.state {
        case .complete:
            if compact {
                Image(systemName: "checkmark.circle.fill").accessibilityLabel("Downloaded")
            } else {
                Label("Downloaded", systemImage: "checkmark.circle.fill")
            }
        case .failed:
            if compact {
                Image(systemName: "exclamationmark.circle").accessibilityLabel("Download failed")
            } else {
                Label("Download failed. See Downloads.", systemImage: "exclamationmark.circle")
                    .font(.caption)
            }
        case .paused:
            if compact {
                Image(systemName: "pause.circle").accessibilityLabel("Download paused")
            } else {
                Label("Paused. See Downloads.", systemImage: "pause.circle").font(.caption)
            }
        case .queued, .preparing, .downloading:
            if compact {
                Image(systemName: "arrow.down.circle.dotted").accessibilityLabel("Downloading")
            } else {
                VStack(alignment: .leading, spacing: 4) {
                    Label("Downloading", systemImage: "arrow.down.circle.dotted").font(.caption)
                    if let fraction = OfflineLogic.fraction(done: manager.displayBytes(for: held), total: held.totalBytes) {
                        ProgressView(value: fraction).frame(maxWidth: 120)
                    }
                }
            }
        }
    }
}

/// Shows the manager's one-off messages (the storage limit, already downloaded, next episodes) as an alert.
struct DownloadNoticeModifier: ViewModifier {
    @ObservedObject var manager: OfflineDownloadManager
    /// False while another screen covers this one and shows the notice itself.
    var isActive = true

    func body(content: Content) -> some View {
        content.alert(
            "Downloads",
            isPresented: Binding(
                get: { isActive && manager.notice != nil },
                set: { shown in if !shown && isActive { manager.dismissNotice() } }
            )
        ) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(manager.notice ?? "")
        }
    }
}
