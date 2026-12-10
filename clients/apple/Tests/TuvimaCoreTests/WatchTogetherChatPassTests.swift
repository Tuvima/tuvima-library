import XCTest
@testable import TuvimaCore

/// The chat pass and the device sign-in (contract 14.4, spec watch-together-v5 D37 and D38), against a hand-written Tuvima ID.
@MainActor
final class WatchTogetherChatPassTests: XCTestCase {
    private var clock: Int64 = 1_000_000_000

    /// A stand-in for Tuvima ID: the discovery document, the device code and the token answers, one per poll.
    private final class FakeID: ChatHTTP, @unchecked Sendable {
        var tokenAnswers: [(status: Int, body: String)] = []
        private(set) var requests: [(url: String, body: String)] = []
        var discovery = #"{"device_authorization_endpoint":"https://id.example/connect/device","token_endpoint":"https://id.example/connect/token"}"#

        func send(_ request: URLRequest) async throws -> (data: Data, status: Int) {
            let url = request.url?.absoluteString ?? ""
            requests.append((url, String(decoding: request.httpBody ?? Data(), as: UTF8.self)))
            switch url {
            case "https://id.example/.well-known/openid-configuration":
                return (Data(discovery.utf8), 200)
            case "https://id.example/connect/device":
                return (Data(#"{"device_code":"dc","user_code":"KQ7M-4TXD","verification_uri":"https://id.example/link","verification_uri_complete":"https://id.example/link?c=KQ7M-4TXD","expires_in":600,"interval":5}"#.utf8), 200)
            case "https://id.example/connect/token":
                let pending: (status: Int, body: String) = (status: 400, body: #"{"error":"authorization_pending"}"#)
                let answer = tokenAnswers.isEmpty ? pending : tokenAnswers.removeFirst()
                return (Data(answer.body.utf8), answer.status)
            default:
                return (Data(), 404)
            }
        }
    }

    private let id = FakeID()
    private var waits: [Int64] = []

    private func makePass(_ configuration: TuvimaIDChatConfiguration? = TuvimaIDChatConfiguration(idBase: URL(string: "https://id.example/")!, clientID: "library-app")) -> TuvimaIDChatPass {
        TuvimaIDChatPass(configuration: configuration, http: id, nowMs: { self.clock }, sleep: { ms in
            self.waits.append(ms)
            self.clock += ms
        })
    }

    func testThePassLastsSixHoursFromWhenItWasGivenAndIsHeldInMemoryOnly() {
        let pass = makePass()
        XCTAssertNil(pass.heldPass())
        pass.accept(pass: "p")
        XCTAssertEqual(pass.heldPass(), "p")
        XCTAssertTrue(pass.hadPass)
        clock += 6 * 60 * 60 * 1000 - 1
        XCTAssertEqual(pass.heldPass(), "p")
        clock += 1
        XCTAssertNil(pass.heldPass(), "the pass ended")
        XCTAssertTrue(pass.hadPass, "and the chat can tell it ended rather than never was")
    }

    func testForgettingDropsThePassAndTheMemoryOfIt() {
        let pass = makePass()
        pass.accept(pass: "p")
        pass.forget()
        XCTAssertNil(pass.heldPass())
        XCTAssertFalse(pass.hadPass)
    }

    func testTheSignInAsksForChatOnlyAndShowsTheCodeTheContractDescribes() async {
        let pass = makePass()
        let begin = await pass.beginSignIn()
        guard case .code(let code) = begin else { return XCTFail("expected a code") }
        XCTAssertEqual(code.userCode, "KQ7M-4TXD")
        XCTAssertEqual(code.verificationURI, "https://id.example/link")
        XCTAssertEqual(code.intervalSeconds, 5)
        let asked = id.requests.first { $0.url.hasSuffix("/connect/device") }
        XCTAssertEqual(asked?.body, "client_id=library-app&scope=rooms")
        XCTAssertFalse(asked?.body.contains("openid") ?? true, "chat only: no ID token, signed in to no server")
    }

    func testApprovalGivesThePassAfterPendingAnswersAndASlowDown() async {
        id.tokenAnswers = [(400, #"{"error":"authorization_pending"}"#), (400, #"{"error":"slow_down"}"#), (200, #"{"access_token":"chat-pass","expires_in":21600,"token_type":"Bearer"}"#)]
        let pass = makePass()
        guard case .code(let code) = await pass.beginSignIn() else { return XCTFail("expected a code") }
        let outcome = await pass.waitForApproval(code)
        XCTAssertEqual(outcome, .approved)
        XCTAssertEqual(pass.heldPass(), "chat-pass")
        XCTAssertEqual(waits, [5_000, 5_000, 10_000], "slow_down adds five seconds")
        let polled = id.requests.last { $0.url.hasSuffix("/connect/token") }
        XCTAssertTrue(polled?.body.contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code") ?? false)
        XCTAssertTrue(polled?.body.contains("device_code=dc") ?? false)
    }

    func testADeniedAndAnExpiredCodeEndTheSignInWithNoPass() async {
        let pass = makePass()
        guard case .code(let code) = await pass.beginSignIn() else { return XCTFail("expected a code") }
        id.tokenAnswers = [(400, #"{"error":"access_denied"}"#)]
        let denied = await pass.waitForApproval(code)
        XCTAssertEqual(denied, .denied)
        id.tokenAnswers = [(400, #"{"error":"expired_token"}"#)]
        let expired = await pass.waitForApproval(code)
        XCTAssertEqual(expired, .expired)
        XCTAssertNil(pass.heldPass())
    }

    func testACodeNobodyApprovesInItsLifetimeExpires() async {
        let pass = makePass()
        let code = ChatDeviceCode(deviceCode: "dc", userCode: "A", verificationURI: "https://id.example/link", expiresInSeconds: 12, intervalSeconds: 5)
        _ = await pass.beginSignIn()
        let outcome = await pass.waitForApproval(code)
        XCTAssertEqual(outcome, .expired)
    }

    func testWithoutAnAddressForTuvimaIDTheSignInIsUnavailableAndNothingIsSent() async {
        let pass = makePass(nil)
        let begin = await pass.beginSignIn()
        XCTAssertEqual(begin, .unavailable)
        XCTAssertTrue(id.requests.isEmpty)
    }

    func testAnAddressTheEngineGaveLaterSwitchesTheSignInOn() async {
        let pass = makePass(nil)
        pass.learnTuvimaID(TuvimaIDChatConfiguration(idBase: URL(string: "https://id.example/")!, clientID: "library-app"))
        guard case .code(let code) = await pass.beginSignIn() else { return XCTFail("expected a code") }
        XCTAssertEqual(code.userCode, "KQ7M-4TXD")
        XCTAssertEqual(id.requests.first { $0.url.hasSuffix("/connect/device") }?.body, "client_id=library-app&scope=rooms")
    }

    func testEndpointsOnAnotherSiteAreNotTrusted() async {
        id.discovery = #"{"device_authorization_endpoint":"https://evil.example/connect/device","token_endpoint":"https://id.example/connect/token"}"#
        let pass = makePass()
        let begin = await pass.beginSignIn()
        XCTAssertEqual(begin, .unavailable)
    }
}
