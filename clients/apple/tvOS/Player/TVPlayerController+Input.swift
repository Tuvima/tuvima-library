import Foundation
import TuvimaCore

// The remote: keys go through the core key map and reducers, and what they decide is carried out here.

extension TVPlayerController {
    func press(_ action: TVKeyAction) {
        if find != nil { return findPress(action) }
        if screen.status != nil {
            // Nothing is playing yet (or it could not start): Back leaves, everything else is ignored.
            if action == .back { close() }
            return
        }
        if action == .playPause && !debounce.accept(source: "press", at: ProcessInfo.processInfo.systemUptime) { return }
        // Any key shows the overlay and restarts its 5 seconds.
        let wasVisible = overlayVisible || !kind.isVideo
        if action != .back || wasVisible {
            overlayVisible = true
            scheduleHide()
        }
        let state = TVKeyState(
            overlayVisible: wasVisible, panelOpen: panelID != nil, panelNested: panelID?.parent != nil,
            endCard: endCardShown, zone: focus.zone
        )
        switch TVKeyMap.effect(state, action) {
        case .move: moveOrPress(action)
        case .showOverlay: break
        case .hideOverlay:
            if kind.isVideo { hideOverlay() } else { return close() }
        case .closePanel: closePanel()
        case .panelBack: panelBack()
        case .skipBack: skip(by: -skip.back)
        case .skipForward: skip(by: skip.forward)
        case .togglePlay: togglePlay()
        case .play: resume()
        case .pause: pause()
        case .cancelEndCard: cancelEndCard()
        case .closePlayer: return close()
        }
        rebuild()
    }

    /// The arrows and Select when the key map leaves them to the screen: moving focus and pressing the focused control.
    private func moveOrPress(_ action: TVKeyAction) {
        // With a panel open the keys belong to the panel and the controls; the card takes them only when nothing else
        // is open.
        if endCardShown && panelID == nil {
            if action == .select {
                if endFocus == TVPlayerLogic.endCardPlayNow, let next = nextEpisode {
                    switchEpisode(next, finished: true)
                } else {
                    cancelEndCard()
                }
            } else {
                endFocus = TVPlayerLogic.endCardFocus(endFocus, action)
            }
            return
        }
        if focus.zone == .panel, panelID != nil { return panelPress(action) }
        if action == .select { return pressFocused() }
        focus.panelOpen = panelID != nil
        focus = TVControlsFocus.move(
            focus, action, transportCount: screen.transport.count, toolCount: screen.tools.count
        )
        if focus.zone == .panel, let panelID { panelFocus = TVPanelFocus(panel(panelID).initialIndex) }
    }

    private func pressFocused() {
        switch focus.zone {
        case .timeline: togglePlay()
        case .tools:
            guard screen.tools.indices.contains(focus.toolIndex) else { return }
            let tool = screen.tools[focus.toolIndex].key
            if tool == TVPlayerLogic.leaveTogetherTool {
                // Not a panel: leaving the room acts at once and the person carries on watching on their own.
                leaveRoom()
            } else if let id = TVPanelID.of(tool: tool) {
                openPanel(id)
            }
        default:
            guard screen.transport.indices.contains(focus.transportIndex) else { return }
            pressControl(screen.transport[focus.transportIndex])
        }
    }

    private func pressControl(_ control: PlayerControl) {
        // A dimmed control is dimmed in place and does nothing when pressed.
        guard !control.dimmed else { return }
        switch control.key {
        case "play-pause": togglePlay()
        case "skip-back": skip(by: -skip.back)
        case "skip-forward": skip(by: skip.forward)
        case "previous": previous()
        case "next": next()
        case "shuffle": shuffle.toggle()
        case "repeat": updateDevice { $0.repeatChoice = ($0.repeatChoice ?? .off).next }
        default: break
        }
    }
}
