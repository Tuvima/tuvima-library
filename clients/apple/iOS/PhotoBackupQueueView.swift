import SwiftUI
import TuvimaCore

/// Both the settings summary and queue count assets, including all their companion files.
struct PhotoBackupSummary: View {
    @ObservedObject var backup: PhotoBackupController

    var body: some View {
        VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
            let fraction = Double(backup.filed) / Double(max(backup.total, 1))
            ProgressView(value: fraction) {
                Text("\(backup.filed) of \(backup.total) verified")
            } currentValueLabel: {
                Text(fraction, format: .percent)
            }
            .tint(TuvimaTokens.accentPrimary)
            VStack(alignment: .leading, spacing: TuvimaTokens.space1) {
                Text("\(backup.pending) pending · \(backup.issues.count) need attention · \(backup.skipped) skipped")
                if let verified = backup.journal?.verifiedAt {
                    Text("Last verified \(verified.formatted(date: .abbreviated, time: .shortened))")
                }
            }
            .font(.footnote)
            .foregroundStyle(TuvimaTokens.textSecondaryColor)
            if let progress = backup.progress {
                ProgressView("Current file", value: progress)
            }
        }
    }
}

struct PhotoBackupQueueView: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var backup: PhotoBackupController
    let binding: PhotoBackupBinding

    private var authorized: Bool {
        backup.journal?.binding == binding && !backup.needsConfirmation && PhotoBackupLibrary.canRead
    }

    var body: some View {
        List {
            if authorized {
                Section {
                    PhotoBackupSummary(backup: backup)
                    Text(backup.status)
                }
                Section {
                    ForEach(backup.issues) { issue in
                        Label {
                            VStack(alignment: .leading, spacing: TuvimaTokens.space1) {
                                Text(issue.name).lineLimit(2)
                                Text(issue.problem)
                                    .font(.footnote)
                                    .foregroundStyle(TuvimaTokens.textSecondaryColor)
                            }
                        } icon: {
                            Image(systemName: "photo.on.rectangle")
                                .foregroundStyle(TuvimaTokens.accentPrimary)
                        }
                        .frame(minHeight: TuvimaTokens.tapTarget)
                        .accessibilityElement(children: .combine)
                        .focusable(!backup.running)
                        .onKeyPress(.delete) {
                            guard !backup.running else { return .ignored }
                            backup.dismiss(issue)
                            return .handled
                        }
                        .swipeActions(edge: .trailing, allowsFullSwipe: true) {
                            if !backup.running {
                                Button("Skip", systemImage: "forward.end") { backup.dismiss(issue) }
                                    .tint(TuvimaTokens.accentPrimary)
                            }
                        }
                    }
                    if backup.issues.isEmpty && !backup.running {
                        Text("No files waiting for retry.")
                    }
                } header: {
                    if !backup.issues.isEmpty && !backup.running {
                        Text("Swipe left to skip an item")
                    }
                } footer: {
                    Text("Skipped items stay on your phone and remain unverified until restored and backed up.")
                }
                Section {
                    PhotoBackupHistoryLink(backup: backup, binding: binding)
                }
            }
        }
        .scrollContentBackground(.hidden)
        .background(TuvimaTokens.bgRoot)
        .navigationTitle("Backup queue")
        .navigationBarTitleDisplayMode(.inline)
        .onChange(of: authorized, initial: true) { _, allowed in
            if !allowed { dismiss() }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            if authorized && (backup.skipped > 0 || !backup.issues.isEmpty) {
                actions
            }
        }
    }

    private var actions: some View {
        VStack(spacing: TuvimaTokens.space2) {
            if backup.skipped > 0 {
                HStack(spacing: TuvimaTokens.space3) {
                    Text("\(backup.skipped) skipped").font(.footnote)
                    Spacer()
                    Button("Undo") { backup.restore(all: false) }
                        .frame(minHeight: TuvimaTokens.tapTarget)
                    if backup.skipped > 1 {
                        Button("Restore all") { backup.restore(all: true) }
                            .frame(minHeight: TuvimaTokens.tapTarget)
                    }
                }
            }
            if !backup.issues.isEmpty {
                if !backup.running && !backup.canRetry {
                    Text("Retries wait until backup can resume.").font(.footnote)
                }
                Button {
                    backup.requestScan(now: true)
                } label: {
                    Text("Retry all (\(backup.issues.count))")
                        .frame(maxWidth: .infinity, minHeight: TuvimaTokens.controlHeight)
                }
                .buttonStyle(.borderedProminent)
                .tint(TuvimaTokens.accentPrimary)
                .disabled(!backup.canRetry)
            }
        }
        .disabled(backup.running)
        .padding(.horizontal, TuvimaTokens.pageMarginCompact)
        .padding(.vertical, TuvimaTokens.space2)
        .background(TuvimaTokens.bgSurfaceRaised)
    }
}

struct PhotoBackupHistoryLink: View {
    @ObservedObject var backup: PhotoBackupController
    let binding: PhotoBackupBinding

    var body: some View {
        NavigationLink {
            List {
                if backup.journal?.binding == binding, !backup.needsConfirmation, PhotoBackupLibrary.canRead {
                    let events = backup.journal?.history ?? []
                    if events.isEmpty { Text("No backup activity yet.") }
                    ForEach(events) { event in
                        VStack(alignment: .leading, spacing: TuvimaTokens.space1) {
                            Text(event.summary)
                            Text(event.date.formatted(date: .abbreviated, time: .shortened))
                                .font(.footnote)
                                .foregroundStyle(TuvimaTokens.textSecondaryColor)
                        }
                    }
                }
            }
            .scrollContentBackground(.hidden)
            .background(TuvimaTokens.bgRoot)
            .navigationTitle("Backup history")
            .navigationBarTitleDisplayMode(.inline)
        } label: {
            Label("Backup history", systemImage: "clock")
                .frame(minHeight: TuvimaTokens.tapTarget)
        }
    }
}
