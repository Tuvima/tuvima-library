import Foundation

// What the lock screen and Control Center show and which of their buttons work (player controls contract, "Lock screen
// and system controls"). The system draws the card; the app supplies the lines and the commands. CarPlay's Now playing
// card carries the same fields.

/// The system's own action names, as the contract's lock-screen table writes them.
public enum LockAction: String, Sendable, CaseIterable {
    case play, pause, seekbackward, seekforward, previoustrack, nexttrack, seekto
}

public struct LockScreenCard: Equatable, Sendable {
    /// False means the card shows nothing at all (a Vault item).
    public let visible: Bool
    public let title: String?
    public let line2: String?
    public let actions: [LockAction]

    public static let hidden = LockScreenCard(visible: false, title: nil, line2: nil, actions: [])

    /// The artwork sizes the card asks for, in pixels.
    public static let artworkSizes = [512, 1024]
}

public enum LockScreen {
    /// The second line, the same as the bar's: artist · album, author · chapter name, show · S1 E1, year · Movie.
    /// When a list gave only its own ready-made subtitle, that is the line.
    public static func line2(_ item: PlaybackQueueEntry, chapter: String? = nil) -> String? {
        let built: String?
        switch item.kind {
        case .music:
            built = PlayerText.join([item.artist, item.album])
        case .audiobook:
            built = item.author == nil && chapter == nil ? nil : PlayerText.join([item.author ?? item.subtitle, chapter])
        case .episode:
            built = PlayerText.join([item.showTitle, PlayerText.episodeCode(season: item.seasonNumber, episode: item.episodeNumber)])
        case .lesson:
            built = PlayerText.join([item.showTitle, item.episodeNumber.map(String.init)])
        case .film:
            built = item.year == nil ? nil : PlayerText.join([item.year, "Movie"])
        }
        return built ?? PlayerText.join([item.subtitle])
    }

    /// Every media has play, pause and seekto; the rest is the contract's table. An audiobook uses previous and next
    /// for chapters, so without chapters they are left out; an episode has Next only when another one follows.
    public static func actions(kind: PlaybackKind, hasNext: Bool, hasChapters: Bool) -> [LockAction] {
        switch kind {
        case .music:
            return [.play, .pause, .previoustrack, .nexttrack, .seekto]
        case .audiobook:
            return [.play, .pause, .seekbackward, .seekforward]
                + (hasChapters ? [.previoustrack, .nexttrack] : []) + [.seekto]
        case .episode, .lesson:
            return [.play, .pause, .seekbackward, .seekforward, .seekto] + (hasNext ? [.nexttrack] : [])
        case .film:
            return [.play, .pause, .seekbackward, .seekforward, .seekto]
        }
    }

    /// Whether a listed command can act right now (a command that cannot is switched off, the system's "dimmed").
    public static func enabled(
        _ action: LockAction, card: LockScreenCard, canPrevious: Bool, canNext: Bool
    ) -> Bool {
        guard card.visible, card.actions.contains(action) else { return false }
        switch action {
        case .previoustrack: return canPrevious
        case .nexttrack: return canNext
        default: return true
        }
    }

    /// The whole card. A Vault item sends no metadata at all: the card shows nothing rather than the title.
    public static func card(
        _ item: PlaybackQueueEntry,
        chapter: String? = nil,
        hasNext: Bool,
        hasChapters: Bool,
        isVault: Bool
    ) -> LockScreenCard {
        if isVault { return .hidden }
        return LockScreenCard(
            visible: true,
            title: item.title,
            line2: line2(item, chapter: chapter),
            actions: actions(kind: item.kind, hasNext: hasNext, hasChapters: hasChapters)
        )
    }
}
