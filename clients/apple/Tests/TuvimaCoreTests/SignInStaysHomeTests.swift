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

    private func pairedClient(protocols: [URLProtocol.Type] = [StubURLProtocol.self]) throws -> TuvimaAPIClient {
        let store = MemoryTokenStore()
        try store.save(
            ClientToken(
                accessToken: "secret", refreshToken: "refresh", expiresAt: Date().addingTimeInterval(3600),
                scope: "library.read", deviceID: UUID(), profileID: UUID()
            ),
            for: origin
        )
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = protocols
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

    func testARedirectOffTheServerIsFollowedWithoutTheSignIn() async throws {
        let api = try pairedClient(protocols: [RedirectingStub.self])
        RedirectingStub.seen = []
        _ = try await api.fetchData(path: "/api/v1/stream/a/cover")
        XCTAssertEqual(RedirectingStub.seen.map { $0.url?.host }, ["localhost", "images.example.com"])
        XCTAssertEqual(RedirectingStub.seen.first?.value(forHTTPHeaderField: "Authorization"), "Bearer secret")
        XCTAssertNil(RedirectingStub.seen.last?.value(forHTTPHeaderField: "Authorization"))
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

/// A server that answers the first read with a redirect to another host, still carrying the headers it was given.
private final class RedirectingStub: URLProtocol {
    nonisolated(unsafe) static var seen: [URLRequest] = []

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}

    override func startLoading() {
        Self.seen.append(request)
        guard let url = request.url else { return }
        if url.host == "localhost" {
            var next = request
            next.url = URL(string: "https://images.example.com/still.jpg")
            let answer = HTTPURLResponse(url: url, statusCode: 302, httpVersion: nil, headerFields: nil)!
            client?.urlProtocol(self, wasRedirectedTo: next, redirectResponse: answer)
            client?.urlProtocolDidFinishLoading(self)
        } else {
            let answer = HTTPURLResponse(url: url, statusCode: 200, httpVersion: nil, headerFields: nil)!
            client?.urlProtocol(self, didReceive: answer, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: Data("x".utf8))
            client?.urlProtocolDidFinishLoading(self)
        }
    }
}
