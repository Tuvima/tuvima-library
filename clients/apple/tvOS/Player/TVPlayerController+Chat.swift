import Foundation
import TuvimaCore

// Watch Together chat on the Apple TV (spec watch-together-v5, WP10): a Chat tool in the player's row and a read-only panel. The model
// (`WatchTogetherChat`, `TuvimaCore`) holds the room connection and the rules; the panel's content is `TVPanels.chat`. A television never
// writes, mutes, blocks or reports: it reads, reacts, and says "Chat on your phone".

extension TVPlayerController {
    /// The Chat tool is offered only where the Engine says this television can chat: paired with Tuvima ID, the plan in place. Everywhere
    /// else (a locally signed-in television, no plan, no answer) nothing about chat is drawn.
    var chatOffered: Bool { inRoom && chat?.state.surface == .chat }

    /// What pressing a row of the chat panel does.
    func activateChat(_ key: String) {
        guard let chat else { return }
        switch key {
        case "accept": Task { await chat.acceptCard() }
        case "decline": closePanel()
        case "chat-switch": Task { await chat.setChat(!chat.state.isOn) }
        case "retry": chat.retry()
        case "dismiss": chat.clearNote()
        default:
            if key.hasPrefix("react:") { chat.react(String(key.dropFirst("react:".count))) }
        }
    }
}
