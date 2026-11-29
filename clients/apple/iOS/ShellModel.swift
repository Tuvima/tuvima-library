import SwiftUI
import TuvimaCore

/// Where the signed-in shell is: the page under the top bar, the pages pushed over it, and who is using it. The shell
/// keeps this outside its layouts so an iPad window can change between the sidebar and the phone layout without losing
/// the person's place.
@MainActor
final class ShellModel: ObservableObject {
    @Published private(set) var destination: ShellDestination = .home
    @Published var path = NavigationPath()
    @Published var menuOpen = false
    /// The iPhone's full-screen Search. (On the iPad sidebar Search is a page, `ShellDestination.search`.)
    @Published var searchOpen = false
    /// Set by the menu's Sign out row; Settings asks once and clears it.
    @Published var signOutAsked = false
    @Published private(set) var profiles: [DeviceProfile] = []

    var activeProfile: DeviceProfile? { profiles.first { $0.isActive } }
    var isKids: Bool { ShellLogic.treatAsKids(activeProfileIsKids: activeProfile?.isKids) }

    /// Opens a page of the shell, closing the menu and anything pushed over the shell.
    func go(to next: ShellDestination) {
        destination = next
        path = NavigationPath()
        menuOpen = false
        searchOpen = false
    }

    /// A `tuvima://details/{type}/{id}` link opens its details over Home.
    func openLink(_ route: DetailRoute) {
        go(to: .home)
        path.append(route)
    }

    func pick(_ item: ShellMenuItem) {
        switch item.target {
        case .home: go(to: .home)
        case .myList: go(to: .myList)
        case .recentlyAdded: go(to: .recentlyAdded)
        case .section(let section): go(to: .section(section))
        // Settings lists the people first, so Switch profile lands on the picker.
        case .settings, .switchProfile: go(to: .settings)
        case .signOut:
            go(to: .settings)
            signOutAsked = true
        }
    }

    func isCurrent(_ item: ShellMenuItem) -> Bool {
        switch (item.target, destination) {
        case (.home, .home), (.myList, .myList), (.recentlyAdded, .recentlyAdded), (.settings, .settings):
            return true
        case (.section(let wanted), .section(let shown)):
            return wanted == shown
        default:
            return false
        }
    }

    /// Reads who may use this device. Best effort: without the list the shell stays the Kids shell and the avatar shows
    /// a dot until a later read succeeds.
    func loadProfiles(api: TuvimaAPIClient?) async {
        guard let api, let read = try? await api.deviceProfiles() else { return }
        profiles = read
        let allowed = ShellLogic.allowed(destination, isKids: isKids)
        if allowed != destination { go(to: allowed) }
    }

    /// Another person is using the app now: start again at Home and forget the last person's rules.
    func profileSwitched() {
        profiles = []
        go(to: .home)
    }
}
