import SwiftUI
import TuvimaCore
import UIKit

// Watch Together on the iPhone and iPad (spec watch-together-v5, WP6): an invitation card over the app, Join, and a small strip over
// the video while the room plays in step. The room, the polling and the staying in step are `TuvimaCore` (`WatchTogetherRoom`,
// `WatchTogetherDriver`); this file is only the screens. Dark only, the existing tokens, 44 pt controls, no toasts. Chat is in
// `WatchTogetherChatViews.swift`.

/// The invitation card and the note under it, drawn over the whole shell (as the Dashboard draws its invite banner). It asks the
/// Engine for waiting invitations about every two seconds while the app is on screen and no room is joined (the app has no live
/// channel), and Join joins the room and opens the video player, which then keeps itself in step with the room.
struct WatchTogetherInviteHost: View {
    @ObservedObject var room: WatchTogetherRoom
    @EnvironmentObject private var playback: PlaybackCoordinator
    @Environment(\.scenePhase) private var scenePhase
    @State private var joining = false
    @State private var titles: [UUID: String] = [:]

    var body: some View {
        VStack(spacing: 0) {
            if let invite = room.state.invites.first, !room.state.inSession {
                WatchTogetherInviteCard(
                    invite: invite,
                    title: titles[invite.sessionID],
                    problem: room.state.notice,
                    joining: joining,
                    onJoin: { join(invite) },
                    onNotNow: { Task { await room.decline(invite) } }
                )
            } else if !room.state.inSession, let notice = room.state.notice {
                WatchTogetherNoteCard(text: notice, onClose: { room.clearNotice() })
            }
        }
        .frame(maxWidth: .infinity, alignment: .top)
        .task(id: scenePhase) { await poll() }
        .task(id: room.state.invites.first?.sessionID) { await loadTitle() }
    }

    /// Only while this screen is showing: nothing is asked while the app is in the background.
    private func poll() async {
        guard scenePhase == .active else { return }
        while !Task.isCancelled {
            if !room.state.inSession { await room.refreshInvites() }
            try? await Task.sleep(for: .milliseconds(WatchTogetherDriver.pollEveryMs))
        }
    }

    private func loadTitle() async {
        guard let invite = room.state.invites.first, titles[invite.sessionID] == nil else { return }
        if let named = await playback.togetherTitle(workID: invite.workID) { titles[invite.sessionID] = named.title }
    }

    private func join(_ invite: WatchTogetherInvite) {
        guard !joining else { return }
        joining = true
        Task {
            await playback.joinTogether(invite)
            joining = false
        }
    }
}

/// "Maya invited you to watch together", the title, and Join / Not now. A refusal on Join ("ask a parent") is said here in place.
struct WatchTogetherInviteCard: View {
    let invite: WatchTogetherInvite
    let title: String?
    let problem: String?
    let joining: Bool
    let onJoin: () -> Void
    let onNotNow: () -> Void

    private var titleLine: String {
        let named = title?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return named.isEmpty ? WatchTogetherWording.fallbackTitle : named
    }

    var body: some View {
        let line = WatchTogetherWording.inviteLine(invite.hostDisplayName)
        VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
            Text(line).font(.headline).foregroundStyle(TuvimaTokens.textPrimary)
            Text(titleLine).font(.subheadline).foregroundStyle(TuvimaTokens.textSecondaryColor)
            if let problem {
                Text(problem).font(.footnote).foregroundStyle(TuvimaTokens.textPrimary)
            }
            HStack(spacing: TuvimaTokens.space2) {
                Button(WatchTogetherWording.join, action: onJoin)
                    .buttonStyle(.borderedProminent)
                    .tint(TuvimaTokens.accentPrimary)
                    .frame(minHeight: TuvimaTokens.controlHeight)
                    .disabled(joining)
                Button(WatchTogetherWording.notNow, action: onNotNow)
                    .buttonStyle(.bordered)
                    .frame(minHeight: TuvimaTokens.controlHeight)
                    .disabled(joining)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(TuvimaTokens.space4)
        .background(TuvimaTokens.bgSurfaceElevated, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
        .shadow(color: .black.opacity(0.4), radius: 8, y: 4)
        .frame(maxWidth: 520)
        .padding(.horizontal, TuvimaTokens.space3)
        .padding(.top, TuvimaTokens.space2)
        .accessibilityElement(children: .contain)
        .onAppear { UIAccessibility.post(notification: .announcement, argument: "\(line). \(titleLine)") }
    }
}

/// One plain sentence about a room that is over or a join that did not work, with Close (the Dashboard's ended banner).
struct WatchTogetherNoteCard: View {
    let text: String
    let onClose: () -> Void

    var body: some View {
        HStack(spacing: TuvimaTokens.space2) {
            Text(text).font(.subheadline).foregroundStyle(TuvimaTokens.textPrimary)
                .frame(maxWidth: .infinity, alignment: .leading)
            Button(WatchTogetherWording.close, action: onClose)
                .buttonStyle(.bordered)
                .frame(minWidth: TuvimaTokens.tapTarget, minHeight: TuvimaTokens.tapTarget)
        }
        .padding(.leading, TuvimaTokens.space4)
        .padding(.trailing, TuvimaTokens.space2)
        .background(TuvimaTokens.bgSurfaceElevated, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
        .shadow(color: .black.opacity(0.4), radius: 8, y: 4)
        .frame(maxWidth: 520)
        .padding(.horizontal, TuvimaTokens.space3)
        .padding(.top, TuvimaTokens.space2)
        .accessibilityElement(children: .contain)
        .onAppear { UIAccessibility.post(notification: .announcement, argument: text) }
    }
}

/// The strip over the video, kept up to date as the room changes.
struct WatchTogetherStripHost: View {
    @ObservedObject var room: WatchTogetherRoom
    /// The room's chat; its button sits under the strip only where the Engine says chat can be offered (see `WatchTogetherChatEntry`).
    var chat: WatchTogetherChat?
    let onLeave: () -> Void

    var body: some View {
        if let strip = WatchTogetherStripLogic.strip(room.state) {
            VStack(alignment: .trailing, spacing: 6) {
                WatchTogetherStripView(strip: strip, onLeave: onLeave, onCloseNotice: { room.clearNotice() })
                if let chat, strip.inRoom { WatchTogetherChatEntry(chat: chat) }
            }
            .padding(.horizontal, TuvimaTokens.space3)
            .padding(.top, TuvimaTokens.space2)
        }
    }
}

/// A "Together" badge, everyone in the room as a round letter, Leave, and under it who just paused or jumped (for three seconds), a
/// quiet "Catching up", the plain note for a connection that cannot keep up, and any one-line note. The normal controls stay as they
/// are: anyone may pause or skip.
struct WatchTogetherStripView: View {
    let strip: WatchTogetherStrip
    let onLeave: () -> Void
    let onCloseNotice: () -> Void

    private let scrim = Color.black.opacity(0.8)

    var body: some View {
        VStack(alignment: .trailing, spacing: 6) {
            if strip.inRoom {
                HStack(spacing: 6) {
                    Text(WatchTogetherWording.together)
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(TuvimaTokens.accentPrimaryHover)
                        .padding(.leading, TuvimaTokens.space3)
                    ForEach(strip.members, id: \.profileID) { WatchTogetherMemberDot(member: $0) }
                    Button(WatchTogetherWording.leave, action: onLeave)
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(.white)
                        .frame(minWidth: TuvimaTokens.tapTarget, minHeight: TuvimaTokens.tapTarget)
                }
                .background(scrim, in: Capsule())
            }
            ForEach(strip.notes, id: \.self) { note in
                Text(note)
                    .font(.footnote)
                    .foregroundStyle(.white)
                    .multilineTextAlignment(.trailing)
                    .padding(.horizontal, TuvimaTokens.space3)
                    .padding(.vertical, 6)
                    .background(scrim, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
            }
            if let notice = strip.notice {
                HStack(spacing: 0) {
                    Text(notice)
                        .font(.footnote)
                        .foregroundStyle(.white)
                        .multilineTextAlignment(.trailing)
                        .padding(.leading, TuvimaTokens.space3)
                    Button(WatchTogetherWording.close, action: onCloseNotice)
                        .font(.footnote.weight(.semibold))
                        .foregroundStyle(.white)
                        .frame(minWidth: TuvimaTokens.tapTarget, minHeight: TuvimaTokens.tapTarget)
                }
                .background(scrim, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
            }
        }
        .frame(maxWidth: 320, alignment: .trailing)
        .frame(maxWidth: .infinity, alignment: .trailing)
        .accessibilityElement(children: .contain)
        .onChange(of: strip.notes) { _, notes in
            if !notes.isEmpty { UIAccessibility.post(notification: .announcement, argument: notes.joined(separator: ". ")) }
        }
        .onChange(of: strip.notice) { _, notice in
            if let notice { UIAccessibility.post(notification: .announcement, argument: notice) }
        }
    }
}

/// One person in the room as a round letter in their colour; dimmed while the room has stopped waiting for them.
private struct WatchTogetherMemberDot: View {
    let member: WatchTogetherMember

    private var color: Color {
        guard let rgb = WatchTogetherAvatar.rgb(member.avatarColor) else { return TuvimaTokens.accentPrimary }
        return Color(red: rgb.red, green: rgb.green, blue: rgb.blue)
    }

    var body: some View {
        Text(ShellLogic.avatarInitial(member.displayName))
            .font(.footnote.weight(.bold))
            .foregroundStyle(.white)
            .frame(width: 28, height: 28)
            .background(color, in: Circle())
            .opacity(member.isBehind ? 0.5 : 1)
            .accessibilityLabel(WatchTogetherStripLogic.memberLabel(member))
    }
}
