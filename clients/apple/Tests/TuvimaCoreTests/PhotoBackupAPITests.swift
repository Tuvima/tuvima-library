import XCTest
@testable import TuvimaCore

final class PhotoBackupAPITests: XCTestCase {
    func testBackupUsesDeviceTokenButNeverSwitchesTheBrowsingProfile() async throws {
        let origin = URL(string: "https://library.example")!
        let device = UUID()
        let viewer = UUID()
        let owner = UUID()
        let session = UUID()
        let digest = String(repeating: "a", count: 64)
        let store = MemoryTokenStore()
        try store.save(ClientToken(accessToken: "phone-access", refreshToken: "phone-refresh",
                                   expiresAt: Date().addingTimeInterval(3600), scope: "view.upload",
                                   deviceID: device, profileID: viewer), for: origin)
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [StubURLProtocol.self]
        let client = try TuvimaAPIClient(serverAddress: origin.absoluteString, clientVersion: "test",
                                          deviceName: "Phone", store: store, session: URLSession(configuration: configuration))
        StubURLProtocol.seen = []
        defer { StubURLProtocol.handler = nil }
        StubURLProtocol.handler = { request in
            switch (request.httpMethod, request.url?.path) {
            case ("GET", "/api/v1/view/backup"), ("PUT", "/api/v1/view/backup"):
                let confirmed = request.httpMethod == "PUT"
                return (200, """
                {"device_id":"\(device)","profile_id":"\(owner)","profiles":[{"profile_id":"\(owner)",
                "display_name":"Sam","requires_pin":true,"is_kids":false,"is_active":false}],
                "revision":\(confirmed ? 2 : 1),"confirmed":\(confirmed)}
                """)
            case ("POST", "/api/v1/view/transfers"):
                return (200, """
                {"id":"\(session)","offset":42,"complete":false}
                """)
            case ("POST", "/api/v1/view/transfers/\(session.uuidString)/complete"):
                return (200, """
                {"id":"\(session)","offset":100,"complete":true,"sha256":"\(digest)","result":{"item_id":"\(UUID())","outcome":"filed"}}
                """)
            default: return (404, "{}")
            }
        }
        let initial = try await client.backupState()
        XCTAssertNil(initial.binding(origin: origin))
        let confirmed = try await client.confirmBackup(owner: owner, revision: initial.revision, pin: "9876")
        let binding = try XCTUnwrap(confirmed.binding(origin: origin))
        XCTAssertEqual(binding.owner, owner)
        XCTAssertEqual(binding.revision, 2)
        let progress = try await client.resumeBackup(binding: binding, name: "original.heic", size: 100,
                                                     sha256: digest)
        let chunk = try await client.backupChunkRequest(progress, wifiOnly: true)
        XCTAssertEqual(chunk.httpMethod, "PUT")
        XCTAssertEqual(chunk.url?.query, "offset=42")
        XCTAssertFalse(chunk.allowsCellularAccess)
        XCTAssertFalse(chunk.allowsExpensiveNetworkAccess)
        XCTAssertFalse(chunk.allowsConstrainedNetworkAccess)
        let receipt = try await client.finishBackup(progress.id)
        try receipt.validate(size: 100, digest: digest, session: session, expected: 100)
        let current = await client.currentProfileID
        XCTAssertEqual(current, viewer)
        XCTAssertEqual(StubURLProtocol.seen.count, 4)
        for request in StubURLProtocol.seen + [chunk] {
            XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer phone-access")
            let address = try XCTUnwrap(request.url)
            XCTAssertTrue(TuvimaAPIClient.isOwnServer(address, origin: origin))
            XCTAssertFalse(address.absoluteString.contains("9876"))
            XCTAssertFalse(address.absoluteString.contains(device.uuidString))
            XCTAssertFalse(address.absoluteString.contains("phone-access"))
        }
    }
}
