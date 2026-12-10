import Foundation
import TuvimaCore
import UIKit

struct NativeDetailLink: Equatable {
    let entityType: String
    let id: UUID
}

@MainActor
final class AppEnvironment: ObservableObject {
    static let shared = AppEnvironment()

    @Published private(set) var api: TuvimaAPIClient?
    @Published private(set) var pendingDetail: NativeDetailLink?
    /// The Watch Together room of the connected server: invitations waiting and the room this device is in.
    @Published private(set) var together: WatchTogetherRoom?
    /// Bumped after a profile switch so the shell and its pages load again for the new person.
    @Published private(set) var sessionRevision = 0
    let playback = PlaybackCoordinator()
    let downloads = OfflineDownloadManager()
    let saved = SavedStore()

    private init() {
        playback.attachOffline(downloads)
        if let address = UserDefaults.standard.string(forKey: "tuvima.server") {
            _ = try? connect(address)
        }
    }

    var serverAddress: String { UserDefaults.standard.string(forKey: "tuvima.server") ?? "" }

    @discardableResult
    func connect(_ address: String) throws -> TuvimaAPIClient {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.0"
        let value = try TuvimaAPIClient(
            serverAddress: address,
            clientVersion: version,
            deviceName: UIDevice.current.name,
            onSessionRevoked: { [weak self] in
                Task { @MainActor in self?.sessionRevoked() }
            }
        )
        UserDefaults.standard.set(address, forKey: "tuvima.server")
        api = value
        playback.attach(value)
        downloads.attach(value)
        saved.attach(value)
        let room = WatchTogetherRoom(api: WatchTogetherEngine(api: value), activeProfileID: { [weak value] in await value?.currentProfileID })
        together = room
        playback.attachTogether(room)
        return value
    }

    /// Forgets the server on this device without telling it.
    func disconnect() {
        playback.stop(tellServer: false)
        let current = api
        Task { await current?.signOut() }
        downloads.clearAll()
        saved.reset()
        letGoOfTogether()
        api = nil
        UserDefaults.standard.removeObject(forKey: "tuvima.server")
    }

    /// Removes this device on the server, then forgets it here. If the server cannot be reached the device is
    /// still signed out locally and can be removed from the Dashboard's device list.
    func signOut() async {
        playback.stop()
        let current = api
        if let current {
            try? await current.revokeCurrentDevice()
            await current.signOut()
        }
        downloads.clearAll()
        saved.reset()
        letGoOfTogether()
        api = nil
        UserDefaults.standard.removeObject(forKey: "tuvima.server")
    }

    /// The Engine refused to refresh this device's sign-in (the device was revoked or its grant changed). The client has
    /// already cleared its tokens; like a sign-out, this removes every download and unsent record and returns to pairing.
    func sessionRevoked() {
        guard api != nil else { return }
        playback.stop(tellServer: false)
        downloads.clearAll()
        saved.reset()
        letGoOfTogether()
        api = nil
        UserDefaults.standard.removeObject(forKey: "tuvima.server")
    }

    /// The room belongs to the server and the person that were signed in: it is forgotten, and the Engine drops a silent member itself.
    private func letGoOfTogether() {
        playback.attachTogether(nil)
        together = nil
    }

    /// Called after the app switched to another person: stops playback and reloads the screens.
    func profileSwitched() {
        playback.stop(tellServer: false)
        downloads.profileChanged()
        saved.reset()
        sessionRevision += 1
    }

    func handleDeepLink(_ url: URL) {
        guard url.scheme == "tuvima" else { return }
        if url.host == "play", let id = url.pathComponents.dropFirst().first.flatMap(UUID.init(uuidString:)) {
            playback.play(assetID: id, title: "Library")
        } else if url.host == "details" {
            let parts = Array(url.pathComponents.dropFirst())
            if parts.count >= 2, let id = UUID(uuidString: parts[1]) {
                pendingDetail = NativeDetailLink(entityType: parts[0], id: id)
            }
        }
    }

    func consumePendingDetail() -> NativeDetailLink? {
        defer { pendingDetail = nil }
        return pendingDetail
    }
}
