import Combine
import dnssd
import Network
import TuvimaCore

// Finding the server on the home network and noticing when iOS refuses local network access. The rules and words are in
// `Shared/ServerDiscoveryLogic.swift`. Everything here runs on the main queue. iOS asks its local network question the
// first time one of these is started.

/// "Find my server on this network": browses for `_tuvima._tcp` and resolves each result to its host name and port.
@MainActor
final class ServerFinder: ObservableObject {
    @Published private(set) var state = ServerSearchState.idle

    private var browser: NWBrowser?
    private var resolvers: [String: ServiceResolver] = [:]
    private var servers: [String: DiscoveredServer] = [:]
    private var timer: Task<Void, Never>?

    func start() {
        cancel()
        apply(.started)
        let browser = NWBrowser(for: .bonjour(type: ServerDiscoveryRules.serviceType, domain: nil), using: NWParameters())
        browser.stateUpdateHandler = { [weak self] state in
            MainActor.assumeIsolated { self?.browserChanged(state) }
        }
        browser.browseResultsChangedHandler = { [weak self] results, _ in
            MainActor.assumeIsolated { self?.resultsChanged(results) }
        }
        self.browser = browser
        browser.start(queue: .main)
        armTimer()
    }

    private func armTimer() {
        timer?.cancel()
        timer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(ServerDiscoveryRules.searchSeconds))
            if !Task.isCancelled { self?.apply(.timedOut) }
        }
    }

    func stop() {
        cancel()
        apply(.stopped)
    }

    private func cancel() {
        timer?.cancel()
        browser?.stateUpdateHandler = nil
        browser?.browseResultsChangedHandler = nil
        browser?.cancel()
        browser = nil
        resolvers.values.forEach { $0.cancel() }
        resolvers = [:]
        servers = [:]
    }

    private func apply(_ event: ServerSearchEvent) {
        state = ServerSearch.reduce(state, event)
    }

    private func browserChanged(_ state: NWBrowser.State) {
        switch state {
        case .ready:
            // Allowed after a refusal: the search gets its full time again, so it can end in "nothing found".
            let wasRefused = self.state == .refused
            apply(.ready)
            if wasRefused { armTimer() }
        case .waiting(let error):
            if isRefusal(error) { apply(.refused) }
        case .failed(let error):
            apply(isRefusal(error) ? .refused : .failed)
        default:
            break
        }
    }

    private func resultsChanged(_ results: Set<NWBrowser.Result>) {
        var present = Set<String>()
        for result in results {
            guard case let .service(name, type, domain, interface) = result.endpoint else { continue }
            let key = "\(name)|\(domain)|\(interface?.index ?? 0)"
            present.insert(key)
            guard resolvers[key] == nil else { continue }
            let resolver = ServiceResolver { [weak self] host, port in
                guard let self, let server = ServerDiscoveryRules.server(name: name, hostTarget: host, port: port) else { return }
                self.servers[key] = server
                self.apply(.servers(Array(self.servers.values)))
            }
            resolvers[key] = resolver
            resolver.start(name: name, type: type, domain: domain, interface: UInt32(interface?.index ?? 0))
        }
        for key in resolvers.keys where !present.contains(key) {
            resolvers.removeValue(forKey: key)?.cancel()
            servers[key] = nil
        }
        apply(.servers(Array(servers.values)))
    }
}

private func isRefusal(_ error: NWError) -> Bool {
    if case .dns(let code) = error { return code == ServerDiscoveryRules.policyDeniedCode }
    return false
}

/// Asks Bonjour for one service's host name and port (its SRV record). The name is kept, not an address, so the saved
/// server still works when the router gives the computer a new address.
@MainActor
private final class ServiceResolver {
    private var reference: DNSServiceRef?
    private let found: (String, Int) -> Void

    init(found: @escaping (String, Int) -> Void) {
        self.found = found
    }

    func start(name: String, type: String, domain: String, interface: UInt32) {
        // The context is not retained: `cancel()` always runs before this object is let go.
        let context = Unmanaged.passUnretained(self).toOpaque()
        let callback: DNSServiceResolveReply = { _, _, _, error, _, hostTarget, port, _, _, context in
            guard error == kDNSServiceErr_NoError, let hostTarget, let context else { return }
            let host = String(cString: hostTarget)
            let number = Int(UInt16(bigEndian: port))
            MainActor.assumeIsolated {
                Unmanaged<ServiceResolver>.fromOpaque(context).takeUnretainedValue().found(host, number)
            }
        }
        guard DNSServiceResolve(&reference, 0, interface, name, type, domain, callback, context) == kDNSServiceErr_NoError,
              let reference else { return }
        DNSServiceSetDispatchQueue(reference, .main)
    }

    func cancel() {
        if let reference { DNSServiceRefDeallocate(reference) }
        reference = nil
    }
}

/// Opens a connection to a typed or saved local address only to learn whether iOS refuses it. Nothing is sent.
@MainActor
final class LocalNetworkProbe {
    enum Answer {
        /// Local network access is refused (or iOS is still asking): the probe keeps watching.
        case refused
        /// Go on and connect: reached, or not reached for another reason that the request itself will report.
        case proceed
    }

    private var connection: NWConnection?
    private var timer: Task<Void, Never>?
    private var report: ((Answer) -> Void)?

    func start(host: String, port: Int, report: @escaping (Answer) -> Void) {
        cancel()
        guard let number = NWEndpoint.Port(rawValue: UInt16(port)) else { return report(.proceed) }
        self.report = report
        let connection = NWConnection(host: NWEndpoint.Host(host), port: number, using: .tcp)
        connection.stateUpdateHandler = { [weak self] state in
            MainActor.assumeIsolated { self?.changed(state) }
        }
        self.connection = connection
        connection.start(queue: .main)
        timer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(5))
            if !Task.isCancelled { self?.finish() }
        }
    }

    func cancel() {
        timer?.cancel()
        connection?.stateUpdateHandler = nil
        connection?.cancel()
        connection = nil
        report = nil
    }

    private func changed(_ state: NWConnection.State) {
        switch state {
        case .ready, .failed:
            finish()
        case .waiting(let error):
            if connection?.currentPath?.unsatisfiedReason == .localNetworkDenied || isRefusal(error) {
                timer?.cancel()
                report?(.refused)
            }
        default:
            break
        }
    }

    private func finish() {
        let report = self.report
        cancel()
        report?(.proceed)
    }
}
