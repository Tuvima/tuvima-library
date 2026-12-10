import Combine
import SwiftUI
import TuvimaCore
import UIKit

/// A page above Home.
enum TVRoute: Hashable {
    case lane(String)
    case search(String)
    case detail(TVDetailTarget)
    case collection(id: UUID, name: String, kind: String)
    case universe(qid: String)
    case photos([ViewItem], Int)
    case settings
}

/// The paired server, connecting and pairing, the pages the person is on and the player.
@MainActor
final class TVAppModel: ObservableObject {
    enum Phase {
        case server
        case loading(String)
        case pairing(PairingSession)
        case ready
        case error(String)
    }

    @Published private(set) var phase = Phase.server
    @Published var path: [TVRoute] = []
    @Published private(set) var player: TVPlayerController?
    /// The Watch Together room of the connected server: the invitations waiting and the room this television is in.
    @Published private(set) var together: WatchTogetherRoom?
    /// The room's chat, read only on a television (spec watch-together-v5, WP10).
    private(set) var togetherChat: WatchTogetherChat?
    /// tvOS refused local network access to the typed or saved address.
    @Published private(set) var localNetworkRefused = false
    /// Counts connections, so a page loads again after one.
    @Published private(set) var revision = 0
    private(set) var api: TuvimaAPIClient?

    private var task: Task<Void, Never>?
    private let probe = LocalNetworkProbe()
    private var started = false

    private static let serverKey = "tuvima.tv.server"
    private static let photosKey = "tuvima.tv.photos"

    var savedServer: String? { UserDefaults.standard.string(forKey: Self.serverKey) }
    var photosOptIn: Bool { UserDefaults.standard.bool(forKey: Self.photosKey) }

    func start() {
        guard !started else { return }
        started = true
        if let address = savedServer { connect(address) }
    }

    func connect(_ address: String, photos: Bool) {
        UserDefaults.standard.set(photos, forKey: Self.photosKey)
        connect(address)
    }

    private func connect(_ address: String) {
        probe.cancel()
        task?.cancel()
        closePlayer()
        path = []
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.0"
        let client: TuvimaAPIClient
        do {
            client = try TuvimaAPIClient(
                serverAddress: address,
                clientID: TuvimaAPIClient.televisionClientID,
                clientName: "Library for Apple TV",
                clientVersion: version,
                deviceName: UIDevice.current.name,
                deviceClass: TuvimaAPIClient.televisionDeviceClass,
                // The Engine revoked this device: its tokens are already cleared, so connect again, which lands on the
                // pairing screen.
                onSessionRevoked: { [weak self] in
                    Task { @MainActor in self?.sessionRevoked() }
                }
            )
        } catch {
            phase = .error(error.localizedDescription)
            return
        }
        api = client
        let room = WatchTogetherRoom(api: WatchTogetherEngine(api: client), activeProfileID: { [weak client] in await client?.currentProfileID })
        together = room
        // The chat pass is kept in memory only, and Tuvima ID's address for the device sign-in comes from the Engine's chat status (see TuvimaIDChatConfiguration).
        togetherChat = WatchTogetherChat(
            api: WatchTogetherChatEngine(api: client), passes: TuvimaIDChatPass(configuration: nil), room: room, canWrite: false
        )
        UserDefaults.standard.set(address, forKey: Self.serverKey)
        guard let target = ServerDiscoveryRules.localTarget(address) else {
            localNetworkRefused = false
            return reach(client)
        }
        // A refused local request would wait for a connection that never comes, so the permission is checked first.
        phase = .loading(TVWords.connecting)
        probe.start(host: target.host, port: target.port) { [weak self] answer in
            guard let self else { return }
            switch answer {
            case .refused:
                self.localNetworkRefused = true
                self.phase = .server
            case .proceed:
                self.localNetworkRefused = false
                self.reach(client)
            }
        }
    }

    private func reach(_ client: TuvimaAPIClient) {
        task?.cancel()
        phase = .loading(TVWords.connecting)
        task = Task {
            do {
                _ = try await client.discoverServer()
                if await client.isPaired {
                    ready()
                } else {
                    let pairing = try await client.beginPairing(
                        scopes: PhotoScopes.requested(baseScopes: TVWords.scopes, includePhotos: photosOptIn)
                    )
                    guard !Task.isCancelled else { return }
                    phase = .pairing(pairing)
                    await poll(client, pairing)
                }
            } catch {
                if !Task.isCancelled { phase = .error(tvMessage(error)) }
            }
        }
    }

    private func poll(_ client: TuvimaAPIClient, _ pairing: PairingSession) async {
        var interval = pairing.interval
        let deadline = Date().addingTimeInterval(TimeInterval(pairing.expiresIn))
        while Date() < deadline {
            try? await Task.sleep(for: .seconds(max(1, interval)))
            if Task.isCancelled { return }
            do {
                switch try await client.pollPairing(pairing) {
                case .authorized:
                    ready()
                    return
                case .pending(let next):
                    interval = next
                case let .failed(code, description):
                    phase = .error(description ?? code)
                    return
                }
            } catch {
                if !Task.isCancelled { phase = .error(tvMessage(error)) }
                return
            }
        }
        phase = .error(TVWords.pairExpired)
    }

    private func ready() {
        revision += 1
        phase = .ready
    }

    func retryIfRefused() {
        if localNetworkRefused, let address = savedServer { connect(address) }
    }

    /// "Connect again": forgets the sign-in and goes back to the address.
    func connectAgain() {
        probe.cancel()
        task?.cancel()
        closePlayer()
        let current = api
        Task { await current?.signOut() }
        api = nil
        letGoOfChat()
        together = nil
        path = []
        localNetworkRefused = false
        phase = .server
    }

    /// "Use another address": stops trying this one and goes back to the address screen, keeping any sign-in.
    func chooseAddress() {
        probe.cancel()
        task?.cancel()
        api = nil
        letGoOfChat()
        together = nil
        localNetworkRefused = false
        phase = .server
    }

    /// The chat and its pass belong to the person that was signed in: they are dropped with the server.
    private func letGoOfChat() {
        togetherChat?.reset()
        togetherChat = nil
    }

    private func sessionRevoked() {
        guard api != nil else { return }
        if let address = savedServer { connect(address) } else { connectAgain() }
    }

    func play(_ request: TVPlayRequest) {
        guard let api, player == nil else { return }
        player = TVPlayerController(api: api, request: request) { [weak self] in self?.closePlayer() }
    }

    /// Joins the room an invitation names and opens its title; the player then keeps itself in step with the room.
    func joinTogether(_ invite: WatchTogetherInvite) async {
        guard let room = together, player == nil else { return }
        let call = await room.join(invite)
        guard case .ok(let session) = call else { return }
        let workID = session.workID ?? invite.workID
        let name = await togetherTitle(workID: workID)
        // The room may have ended, or this television moved on, while the title was being named.
        guard let api, player == nil, room.state.inSession else { return }
        let request = TVPlayRequest(
            assetID: session.assetID,
            title: name ?? WatchTogetherWording.fallbackTitle,
            entityType: "work",
            entityID: workID ?? session.assetID
        )
        player = TVPlayerController(api: api, request: request, room: room, chat: togetherChat) { [weak self] in self?.closePlayer() }
    }

    /// The name of a room's title from its page, or nil when the server cannot give it quickly (the generic line stands).
    func togetherTitle(workID: UUID?) async -> String? {
        guard let id = WatchTogetherIDs.real(workID), let api else { return nil }
        return await briefly(seconds: 1.5) { () async throws -> String in
            try TVDetail.parse(try await api.fetchData(path: ClientRoutes.details(entityType: "work", id: id))).page.title
        }
    }

    func closePlayer() {
        player?.close()
        player = nil
    }
}

func tvMessage(_ error: Error) -> String {
    if case TuvimaClientError.photoAccessDenied = error { return photoAccessDeniedMessage }
    return error.localizedDescription
}
