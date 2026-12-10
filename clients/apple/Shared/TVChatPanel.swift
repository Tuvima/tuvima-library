import Foundation

// The Apple TV's chat panel as plain data (spec watch-together-v5, WP10; `TVPlayerPanels.swift` draws and moves focus over any panel).
// A television reads the room and reacts, and says where to write: "Chat on your phone". It has no text box, no mute, block or report.
// The panel only appears for a television the Engine says can chat (paired with Tuvima ID, plan in place); the controller never builds it
// for anyone else. Everything here is built from `WatchTogetherChatState`, which holds no more than the screen needs.

extension TVPanels {
    /// How many of the latest lines the panel and the strip draw.
    public static let chatLines = 6
    public static let chatStripLines = 3

    public static func chat(_ chat: WatchTogetherChatState) -> TVPanel {
        var body: [TVItem] = []
        var footer: [TVItem] = []
        var focus: String?

        switch chat.surface {
        case .nothing:
            // Nothing about chat is drawn for a television that cannot chat; the panel is only ever opened where it can.
            return TVPanel(id: .chat, title: WatchTogetherChatWording.chatLabel)
        case .paused:
            body = [.label(WatchTogetherChatWording.lapseTitle), .note(WatchTogetherChatWording.lapseBody)]
        case .chat:
            if !chat.agreed {
                if let card = chat.card {
                    body.append(.label(card.title))
                    body.append(contentsOf: card.points.map { TVItem.note($0) })
                    body.append(.note(WatchTogetherChatWording.offerLine))
                    footer = [
                        .row(TVRow("accept", card.accept)),
                        .row(TVRow("decline", card.decline)),
                    ]
                    focus = "accept"
                } else {
                    body.append(.note(WatchTogetherChatWording.connecting))
                }
            } else {
                body.append(.toggle(key: "chat-switch", label: WatchTogetherChatWording.chatSwitchLabel, on: chat.isOn))
                focus = "chat-switch"
                if !chat.isOn {
                    body.append(.note(WatchTogetherChatWording.chatOffNote))
                } else if let code = chat.signIn {
                    // The device sign-in (D38): large enough to read from the sofa.
                    body.append(.label(WatchTogetherChatWording.signInCodeLine))
                    body.append(.code(code.userCode))
                    body.append(.note(WatchTogetherChatWording.signInAddressLine(code.verificationURI)))
                } else if chat.phase == .connecting {
                    body.append(.note(WatchTogetherChatWording.connecting))
                } else {
                    body.append(contentsOf: lines(chat))
                }
                if chat.passEnded { body.append(.note(WatchTogetherChatWording.passEnded)) }
                if let note = chat.note { body.append(.note(note)) }
                if chat.canRetry { footer.append(.row(TVRow("retry", WatchTogetherChatWording.tryAgain))) }
                if chat.note != nil { footer.append(.row(TVRow("dismiss", WatchTogetherChatWording.dismissNote))) }
                if chat.isOn && chat.phase == .joined {
                    // Reactions on the remote, then where to write.
                    footer.insert(contentsOf: WatchTogetherChatWording.reactions.map { TVItem.row(TVRow("react:\($0.code)", $0.label)) }, at: 0)
                    footer.append(.note(WatchTogetherChatWording.chatOnPhone))
                    focus = "react:\(WatchTogetherChatWording.reactions[0].code)"
                }
            }
        }
        return TVPanel(id: .chat, title: chat.heading, body: body, footer: footer, focusKey: focus)
    }

    /// The latest lines of the room as quiet text, oldest first; the empty-room sentence when there are none.
    static func lines(_ chat: WatchTogetherChatState) -> [TVItem] {
        guard chat.phase == .joined else { return [] }
        let rows = chat.visibleRows
        if rows.isEmpty { return [.note(WatchTogetherChatWording.empty)] }
        return rows.suffix(chatLines).map { TVItem.note(line($0)) }
    }

    /// One row as a line of text: "Maya: hello", "Maya joined", "Maya reacted: Laugh".
    public static func line(_ row: ChatRow) -> String {
        row.kind == .said ? "\(row.name): \(row.text)" : row.text
    }

    /// The read-only strip over the picture: the latest few lines, or none while chat is not joined.
    public static func chatStrip(_ chat: WatchTogetherChatState) -> [String] {
        guard chat.surface == .chat, chat.agreed, chat.phase == .joined else { return [] }
        return chat.visibleRows.suffix(chatStripLines).map(line)
    }
}
