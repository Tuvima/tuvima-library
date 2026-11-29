import Foundation

// The remote's key map for the Find another window on a television (contract "Find another on a television"; Android's
// `FindAnotherKeys.kt`), as a pure reducer: a key goes in with the focus state, the next state and one effect come out.

/// Where focus is in the window.
public enum TVFindZone: Equatable, Sendable {
    case language, list, pane, useThis, cancel
}

public struct TVFindKeyState: Equatable, Sendable {
    public var zone: TVFindZone
    /// The focused row of the list (the pane follows it).
    public var row = 0
    public var rowCount = 0
    /// True once Select opened the focused row's words in full in the pane.
    public var fullWords = false
    public var languageListOpen = false
    public var languageIndex = 0
    public var languageCount = 0
    /// False for the sentences about a switch, a key or an item that cannot be matched: no Language button then.
    public var languageAvailable = false

    /// The state when the window opens or a search ends: the first row, or Cancel when there are none.
    public static func initial(rowCount: Int, languageCount: Int, languageAvailable: Bool, languageIndex: Int = 0) -> TVFindKeyState {
        TVFindKeyState(
            zone: rowCount > 0 ? .list : .cancel,
            rowCount: rowCount,
            languageIndex: languageIndex,
            languageCount: languageCount,
            languageAvailable: languageAvailable && languageCount > 0
        )
    }
}

public enum TVFindEffect: Equatable, Sendable {
    case none
    case rowFocused(Int)
    /// The pane scrolls by this many steps (negative is up).
    case scrollPane(Int)
    /// Show the row's words in full and read it at once when it has not been read.
    case openFullWords(Int)
    case closeFullWords
    /// Use the row: apply it, close the window and the panel, return to the video.
    case apply(Int)
    case openLanguageList
    case closeLanguageList
    case chooseLanguage(Int)
    case close
}

public enum TVFindKeys {
    public static func reduce(_ state: TVFindKeyState, _ key: TVKeyAction) -> (TVFindKeyState, TVFindEffect) {
        var next = state
        if state.languageListOpen {
            switch key {
            case .up: next.languageIndex = max(state.languageIndex - 1, 0)
            case .down: next.languageIndex = min(state.languageIndex + 1, max(state.languageCount - 1, 0))
            case .select:
                next.languageListOpen = false
                next.zone = .language
                return (next, .chooseLanguage(state.languageIndex))
            case .back:
                next.languageListOpen = false
                return (next, .closeLanguageList)
            default: break
            }
            return (next, .none)
        }
        if key == .back {
            // Back closes the language list (above), then the full words, then the window.
            guard state.fullWords else { return (state, .close) }
            next.fullWords = false
            next.zone = state.rowCount > 0 ? .list : .cancel
            return (next, .closeFullWords)
        }
        switch state.zone {
        case .language:
            if key == .down { next.zone = state.rowCount > 0 ? .list : .cancel }
            if key == .select && state.languageCount > 0 {
                next.languageListOpen = true
                return (next, .openLanguageList)
            }
        case .list:
            switch key {
            case .up:
                if state.row > 0 { return focusRow(state, state.row - 1) }
                if state.languageAvailable { next.zone = .language }
            case .down:
                if state.row < state.rowCount - 1 { return focusRow(state, state.row + 1) }
            case .right:
                if state.rowCount > 0 { next.zone = .pane }
            case .select:
                return openFullWords(state)
            default: break
            }
        case .pane:
            switch key {
            case .up: return (state, .scrollPane(-1))
            case .down: return (state, .scrollPane(1))
            case .left: next.zone = .list
            case .right: next.zone = .useThis
            case .select: return openFullWords(state)
            default: break
            }
        case .useThis:
            switch key {
            case .select: return (state, .apply(state.row))
            case .left, .up: next.zone = .pane
            case .right: next.zone = .cancel
            default: break
            }
        case .cancel:
            switch key {
            case .select: return (state, .close)
            case .left:
                if state.rowCount > 0 { next.zone = .useThis }
            case .up:
                if state.rowCount > 0 {
                    next.zone = .pane
                } else if state.languageAvailable {
                    next.zone = .language
                }
            default: break
            }
        }
        return (next, .none)
    }

    private static func focusRow(_ state: TVFindKeyState, _ row: Int) -> (TVFindKeyState, TVFindEffect) {
        var next = state
        next.row = row
        next.fullWords = false
        return (next, .rowFocused(row))
    }

    private static func openFullWords(_ state: TVFindKeyState) -> (TVFindKeyState, TVFindEffect) {
        guard state.rowCount > 0 else { return (state, .none) }
        var next = state
        next.fullWords = true
        next.zone = .useThis
        return (next, .openFullWords(state.row))
    }
}
