import SwiftUI
import TuvimaCore

// The shell's pieces: the top bar, the section chips, the floating dock, the menu and the iPad sidebar. Dark only,
// existing tokens, 44 pt targets, bare icon buttons.

/// A bare icon button: a 44 pt target with no border and no fill.
struct BareIconButton: View {
    let label: String
    let systemImage: String
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: systemImage)
                .font(.system(size: 20))
                .foregroundStyle(TuvimaTokens.textPrimary)
                .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
    }
}

/// The title of a page that has no system navigation bar.
struct PageHeading: View {
    let title: String

    init(_ title: String) { self.title = title }

    var body: some View {
        Text(title)
            .font(.title2.bold())
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, TuvimaTokens.pageMarginCompact)
            .padding(.vertical, TuvimaTokens.space2)
            .accessibilityAddTraits(.isHeader)
    }
}

private struct Wordmark: View {
    var body: some View {
        Text("Library")
            .font(.system(size: TuvimaTokens.textShelfTitle, weight: .bold))
            .foregroundStyle(TuvimaTokens.accentPrimaryHover)
    }
}

private struct Avatar: View {
    let name: String?

    var body: some View {
        Text(ShellLogic.avatarInitial(name))
            .font(.system(size: 15, weight: .bold))
            .foregroundStyle(TuvimaTokens.textOnAccent)
            .frame(width: 30, height: 30)
            .background(TuvimaTokens.accentPrimary, in: Circle())
    }
}

/// The menu button and the wordmark, then Downloads, My List and the profile.
struct ShellTopBar: View {
    @ObservedObject var model: ShellModel

    var body: some View {
        HStack(spacing: 0) {
            BareIconButton(label: "Menu", systemImage: "line.3.horizontal") { model.menuOpen = true }
            Wordmark().padding(.leading, TuvimaTokens.space1)
            Spacer()
            BareIconButton(label: "Downloads", systemImage: "arrow.down.to.line") { model.go(to: .downloads) }
            BareIconButton(label: "My List", systemImage: "bookmark") { model.go(to: .myList) }
            Button { model.go(to: .settings) } label: {
                Avatar(name: model.activeProfile?.displayName)
                    .frame(width: TuvimaTokens.tapTarget, height: TuvimaTokens.tapTarget)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Account")
        }
        .padding(.horizontal, TuvimaTokens.space1)
        .frame(minHeight: 52)
    }
}

/// Home, then the sections, scrolling sideways when they do not fit.
struct ShellChipRow: View {
    @ObservedObject var model: ShellModel

    var body: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: TuvimaTokens.space2) {
                ForEach(ShellLogic.chips(isKids: model.isKids)) { chip in
                    let selected = model.destination.selectedChip == chip
                    Button {
                        switch chip {
                        case .home: model.go(to: .home)
                        case .section(let section): model.go(to: .section(section))
                        }
                    } label: {
                        Text(chip.label)
                            .font(.subheadline.weight(selected ? .semibold : .regular))
                            .foregroundStyle(selected ? TuvimaTokens.textOnAccent : TuvimaTokens.textSecondaryColor)
                            .padding(.horizontal, TuvimaTokens.space4)
                            .frame(minHeight: 34)
                            .background(selected ? TuvimaTokens.accentPrimary : TuvimaTokens.bgSurface, in: Capsule())
                            .frame(minHeight: TuvimaTokens.tapTarget)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityAddTraits(selected ? .isSelected : [])
                }
            }
            .padding(.horizontal, TuvimaTokens.pageMarginCompact)
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Sections")
    }
}

/// The floating dock: Home, Search, My List. The tab of the page being shown is lit in gold.
struct ShellDock: View {
    @ObservedObject var model: ShellModel

    private var lit: ShellDockTab? { model.searchOpen ? .search : model.destination.litDockTab }

    var body: some View {
        HStack(spacing: TuvimaTokens.space1) {
            ForEach(ShellDockTab.allCases) { tab in
                let selected = lit == tab
                Button {
                    switch tab {
                    case .home: model.go(to: .home)
                    case .search: model.searchOpen = true
                    case .myList: model.go(to: .myList)
                    }
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: icon(tab, selected: selected))
                        Text(tab.label).lineLimit(1)
                    }
                    .font(.footnote.weight(selected ? .semibold : .regular))
                    .foregroundStyle(selected ? TuvimaTokens.accentCollection : TuvimaTokens.textSecondaryColor)
                    .padding(.horizontal, TuvimaTokens.space3)
                    .frame(minWidth: 90, minHeight: TuvimaTokens.touchArea)
                    .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        .padding(.horizontal, TuvimaTokens.space1)
        .background(TuvimaTokens.bgSurfaceElevated, in: Capsule())
        .shadow(color: .black.opacity(0.45), radius: 10, y: 4)
        // The dock keeps its shape at the largest text sizes rather than pushing off the screen.
        .dynamicTypeSize(...DynamicTypeSize.xxLarge)
        .padding(.vertical, TuvimaTokens.space2)
        .frame(maxWidth: .infinity)
    }

    private func icon(_ tab: ShellDockTab, selected: Bool) -> String {
        switch tab {
        case .home: return selected ? "house.fill" : "house"
        case .search: return "magnifyingglass"
        case .myList: return selected ? "bookmark.fill" : "bookmark"
        }
    }
}

/// One row of the menu and the sidebar.
private struct ShellRow: View {
    let label: String
    var systemImage: String? = nil
    let current: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: TuvimaTokens.space3) {
                if let systemImage { Image(systemName: systemImage).frame(width: 24) }
                Text(label).fontWeight(current ? .semibold : .regular)
                Spacer(minLength: 0)
            }
            .foregroundStyle(current ? TuvimaTokens.textPrimary : TuvimaTokens.textSecondaryColor)
            .padding(.horizontal, TuvimaTokens.space3)
            .frame(maxWidth: .infinity, minHeight: TuvimaTokens.touchArea)
            .background(current ? TuvimaTokens.bgSurfaceHover : .clear, in: RoundedRectangle(cornerRadius: TuvimaTokens.radiusMd))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(current ? .isSelected : [])
    }
}

/// The phone menu: a full-screen sheet over the app.
struct ShellMenu: View {
    @ObservedObject var model: ShellModel

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("Menu").font(.title3.bold()).accessibilityAddTraits(.isHeader)
                Spacer()
                BareIconButton(label: "Close navigation", systemImage: "xmark") { model.menuOpen = false }
            }
            .padding(.leading, TuvimaTokens.pageMarginCompact)
            .padding(.trailing, TuvimaTokens.space1)
            .frame(minHeight: 52)
            ScrollView {
                VStack(spacing: 0) {
                    ForEach(ShellLogic.menuItems(isKids: model.isKids, profileCount: model.profiles.count)) { item in
                        if item.afterDivider { Divider().padding(.vertical, TuvimaTokens.space2) }
                        ShellRow(label: item.label, current: model.isCurrent(item)) { model.pick(item) }
                    }
                }
                .padding(.horizontal, TuvimaTokens.space2)
            }
        }
        .background(TuvimaTokens.bgRoot.ignoresSafeArea())
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(.isModal)
        .accessibilityAction(.escape) { model.menuOpen = false }
    }
}

/// The iPad sidebar: the dock's three pages, the sections, then the pages the phone keeps in its top bar and menu.
struct ShellSidebar: View {
    @ObservedObject var model: ShellModel

    private var accountItems: [ShellMenuItem] {
        ShellLogic.menuItems(isKids: model.isKids, profileCount: model.profiles.count).filter {
            switch $0.target {
            case .settings, .switchProfile, .signOut: return true
            default: return false
            }
        }
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 2) {
                Wordmark().padding(TuvimaTokens.space3)
                ShellRow(label: "Home", systemImage: "house", current: model.destination == .home) { model.go(to: .home) }
                ShellRow(label: "Search", systemImage: "magnifyingglass", current: model.destination == .search) {
                    model.go(to: .search)
                }
                ShellRow(label: "My List", systemImage: "bookmark", current: model.destination == .myList) {
                    model.go(to: .myList)
                }
                heading("Sections")
                ForEach(ShellLogic.sections(isKids: model.isKids)) { section in
                    ShellRow(label: section.label, current: model.destination == .section(section)) {
                        model.go(to: .section(section))
                    }
                }
                Divider().padding(.vertical, TuvimaTokens.space3)
                ShellRow(label: "Downloads", systemImage: "arrow.down.to.line", current: model.destination == .downloads) {
                    model.go(to: .downloads)
                }
                if !model.isKids {
                    ShellRow(label: "Recently added", systemImage: "clock", current: model.destination == .recentlyAdded) {
                        model.go(to: .recentlyAdded)
                    }
                }
                if let profile = model.activeProfile {
                    HStack(spacing: TuvimaTokens.space3) {
                        Avatar(name: profile.displayName)
                        Text(profile.displayName).lineLimit(1)
                    }
                    .padding(TuvimaTokens.space3)
                    .accessibilityElement(children: .combine)
                }
                ForEach(accountItems) { item in
                    ShellRow(label: item.label, current: item.target == .settings && model.isCurrent(item)) {
                        model.pick(item)
                    }
                }
            }
            .padding(.horizontal, TuvimaTokens.space2)
        }
        .frame(width: 230)
        .background(TuvimaTokens.bgShell.ignoresSafeArea())
    }

    private func heading(_ text: String) -> some View {
        Text(text.uppercased())
            .font(.caption)
            .foregroundStyle(TuvimaTokens.textMuted)
            .padding(.horizontal, TuvimaTokens.space3)
            .padding(.top, TuvimaTokens.space4)
            .accessibilityAddTraits(.isHeader)
    }
}
