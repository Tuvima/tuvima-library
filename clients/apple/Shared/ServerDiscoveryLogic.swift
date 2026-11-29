import Foundation

// The first-connect screen's rules (spec `ios-apps` D6 and WP-A5, mock sheet screen 3): "Find my server on this
// network", what iOS's local network refusal looks like, and which typed addresses need that permission. The Engine
// announces itself with mDNS as `_tuvima._tcp`, with the Dashboard's port and the host `<name>.local`
// (`LocalDiscoveryHostedService`). Pure Swift: the browsing and probing are in the app (`ServerDiscovery.swift`).

/// The words of the connect screens.
public enum ConnectWords {
    public static let title = "Library"
    public static let subtitle = "Connect to your Library server"
    public static let addressField = "Server address"
    public static let connect = "Connect"
    public static let find = "Find my server on this network"
    public static let searching = "Searching your network…"
    public static let nothingFound = "No server was found on this network. Type your server's address above."
    public static let searchFailed = "The network could not be searched. Type your server's address above."
    public static let chooseServer = "Choose your server"
    /// D6: said exactly like this when iOS refused local network access.
    public static let refused = "Library can't see your server without this. Turn it on in Settings > Library > Local Network."
    public static let openSettings = "Open Settings"
    /// The Android phone app's words on its connection error screen.
    public static let tryAnotherServer = "Try another server"
}

/// A server found on the home network.
public struct DiscoveredServer: Identifiable, Equatable, Sendable {
    /// What the app connects to, for example `http://tuvima.local:5016`. Also what names the row.
    public let address: String
    /// The announced service name.
    public let name: String
    /// The network name without ".local", for example `tuvima`.
    public let host: String

    public var id: String { address }
}

public enum ServerDiscoveryRules {
    public static let serviceType = "_tuvima._tcp"

    /// `kDNSServiceErr_PolicyDenied`: what Bonjour answers when the person refused local network access.
    public static let policyDeniedCode: Int32 = -65570

    /// How long a search runs before it says nothing was found (it keeps looking after that).
    public static let searchSeconds: TimeInterval = 8

    /// The server for a resolved service. The host arrives fully qualified ("tuvima.local."). Only a ".local" name is
    /// accepted, which is what the Engine announces and what the client's plain-http rule allows.
    public static func server(name: String, hostTarget: String, port: Int) -> DiscoveredServer? {
        var host = hostTarget.lowercased()
        while host.hasSuffix(".") { host.removeLast() }
        guard host.hasSuffix(".local"), (1...65535).contains(port) else { return nil }
        let label = String(host.dropLast(".local".count))
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-."))
        guard !label.isEmpty, label.unicodeScalars.allSatisfy(allowed.contains) else { return nil }
        return DiscoveredServer(address: "http://\(host):\(port)", name: name, host: label)
    }

    /// One row per address, in a steady order.
    public static func list(_ servers: [DiscoveredServer]) -> [DiscoveredServer] {
        var seen = Set<String>()
        return servers.sorted { $0.address < $1.address }.filter { seen.insert($0.address).inserted }
    }

    /// The host and port to check for local network access before connecting to a typed or saved address; nil for an
    /// address on the internet (and for one the client would refuse).
    public static func localTarget(_ address: String) -> (host: String, port: Int)? {
        let text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let components = URLComponents(string: text.contains("://") ? text : "https://\(text)"),
              let host = components.host, !host.isEmpty, TuvimaAPIClient.isLocalHost(host.lowercased()) else { return nil }
        let port = components.port ?? (components.scheme?.lowercased() == "http" ? 80 : 443)
        guard (1...65535).contains(port) else { return nil }
        return (host, port)
    }
}

/// What the search is showing.
public enum ServerSearchState: Equatable, Sendable {
    case idle, searching, nothingFound, refused, failed
    case found([DiscoveredServer])
}

public enum ServerSearchEvent: Equatable, Sendable {
    case started
    /// The browser is allowed to look.
    case ready
    case servers([DiscoveredServer])
    /// The search time passed.
    case timedOut
    case refused, failed, stopped
}

public enum ServerSearch {
    public static func reduce(_ state: ServerSearchState, _ event: ServerSearchEvent) -> ServerSearchState {
        switch event {
        case .started: return .searching
        case .stopped: return .idle
        case .refused: return .refused
        case .failed: return .failed
        // Allowed after all (the person answered iOS's question): searching again.
        case .ready: return state == .refused ? .searching : state
        case .servers(let servers):
            if !servers.isEmpty { return .found(ServerDiscoveryRules.list(servers)) }
            // A server that went away leaves an empty list; before the first answer the search just goes on.
            if case .found = state { return .nothingFound }
            return state
        case .timedOut: return state == .searching ? .nothingFound : state
        }
    }
}
