import SwiftUI
import TuvimaCore

/// What the app asks for at pairing. Kept outside the main-actor model so views can read the key directly.
enum PairingSettings {
    /// Stored on the device: whether the person ticked "Allow access to my photos and videos" on the server screen.
    static let photosKey = "tuvima.requestPhotos"

    static let backupKey = "tuvima.requestUploads"

    /// The app's own scopes. The photo scopes are added only when the person opts in.
    static let baseScopes =
        "library.read artwork.read progress.read progress.write queue.read queue.write playback.read playback.write downloads.read downloads.write"

    static var requestedScopes: String {
        PhotoScopes.requested(
            baseScopes: baseScopes,
            includePhotos: UserDefaults.standard.bool(forKey: photosKey),
            includeUploads: UserDefaults.standard.bool(forKey: backupKey)
        )
    }
}

/// Connecting and pairing: from the server address to a paired device, before the tabs appear.
@MainActor
final class ConnectionModel: ObservableObject {
    enum Phase {
        case server
        case loading(String)
        case pairing(PairingSession)
        case ready
        case error(String)
    }

    @Published var phase: Phase = .server
    /// iOS refused local network access to the typed or saved address (D6).
    @Published private(set) var localNetworkRefused = false
    private var pollTask: Task<Void, Never>?
    private let probe = LocalNetworkProbe()

    func start(environment: AppEnvironment) {
        guard let api = environment.api else { return }
        reach(environment.serverAddress, api)
    }

    func connect(_ address: String, environment: AppEnvironment) {
        do { reach(address, try environment.connect(address)) }
        catch { phase = .error(error.localizedDescription) }
    }

    func cancelPairing() {
        probe.cancel()
        pollTask?.cancel()
        localNetworkRefused = false
        phase = .server
    }

    /// The person came back to the app, perhaps from Settings or from iOS's question: try the refused address again.
    func retryIfRefused(environment: AppEnvironment) {
        if localNetworkRefused { start(environment: environment) }
    }

    /// For an address on the home network, first finds out whether iOS lets the app reach it: a refused request would
    /// otherwise wait for a connection that never comes.
    private func reach(_ address: String, _ api: TuvimaAPIClient) {
        probe.cancel()
        pollTask?.cancel()
        guard let target = ServerDiscoveryRules.localTarget(address) else {
            localNetworkRefused = false
            return connect(api)
        }
        phase = .loading("Connecting…")
        probe.start(host: target.host, port: target.port) { [weak self] answer in
            guard let self else { return }
            switch answer {
            case .refused:
                self.localNetworkRefused = true
                self.phase = .server
            case .proceed:
                self.localNetworkRefused = false
                self.connect(api)
            }
        }
    }

    private func connect(_ api: TuvimaAPIClient) {
        pollTask?.cancel()
        phase = .loading("Connecting…")
        pollTask = Task {
            do {
                _ = try await api.discoverServer()
                if await api.isPaired {
                    phase = .ready
                } else {
                    let pairing = try await api.beginPairing(scopes: PairingSettings.requestedScopes)
                    phase = .pairing(pairing)
                    await poll(api, pairing)
                }
            } catch {
                if !isCancellation(error) { phase = .error(error.localizedDescription) }
            }
        }
    }

    private func poll(_ api: TuvimaAPIClient, _ pairing: PairingSession) async {
        var interval = pairing.interval
        let deadline = Date().addingTimeInterval(TimeInterval(pairing.expiresIn))
        while Date() < deadline {
            try? await Task.sleep(for: .seconds(interval))
            if Task.isCancelled { return }
            do {
                switch try await api.pollPairing(pairing) {
                case .authorized:
                    phase = .ready
                    return
                case .pending(let next):
                    interval = next
                case let .failed(_, description):
                    phase = .error(description ?? "Pairing failed.")
                    return
                }
            } catch {
                if !isCancellation(error) { phase = .error(error.localizedDescription) }
                return
            }
        }
        phase = .error("The pairing code expired.")
    }
}
