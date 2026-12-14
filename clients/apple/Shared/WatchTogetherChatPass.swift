import Foundation

// The chat pass (self-hosted apps contract 14.4; spec watch-together-v5 D37 and D38). The pass is a bearer secret from Tuvima ID, good for
// 6 hours with no renewal. It is held in memory only: never written to disk, never logged, never sent anywhere except the first frame of
// the room connection. When it ends mid-film the chat shows one quiet line and playback goes on.
//
// An app that is signed in with Tuvima ID (the Engine's chat status says so by not saying "hidden") but holds no pass signs in for chat
// itself with the device flow (RFC 8628, contract 14.4 "Or the app signs in for chat itself"): it asks Tuvima ID for a short code, the
// person approves it at Tuvima ID, and the token that comes back is the pass. The code is shown large (a television is read from the sofa).
// A locally signed-in app never reaches this: its chat status is "hidden" and nothing about chat is drawn.

/// What Tuvima ID gives for a device sign-in (RFC 8628): the short code to show, where to approve it, and how long and how often to ask.
public struct ChatDeviceCode: Equatable, Sendable {
    public let deviceCode: String
    /// The short code the person approves, for example `KQ7M-4TXD`.
    public let userCode: String
    /// Where the person approves it (`{ID}link`).
    public let verificationURI: String
    public let verificationURIComplete: String?
    public let expiresInSeconds: Int
    public let intervalSeconds: Int

    public init(
        deviceCode: String, userCode: String, verificationURI: String, verificationURIComplete: String? = nil,
        expiresInSeconds: Int = 600, intervalSeconds: Int = 5
    ) {
        self.deviceCode = deviceCode
        self.userCode = userCode
        self.verificationURI = verificationURI
        self.verificationURIComplete = verificationURIComplete
        self.expiresInSeconds = expiresInSeconds
        self.intervalSeconds = intervalSeconds
    }
}

public enum ChatSignInBegin: Equatable, Sendable {
    case code(ChatDeviceCode)
    /// Tuvima ID cannot be asked (or this app has no address for it).
    case unavailable
}

public enum ChatSignInOutcome: Equatable, Sendable {
    case approved
    case denied
    case expired
    case unavailable
    case cancelled
}

/// What the chat asks of the pass. The real one is `TuvimaIDChatPass`; tests use a hand-written stand-in.
@MainActor
public protocol ChatPassProviding: AnyObject {
    /// The pass while it is good, else nil (none held, or it ended).
    func heldPass() -> String?
    /// A pass was held at some point in this run of the app. A pass that was held and is gone means it ended (D37).
    var hadPass: Bool { get }
    func beginSignIn() async -> ChatSignInBegin
    /// Waits for the person to approve the code. Returns once there is a pass, or why there will not be one.
    func waitForApproval(_ code: ChatDeviceCode) async -> ChatSignInOutcome
    /// Drops the pass (the person signed out or switched profile).
    func forget()
    /// The Engine's chat status told the app where Tuvima ID is and which client the code is for (spec D38).
    func learnTuvimaID(_ configuration: TuvimaIDChatConfiguration)
}

extension ChatPassProviding {
    public func learnTuvimaID(_ configuration: TuvimaIDChatConfiguration) {}
}

/// Where Tuvima ID is and which client the app signs in as. The Library's Engine knows both (it links the server to Tuvima ID) and gives them in
/// the chat status; the apps build with none, and chat's device sign-in says "Chat is unavailable" until the status has given them.
public struct TuvimaIDChatConfiguration: Equatable, Sendable {
    /// Tuvima ID's public address with a trailing slash (contract 2); the discovery document is read from it.
    public let idBase: URL
    /// The Library app's own client id at Tuvima ID.
    public let clientID: String

    public init(idBase: URL, clientID: String) {
        self.idBase = idBase
        self.clientID = clientID
    }
}

/// One HTTP call to Tuvima ID, as a protocol so the sign-in can be tested without a network.
public protocol ChatHTTP: Sendable {
    func send(_ request: URLRequest) async throws -> (data: Data, status: Int)
}

/// The real thing: an ephemeral session (no cookies, no cache, nothing kept), and no sign-in of the Library's Engine attached.
public struct URLSessionChatHTTP: ChatHTTP {
    public init() {}

    public func send(_ request: URLRequest) async throws -> (data: Data, status: Int) {
        let session = URLSession(configuration: .ephemeral)
        defer { session.finishTasksAndInvalidate() }
        let (data, response) = try await session.data(for: request)
        return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
    }
}

@MainActor
public final class TuvimaIDChatPass: ChatPassProviding {
    /// A chat pass lasts 6 hours when Tuvima ID does not say.
    public static let defaultLifetimeSeconds = 6 * 60 * 60
    private static let deviceGrant = "urn:ietf:params:oauth:grant-type:device_code"

    private var configuration: TuvimaIDChatConfiguration?
    private let http: any ChatHTTP
    private let nowMs: () -> Int64
    private let sleep: (Int64) async throws -> Void
    private var pass: String?
    private var expiresAtMs: Int64 = 0
    public private(set) var hadPass = false
    private var endpoints: (device: URL, token: URL)?

    public init(
        configuration: TuvimaIDChatConfiguration?,
        http: any ChatHTTP = URLSessionChatHTTP(),
        nowMs: @escaping () -> Int64 = watchTogetherClockMs,
        sleep: @escaping (Int64) async throws -> Void = { try await Task.sleep(nanoseconds: UInt64(max(0, $0)) * 1_000_000) }
    ) {
        self.configuration = configuration
        self.http = http
        self.nowMs = nowMs
        self.sleep = sleep
    }

    public func heldPass() -> String? {
        guard let pass else { return nil }
        if nowMs() >= expiresAtMs {
            self.pass = nil
            return nil
        }
        return pass
    }

    public func forget() {
        pass = nil
        hadPass = false
        expiresAtMs = 0
    }

    /// The latest address and client the Engine's chat status gave. A different one drops the discovery addresses read from the old one.
    public func learnTuvimaID(_ configuration: TuvimaIDChatConfiguration) {
        if self.configuration != configuration { endpoints = nil }
        self.configuration = configuration
    }

    /// Takes a pass in (a test, or any other source that exists later). It ends `lifetimeSeconds` from now.
    public func accept(pass value: String, lifetimeSeconds: Int = TuvimaIDChatPass.defaultLifetimeSeconds) {
        pass = value
        hadPass = true
        expiresAtMs = nowMs() + Int64(max(1, lifetimeSeconds)) * 1000
    }

    // MARK: The device sign-in

    public func beginSignIn() async -> ChatSignInBegin {
        guard let configuration, let found = await discover(configuration) else { return .unavailable }
        var request = URLRequest(url: found.device)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        // Chat only: the scope is `rooms` alone, with no `openid`, so there is no ID token and the app is signed in to no server.
        request.httpBody = Self.form(["client_id": configuration.clientID, "scope": "rooms"])
        guard let answer = try? await http.send(request), (200...299).contains(answer.status),
              let json = (try? JSONSerialization.jsonObject(with: answer.data)) as? [String: Any],
              let deviceCode = json["device_code"] as? String, let userCode = json["user_code"] as? String,
              let address = json["verification_uri"] as? String else { return .unavailable }
        return .code(
            ChatDeviceCode(
                deviceCode: deviceCode, userCode: userCode, verificationURI: address,
                verificationURIComplete: json["verification_uri_complete"] as? String,
                expiresInSeconds: json["expires_in"] as? Int ?? 600, intervalSeconds: max(1, json["interval"] as? Int ?? 5)
            )
        )
    }

    public func waitForApproval(_ code: ChatDeviceCode) async -> ChatSignInOutcome {
        guard let configuration else { return .unavailable }
        let found: (device: URL, token: URL)
        if let known = endpoints {
            found = known
        } else if let discovered = await discover(configuration) {
            found = discovered
        } else {
            return .unavailable
        }
        let deadline = nowMs() + Int64(code.expiresInSeconds) * 1000
        var interval = code.intervalSeconds
        while nowMs() < deadline {
            do { try await sleep(Int64(interval) * 1000) } catch { return .cancelled }
            if Task.isCancelled { return .cancelled }
            var request = URLRequest(url: found.token)
            request.httpMethod = "POST"
            request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
            request.httpBody = Self.form(["grant_type": Self.deviceGrant, "device_code": code.deviceCode, "client_id": configuration.clientID])
            guard let answer = try? await http.send(request) else { return .unavailable }
            let json = (try? JSONSerialization.jsonObject(with: answer.data)) as? [String: Any]
            if (200...299).contains(answer.status) {
                guard let token = json?["access_token"] as? String, !token.isEmpty else { return .unavailable }
                accept(pass: token, lifetimeSeconds: json?["expires_in"] as? Int ?? Self.defaultLifetimeSeconds)
                return .approved
            }
            switch json?["error"] as? String {
            case "authorization_pending": continue
            case "slow_down": interval += 5
            case "access_denied": return .denied
            case "expired_token": return .expired
            default: return .unavailable
            }
        }
        return .expired
    }

    /// Reads the discovery document (contract 2) and keeps the two addresses the sign-in needs. They must be on Tuvima ID's own site.
    private func discover(_ configuration: TuvimaIDChatConfiguration) async -> (device: URL, token: URL)? {
        if let endpoints { return endpoints }
        guard let address = URL(string: ".well-known/openid-configuration", relativeTo: configuration.idBase)?.absoluteURL else { return nil }
        var request = URLRequest(url: address)
        request.httpMethod = "GET"
        guard let answer = try? await http.send(request), (200...299).contains(answer.status),
              let json = (try? JSONSerialization.jsonObject(with: answer.data)) as? [String: Any],
              let device = (json["device_authorization_endpoint"] as? String).flatMap(URL.init(string:)),
              let token = (json["token_endpoint"] as? String).flatMap(URL.init(string:)),
              device.host?.lowercased() == configuration.idBase.host?.lowercased(),
              token.host?.lowercased() == configuration.idBase.host?.lowercased() else { return nil }
        endpoints = (device, token)
        return endpoints
    }

    private static func form(_ fields: [String: String]) -> Data {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        let body = fields.sorted { $0.key < $1.key }.map { key, value in
            "\(key)=\(value.addingPercentEncoding(withAllowedCharacters: allowed) ?? "")"
        }
        return Data(body.joined(separator: "&").utf8)
    }
}
