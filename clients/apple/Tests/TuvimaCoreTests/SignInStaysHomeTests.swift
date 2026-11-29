import XCTest
@testable import TuvimaCore

/// The sign-in goes only to the person's own server, and only a real home-network address may skip encryption.
final class SignInStaysHomeTests: XCTestCase {
    private let origin = URL(string: "http://localhost:5016")!

    override func setUp() {
        super.setUp()
        StubURLProtocol.seen = []
        StubURLProtocol.handler = { _ in (200, "x") }
    }

    override func tearDown() {
        StubURLProtocol.handler = nil
        super.tearDown()
    }

    private func pairedClient() throws -> TuvimaAPIClient {
        let store = MemoryTokenStore()
        try store.save(
            ClientToken(
                accessToken: "secret", refreshToken: "refresh", expiresAt: Date().addingTimeInterval(3600),
                scope: "library.read", deviceID: UUID(), profileID: UUID()
            ),
            for: origin
        )
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [StubURLProtocol.self]
        return try TuvimaAPIClient(
            serverAddress: origin.absoluteString, clientVersion: "test", deviceName: "Test phone", store: store,
            session: URLSession(configuration: configuration)
        )
    }

    func testAPictureFromTheServerCarriesTheSignIn() async throws {
        let api = try pairedClient()
        _ = try await api.fetchData(path: "/api/v1/stream/a/cover")
        XCTAssertEqual(StubURLProtocol.seen.last?.value(forHTTPHeaderField: "Authorization"), "Bearer secret")
    }

    func testAPictureFromAnotherHostIsAskedForWithoutIt() async throws {
        let api = try pairedClient()
        for path in [
            "https://images.example.com/still.jpg", "//images.example.com/still.jpg",
            "http://localhost:9999/still.jpg", "https://localhost:5016/still.jpg",
        ] {
            _ = try await api.fetchData(path: path)
            let sent = try XCTUnwrap(StubURLProtocol.seen.last)
            XCTAssertNil(sent.value(forHTTPHeaderField: "Authorization"), path)
        }
    }

    func testAPreparedRequestForAnotherHostHasNoSignIn() async throws {
        let api = try pairedClient()
        let own = try await api.authorizedRequest(path: "/api/v1/stream/a")
        XCTAssertEqual(own.value(forHTTPHeaderField: "Authorization"), "Bearer secret")
        let other = try await api.authorizedRequest(path: "https://cdn.example.com/film.mp4")
        XCTAssertNil(other.value(forHTTPHeaderField: "Authorization"))
    }

    func testOnlyRealHomeNetworkAddressesMaySkipEncryption() {
        for host in ["localhost", "library.local", "Library.LOCAL", "10.0.0.5", "192.168.1.20", "172.16.0.1", "172.31.255.254"] {
            XCTAssertTrue(TuvimaAPIClient.isLocalHost(host), host)
        }
        for host in [
            "10.attacker.example", "192.168.evil.net", "10.0.0.5.example.com", "172.16.example.com", "172.32.0.1",
            "11.0.0.1", "192.169.0.1", "010.0.0.1", "10.0.0.256", "10.0.0", "10..0.1", "example.com",
        ] {
            XCTAssertFalse(TuvimaAPIClient.isLocalHost(host), host)
        }
    }

    func testAnInternetNameThatLooksLocalIsRefusedWithoutEncryption() {
        XCTAssertThrowsError(
            try TuvimaAPIClient(
                serverAddress: "http://192.168.evil.net", clientVersion: "1", deviceName: "x", store: MemoryTokenStore()
            )
        )
    }
}
