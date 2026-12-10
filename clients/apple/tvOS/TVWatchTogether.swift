import SwiftUI
import TuvimaCore

// Watch Together on the Apple TV (spec watch-together-v5, WP6): an invitation card while the person is browsing, and a line over the
// player while the room plays in step. The room, the polling and the staying in step are `TuvimaCore` (`WatchTogetherRoom`,
// `WatchTogetherDriver`); this file is only the screens. Dark only, the television's sizes (text of 24 or more), no toasts. No chat
// here (see `TVPlayerController+Chat.swift`).

/// Looks for invitations about every two seconds while the person is browsing and no room is joined (the app has no live channel).
/// An invitation covers the screen with Join and Not now, so the remote has only those to press; the Menu button is Not now. A join
/// that was refused, or a room that ended, is said in an alert with Close.
struct TVTogetherHost: View {
    @ObservedObject var room: WatchTogetherRoom
    @EnvironmentObject private var model: TVAppModel
    @Environment(\.scenePhase) private var scenePhase
    @State private var titles: [UUID: String] = [:]
    @State private var joining = false

    var body: some View {
        Color.clear
            .frame(width: 1, height: 1)
            .accessibilityHidden(true)
            .task(id: scenePhase) { await poll() }
            .task(id: room.state.invites.first?.sessionID) { await loadTitle() }
            .fullScreenCover(isPresented: invitationShown) { card }
            .alert(WatchTogetherWording.watchTogether, isPresented: noteShown) {
                Button(WatchTogetherWording.close) { room.clearNotice() }
            } message: {
                Text(room.state.notice ?? "")
            }
    }

    private var invitationShown: Binding<Bool> {
        Binding(
            get: { room.state.invites.first != nil && !room.state.inSession },
            set: { shown in
                // The Menu button closed the card: that is "Not now".
                if !shown, !joining, let invite = room.state.invites.first { Task { await room.decline(invite) } }
            }
        )
    }

    private var noteShown: Binding<Bool> {
        Binding(
            get: { room.state.notice != nil && room.state.invites.isEmpty && !room.state.inSession },
            set: { shown in if !shown { room.clearNotice() } }
        )
    }

    @ViewBuilder
    private var card: some View {
        ZStack {
            TuvimaTokens.bgRoot.ignoresSafeArea()
            if let invite = room.state.invites.first {
                TVTogetherCard(
                    invite: invite,
                    title: titles[invite.sessionID],
                    problem: room.state.notice,
                    joining: joining,
                    onJoin: { join(invite) },
                    onNotNow: { Task { await room.decline(invite) } }
                )
            }
        }
    }

    private func poll() async {
        guard scenePhase == .active else { return }
        while !Task.isCancelled {
            if !room.state.inSession { await room.refreshInvites() }
            try? await Task.sleep(for: .milliseconds(WatchTogetherDriver.pollEveryMs))
        }
    }

    private func loadTitle() async {
        guard let invite = room.state.invites.first, titles[invite.sessionID] == nil else { return }
        if let name = await model.togetherTitle(workID: invite.workID) { titles[invite.sessionID] = name }
    }

    private func join(_ invite: WatchTogetherInvite) {
        guard !joining else { return }
        joining = true
        Task {
            await model.joinTogether(invite)
            joining = false
        }
    }
}

/// "Maya invited you to watch together", the title, and Join / Not now (Join has focus). A refusal on Join is said here in place.
struct TVTogetherCard: View {
    let invite: WatchTogetherInvite
    let title: String?
    let problem: String?
    let joining: Bool
    let onJoin: () -> Void
    let onNotNow: () -> Void
    @FocusState private var focused: Choice?

    private enum Choice: Hashable { case join, notNow }

    private var titleLine: String {
        let named = title?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return named.isEmpty ? WatchTogetherWording.fallbackTitle : named
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 32) {
            Text(WatchTogetherWording.inviteLine(invite.hostDisplayName))
                .font(.system(size: 56, weight: .bold))
                .accessibilityAddTraits(.isHeader)
            Text(titleLine).font(.system(size: 38)).foregroundStyle(TuvimaTokens.textSecondaryColor)
            if let problem {
                Text(problem).font(.system(size: 32)).foregroundStyle(TuvimaTokens.accentCollection)
            }
            HStack(spacing: 24) {
                Button(WatchTogetherWording.join) { onJoin() }
                    .focused($focused, equals: .join)
                    .disabled(joining)
                Button(WatchTogetherWording.notNow) { onNotNow() }
                    .focused($focused, equals: .notNow)
                    .disabled(joining)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .padding(96)
        .focusSection()
        .onAppear { focused = .join }
    }
}

/// Over the player while in a room: "Together · Maya, Jordan" at the top right, and under it who just paused or jumped, "Catching up",
/// the plain note for a connection that cannot keep up, and a line about a room that ended. It is the contract's smallest size or more.
struct TVTogetherStrip: View {
    let strip: WatchTogetherStrip

    var body: some View {
        VStack(alignment: .trailing, spacing: 12) {
            if strip.inRoom {
                Text(strip.members.isEmpty ? WatchTogetherWording.together : "\(WatchTogetherWording.together) · \(strip.membersLine)")
                    .font(.system(size: 28, weight: .semibold))
                    .foregroundStyle(TVPlayerColors.accent)
                    .lineLimit(1)
            }
            ForEach(strip.notes, id: \.self) { note in line(note) }
            if let notice = strip.notice { line(notice) }
        }
        .padding(.trailing, 96)
        .padding(.top, 72)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topTrailing)
    }

    private func line(_ text: String) -> some View {
        Text(text)
            .font(.system(size: 26))
            .foregroundStyle(TVPlayerColors.text)
            .multilineTextAlignment(.trailing)
            .frame(maxWidth: 760, alignment: .trailing)
            .padding(.horizontal, 20)
            .padding(.vertical, 10)
            .background(TVPlayerColors.shell.opacity(0.85), in: RoundedRectangle(cornerRadius: 12))
    }
}

/// The latest few lines of the room's chat over the picture, read only (spec watch-together-v5, WP10): at the left, away from the strip at the
/// top right and the controls at the bottom, at the television's smallest text size. It appears once chat has been joined.
struct TVChatStrip: View {
    let lines: [String]

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(Array(lines.enumerated()), id: \.offset) { _, line in
                Text(line)
                    .font(.system(size: 26))
                    .foregroundStyle(TVPlayerColors.text)
                    .lineLimit(2)
                    .frame(maxWidth: 700, alignment: .leading)
                    .padding(.horizontal, 20)
                    .padding(.vertical, 10)
                    .background(TVPlayerColors.shell.opacity(0.85), in: RoundedRectangle(cornerRadius: 12))
            }
        }
        .padding(.leading, 96)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .allowsHitTesting(false)
    }
}
