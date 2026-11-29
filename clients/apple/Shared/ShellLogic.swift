import Foundation

// The signed-in app's shell: the top bar, the section chips, the floating dock, the menu and the iPad sidebar. The words
// and the Kids rules are the Android phone app's (`PhoneShellLogic`), which follows the Dashboard on a phone. The chip
// row is the one drawn on screen 1 of the approved iOS mock sheet: Home, Watch, Read, Listen, View, with Collections in
// the menu. Pure rules; nothing here draws anything.

/// The lanes, in the order the chips, the sidebar and the menu list them.
public enum ShellSection: String, CaseIterable, Identifiable, Hashable, Sendable {
    case watch, read, listen, view, collections

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .watch: return "Watch"
        case .read: return "Read"
        case .listen: return "Listen"
        case .view: return "View"
        case .collections: return "Collections"
        }
    }
}

/// One chip under the top bar: Home, or a section.
public enum ShellChip: Hashable, Identifiable, Sendable {
    case home
    case section(ShellSection)

    public var id: String { label }

    public var label: String {
        switch self {
        case .home: return "Home"
        case .section(let section): return section.label
        }
    }
}

/// The three tabs of the floating dock, the same for adults and Kids.
public enum ShellDockTab: String, CaseIterable, Identifiable, Hashable, Sendable {
    case home, search, myList

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .home: return "Home"
        case .search: return "Search"
        case .myList: return "My List"
        }
    }
}

/// Which page the shell is showing under its top bar.
public enum ShellDestination: Hashable, Sendable {
    case home
    case search
    case myList
    case recentlyAdded
    case downloads
    case section(ShellSection)
    case settings(openSignOut: Bool)

    /// The dock tab that is lit; none on a section or a page the menu or top bar opened.
    public var litDockTab: ShellDockTab? {
        switch self {
        case .home: return .home
        case .search: return .search
        case .myList: return .myList
        default: return nil
        }
    }

    /// The chips show on Home and on the section pages only.
    public var showsChips: Bool {
        switch self {
        case .home, .section: return true
        default: return false
        }
    }

    /// The chip that is selected, if any.
    public var selectedChip: ShellChip? {
        switch self {
        case .home: return .home
        case .section(let section): return .section(section)
        default: return nil
        }
    }
}

/// Where a menu row goes.
public enum ShellMenuTarget: Hashable, Sendable {
    case home
    case myList
    case recentlyAdded
    case section(ShellSection)
    case settings
    case switchProfile
    case signOut
}

/// One menu row. `afterDivider` starts the group below the rule.
public struct ShellMenuItem: Identifiable, Hashable, Sendable {
    public let target: ShellMenuTarget
    public let label: String
    public let afterDivider: Bool

    public var id: String { label }

    public init(_ target: ShellMenuTarget, _ label: String, afterDivider: Bool = false) {
        self.target = target
        self.label = label
        self.afterDivider = afterDivider
    }
}

public enum ShellLogic {
    /// The sections a profile may open. A Kids profile keeps Watch, Listen and Read, in the Dashboard's Kids order.
    public static func sections(isKids: Bool) -> [ShellSection] {
        isKids ? [.watch, .listen, .read] : ShellSection.allCases
    }

    /// The chip row: Home, then the sections. Collections is reached from the menu.
    public static func chips(isKids: Bool) -> [ShellChip] {
        [.home] + sections(isKids: isKids).filter { $0 != .collections }.map { ShellChip.section($0) }
    }

    /// The menu, with the Dashboard's rules: Home, My List, Recently added (adults), then the sections; below the rule,
    /// Settings (not for Kids), Switch profile (only with more than one profile) and Sign out (always).
    public static func menuItems(isKids: Bool, profileCount: Int) -> [ShellMenuItem] {
        var items = [ShellMenuItem(.home, "Home"), ShellMenuItem(.myList, "My List")]
        if !isKids { items.append(ShellMenuItem(.recentlyAdded, "Recently added")) }
        items += sections(isKids: isKids).map { ShellMenuItem(.section($0), $0.label) }
        var below: [(ShellMenuTarget, String)] = []
        if !isKids { below.append((.settings, "Settings")) }
        if profileCount > 1 { below.append((.switchProfile, "Switch profile")) }
        below.append((.signOut, "Sign out"))
        items += below.enumerated().map { index, row in ShellMenuItem(row.0, row.1, afterDivider: index == 0) }
        return items
    }

    /// True until this device's profile is known to be an adult, so a child never sees the adult menu even briefly.
    public static func treatAsKids(activeProfileIsKids: Bool?) -> Bool { activeProfileIsKids != false }

    /// The one letter on the avatar: the profile's first letter, or a dot while the name is not known.
    public static func avatarInitial(_ displayName: String?) -> String {
        guard let first = displayName?.first(where: { $0.isLetter || $0.isNumber }) else { return "•" }
        return String(first).uppercased()
    }

    /// A page the profile may no longer open (after the profile list arrives, or a switch to a child) falls back to Home.
    public static func allowed(_ destination: ShellDestination, isKids: Bool) -> ShellDestination {
        switch destination {
        case .recentlyAdded:
            return isKids ? .home : destination
        case .section(let section):
            return sections(isKids: isKids).contains(section) ? destination : .home
        default:
            return destination
        }
    }
}
