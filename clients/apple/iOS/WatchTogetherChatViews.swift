import SwiftUI
import TuvimaCore
import UIKit

// Watch Together chat on the iPhone and iPad (spec watch-together-v5, WP9): the same chat as the Dashboard, in the same words. A Chat button
// in the strip over the video (only when the Engine says chat can be offered: nothing at all for a locally signed-in app), the first-use card,
// the room, block, mute and report, four reactions and the quiet notes. On an iPhone the panel is a sheet over the player; on an iPad it is
// docked at the side. The room, the connection and every rule are `TuvimaCore` (`WatchTogetherChat`); this file is only the screens. Dark
// only, the existing tokens, 44 pt controls, no toasts. Chat text goes to Tuvima Social, never to the Library's Engine, and is not stored.

/// The Chat button under the strip while chat can be offered, or the quiet "Chat is paused" card when the plan that covered it has lapsed.
/// Nothing at all in any other case.
struct WatchTogetherChatEntry: View {
    @ObservedObject var chat: WatchTogetherChat

    var body: some View {
        switch chat.state.surface {
        case .chat:
            Button { chat.togglePanel() } label: {
                HStack(spacing: 6) {
                    Text(WatchTogetherChatWording.chatLabel).font(.footnote.weight(.semibold))
                    if chat.state.unread {
                        Circle().fill(TuvimaTokens.accentPrimaryHover).frame(width: 8, height: 8).accessibilityHidden(true)
                    }
                }
                .padding(.horizontal, TuvimaTokens.space3)
                .frame(minWidth: TuvimaTokens.tapTarget, minHeight: TuvimaTokens.tapTarget)
                .background(Color.black.opacity(0.8), in: Capsule())
                .foregroundStyle(.white)
            }
            .accessibilityLabel(chat.state.unread ? "\(WatchTogetherChatWording.chatLabel), \(WatchTogetherChatWording.unreadLabel)" : WatchTogetherChatWording.chatLabel)
            .accessibilityAddTraits(chat.state.panelOpen ? .isSelected : [])
        case .paused:
            VStack(alignment: .leading, spacing: 4) {
                Text(WatchTogetherChatWording.lapseTitle).font(.footnote.weight(.semibold))
                Text(WatchTogetherChatWording.lapseBody).font(.footnote)
            }
            .foregroundStyle(.white)
            .padding(TuvimaTokens.space3)
            .background(Color.black.opacity(0.8), in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
            .frame(maxWidth: 320, alignment: .leading)
            .accessibilityElement(children: .combine)
        case .nothing:
            EmptyView()
        }
    }
}

/// Where the panel sits: a sheet over the player on a phone (a narrow window), docked at the side on a tablet in a wide window.
struct WatchTogetherChatLayer: View {
    @ObservedObject var chat: WatchTogetherChat
    @Environment(\.horizontalSizeClass) private var sizeClass

    private var docked: Bool { sizeClass == .regular }

    var body: some View {
        ZStack(alignment: .trailing) {
            if docked && chat.state.panelOpen && chat.state.surface == .chat {
                WatchTogetherChatPanel(chat: chat)
                    .frame(width: 360)
                    .frame(maxHeight: .infinity)
                    .background(TuvimaTokens.bgSurface)
                    .overlay(alignment: .leading) { Rectangle().fill(TuvimaTokens.bgSurfaceElevated).frame(width: 1) }
                    .transition(.move(edge: .trailing))
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .trailing)
        .allowsHitTesting(docked && chat.state.panelOpen)
        .sheet(isPresented: sheetShown) {
            WatchTogetherChatPanel(chat: chat)
                .presentationDetents([.medium, .large])
                .presentationBackground(TuvimaTokens.bgSurface)
        }
    }

    private var sheetShown: Binding<Bool> {
        Binding(
            get: { !docked && chat.state.panelOpen && chat.state.surface == .chat },
            set: { shown in if !shown { chat.closePanel() } }
        )
    }
}

/// The panel itself: the server's own name, the first-use card or the room, and the quiet notes.
struct WatchTogetherChatPanel: View {
    @ObservedObject var chat: WatchTogetherChat
    @State private var draft = ""
    @State private var reason: String?
    @State private var reportNote = ""

    var body: some View {
        let state = chat.state
        VStack(alignment: .leading, spacing: TuvimaTokens.space3) {
            header(state)
            if !state.agreed {
                card(state)
            } else {
                switchRow(state)
                if state.isOn { room(state) }
                lines(state)
            }
        }
        .padding(TuvimaTokens.space4)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .foregroundStyle(TuvimaTokens.textPrimary)
        .accessibilityElement(children: .contain)
    }

    // MARK: Header

    private func header(_ state: WatchTogetherChatState) -> some View {
        HStack(spacing: TuvimaTokens.space2) {
            Text(state.heading).font(.headline).lineLimit(1).accessibilityAddTraits(.isHeader)
            if state.phase == .joined && state.peopleHere > 0 {
                Text("\(state.peopleHere)")
                    .font(.footnote.weight(.semibold))
                    .padding(.horizontal, 8).padding(.vertical, 2)
                    .background(TuvimaTokens.bgSurfaceElevated, in: Capsule())
                    .accessibilityLabel("\(state.peopleHere) here")
            }
            Spacer(minLength: 0)
            Button(WatchTogetherChatWording.closeLabel) { chat.closePanel() }
                .buttonStyle(.bordered)
                .frame(minHeight: TuvimaTokens.tapTarget)
        }
    }

    // MARK: The first-use card (its wording comes from the Engine, one text for every app)

    @ViewBuilder
    private func card(_ state: WatchTogetherChatState) -> some View {
        if let card = state.card {
            VStack(alignment: .leading, spacing: TuvimaTokens.space3) {
                Text(card.title).font(.title3.bold()).accessibilityAddTraits(.isHeader)
                ForEach(Array(card.points.enumerated()), id: \.offset) { _, point in
                    HStack(alignment: .firstTextBaseline, spacing: TuvimaTokens.space2) {
                        Text("•").accessibilityHidden(true)
                        Text(point).font(.subheadline)
                    }
                }
                Text(WatchTogetherChatWording.offerLine).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
                HStack(spacing: TuvimaTokens.space2) {
                    Button(card.accept) { Task { await chat.acceptCard() } }
                        .buttonStyle(.borderedProminent)
                        .tint(TuvimaTokens.accentPrimary)
                        .frame(minHeight: TuvimaTokens.controlHeight)
                    Button(card.decline) { chat.closePanel() }
                        .buttonStyle(.bordered)
                        .frame(minHeight: TuvimaTokens.controlHeight)
                }
                if let note = state.note { Text(note).font(.footnote).accessibilityLabel(note) }
            }
        }
    }

    // MARK: The chat switch

    private func switchRow(_ state: WatchTogetherChatState) -> some View {
        Toggle(isOn: Binding(get: { state.isOn }, set: { on in Task { await chat.setChat(on) } })) {
            VStack(alignment: .leading, spacing: 2) {
                Text(WatchTogetherChatWording.chatSwitchLabel).font(.subheadline)
                Text(WatchTogetherChatWording.offerLine).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
            }
        }
        .tint(TuvimaTokens.accentPrimary)
        .frame(minHeight: TuvimaTokens.tapTarget)
    }

    // MARK: The room

    @ViewBuilder
    private func room(_ state: WatchTogetherChatState) -> some View {
        if let code = state.signIn {
            signIn(code)
        } else if state.phase == .connecting {
            Text(WatchTogetherChatWording.connecting).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: TuvimaTokens.space2) {
                    if state.phase == .joined && state.visibleRows.isEmpty {
                        Text(WatchTogetherChatWording.empty).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
                    }
                    ForEach(state.visibleRows) { row in line(row).id(row.id) }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .onChange(of: state.visibleRows.last?.id) { _, id in
                if let id { withAnimation { proxy.scrollTo(id, anchor: .bottom) } }
            }
        }
        .frame(minHeight: 120)
        .accessibilityLabel(state.heading)
        if !state.typingLine.isEmpty {
            Text(state.typingLine).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
        reactions(state)
        if let menu = state.menu { menuView(menu, state) }
        composer(state)
    }

    @ViewBuilder
    private func line(_ row: ChatRow) -> some View {
        switch row.kind {
        case .said:
            HStack(alignment: .firstTextBaseline, spacing: TuvimaTokens.space2) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(row.name).font(.footnote.weight(.semibold)).foregroundStyle(row.own ? TuvimaTokens.accentPrimaryHover : TuvimaTokens.textSecondaryColor)
                    // Plain text only: a link written in chat is never opened.
                    Text(verbatim: row.text).font(.subheadline)
                }
                Spacer(minLength: 0)
                if !row.own && chat.canWrite {
                    Button { chat.openMenu(messageID: row.messageID, seat: row.seat, name: row.name) } label: {
                        Text("...").font(.headline).frame(minWidth: TuvimaTokens.tapTarget, minHeight: TuvimaTokens.tapTarget)
                    }
                    .accessibilityLabel(WatchTogetherChatWording.messageOptions)
                }
            }
            .accessibilityElement(children: .combine)
        case .note, .reaction:
            Text(verbatim: row.text).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
    }

    private func reactions(_ state: WatchTogetherChatState) -> some View {
        HStack(spacing: TuvimaTokens.space2) {
            ForEach(WatchTogetherChatWording.reactions) { reaction in
                Button(reaction.label) { chat.react(reaction.code) }
                    .buttonStyle(.bordered)
                    .frame(minHeight: TuvimaTokens.tapTarget)
                    .disabled(state.phase != .joined)
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(WatchTogetherChatWording.reactionsLabel)
    }

    private func composer(_ state: WatchTogetherChatState) -> some View {
        HStack(spacing: TuvimaTokens.space2) {
            TextField(WatchTogetherChatWording.composerLabel, text: $draft)
                .textFieldStyle(.roundedBorder)
                .frame(minHeight: TuvimaTokens.controlHeight)
                .submitLabel(.send)
                .onSubmit(send)
                .onChange(of: draft) { _, value in
                    if value.utf16.count > ChatLimits.sayChars { draft = String(value.prefix(ChatLimits.sayChars)) }
                    if !value.isEmpty { chat.typing() }
                }
            Button(WatchTogetherChatWording.sendLabel, action: send)
                .buttonStyle(.borderedProminent)
                .tint(TuvimaTokens.accentPrimary)
                .frame(minHeight: TuvimaTokens.controlHeight)
                .disabled(state.phase != .joined)
        }
    }

    private func send() {
        if chat.say(draft) == .sent { draft = "" }
    }

    // MARK: A message's options: mute, block, report

    @ViewBuilder
    private func menuView(_ menu: ChatMenuTarget, _ state: WatchTogetherChatState) -> some View {
        VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
            Text(menu.name).font(.subheadline.weight(.semibold))
            if !state.reportingOpen {
                HStack(spacing: TuvimaTokens.space2) {
                    let muted = state.mutedSeats.contains(menu.seat)
                    let blocked = state.blockedSeats.contains(menu.seat)
                    Button(muted ? WatchTogetherChatWording.unmuteLabel : WatchTogetherChatWording.muteLabel) { chat.setMuted(menu.seat, !muted) }
                    Button(blocked ? WatchTogetherChatWording.unblockLabel : WatchTogetherChatWording.blockLabel) { chat.setBlocked(menu.seat, !blocked) }
                    Button(WatchTogetherChatWording.reportLabel) {
                        reason = nil
                        reportNote = ""
                        chat.beginReport()
                    }
                    Button(WatchTogetherChatWording.cancelLabel) { chat.closeMenu() }
                }
                .buttonStyle(.bordered)
                .frame(minHeight: TuvimaTokens.tapTarget)
            } else {
                Text(WatchTogetherChatWording.reportTitle).font(.footnote.weight(.semibold))
                ForEach(WatchTogetherChatWording.reportReasons) { item in
                    Button(item.label) { reason = item.code }
                        .buttonStyle(.bordered)
                        .tint(reason == item.code ? TuvimaTokens.accentPrimary : nil)
                        .frame(minHeight: TuvimaTokens.tapTarget)
                        .accessibilityAddTraits(reason == item.code ? .isSelected : [])
                }
                // The note is sent to the room and nowhere else.
                TextField(WatchTogetherChatWording.reportNoteLabel, text: $reportNote, axis: .vertical)
                    .textFieldStyle(.roundedBorder)
                    .lineLimit(1...3)
                    .onChange(of: reportNote) { _, value in
                        if value.count > ChatLimits.reportNoteChars { reportNote = String(value.prefix(ChatLimits.reportNoteChars)) }
                    }
                HStack(spacing: TuvimaTokens.space2) {
                    Button(WatchTogetherChatWording.reportSend) {
                        if let reason, chat.report(reason: reason, note: reportNote) { reportNote = "" }
                    }
                    .buttonStyle(.borderedProminent)
                    .tint(TuvimaTokens.accentPrimary)
                    .disabled(reason == nil)
                    Button(WatchTogetherChatWording.cancelLabel) { chat.closeMenu() }.buttonStyle(.bordered)
                }
                .frame(minHeight: TuvimaTokens.tapTarget)
            }
        }
        .padding(TuvimaTokens.space3)
        .background(TuvimaTokens.bgSurfaceRaised, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
        .accessibilityElement(children: .contain)
        .accessibilityLabel(WatchTogetherChatWording.messageOptions)
    }

    // MARK: Device sign-in (spec v5 D38)

    private func signIn(_ code: ChatDeviceCode) -> some View {
        VStack(alignment: .leading, spacing: TuvimaTokens.space2) {
            Text(WatchTogetherChatWording.signInCodeLine).font(.subheadline)
            Text(code.userCode)
                .font(.system(size: 40, weight: .bold, design: .monospaced))
                .tracking(4)
                .minimumScaleFactor(0.6)
                .lineLimit(1)
                .accessibilityLabel(code.userCode.map(String.init).joined(separator: " "))
            Text(WatchTogetherChatWording.signInAddressLine(code.verificationURI))
                .font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
        .padding(TuvimaTokens.space3)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(TuvimaTokens.bgSurfaceRaised, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusXl))
        .accessibilityElement(children: .combine)
    }

    // MARK: Quiet lines

    @ViewBuilder
    private func lines(_ state: WatchTogetherChatState) -> some View {
        if !state.isOn {
            Text(WatchTogetherChatWording.chatOffNote).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
        // The pass ended after its 6 hours: one quiet line. The film is never touched.
        if state.passEnded {
            Text(WatchTogetherChatWording.passEnded).font(.footnote).foregroundStyle(TuvimaTokens.textSecondaryColor)
        }
        if let note = state.note {
            HStack(spacing: TuvimaTokens.space2) {
                Text(note).font(.footnote)
                if state.canRetry {
                    Button(WatchTogetherChatWording.tryAgain) { chat.retry() }.buttonStyle(.bordered)
                }
                Button(WatchTogetherChatWording.dismissNote) { chat.clearNote() }.buttonStyle(.bordered)
            }
            .frame(minHeight: TuvimaTokens.tapTarget)
            .accessibilityElement(children: .contain)
        }
    }
}
