import XCTest
@testable import TuvimaCore

final class ServerDiscoveryTests: XCTestCase {
    func testTheEnginesAnnouncementBecomesAnAddressTheClientAccepts() throws {
        // What `LocalDiscoveryHostedService` sends: host "<name>.local", the Dashboard's port.
        let server = try XCTUnwrap(ServerDiscoveryRules.server(name: "Tuvima Library", hostTarget: "Tuvima.local.", port: 5016))
        XCTAssertEqual(server.address, "http://tuvima.local:5016")
        XCTAssertEqual(server.host, "tuvima")
        let client = try TuvimaAPIClient(
            serverAddress: server.address, clientVersion: "1", deviceName: "Test", store: MemoryTokenStore()
        )
        XCTAssertEqual(client.origin.absoluteString, "http://tuvima.local:5016")
    }

    func testOnlyALocalNameWithARealPortIsOffered() {
        XCTAssertNil(ServerDiscoveryRules.server(name: "x", hostTarget: "evil.example.com.", port: 5016))
        XCTAssertNil(ServerDiscoveryRules.server(name: "x", hostTarget: ".local.", port: 5016))
        XCTAssertNil(ServerDiscoveryRules.server(name: "x", hostTarget: "a b.local.", port: 5016))
        XCTAssertNil(ServerDiscoveryRules.server(name: "x", hostTarget: "tuvima.local.", port: 0))
        XCTAssertNil(ServerDiscoveryRules.server(name: "x", hostTarget: "tuvima.local.", port: 70_000))
    }

    func testSeveralServersAreListedOnceEachInASteadyOrder() throws {
        let attic = try XCTUnwrap(ServerDiscoveryRules.server(name: "a", hostTarget: "attic.local.", port: 5016))
        let office = try XCTUnwrap(ServerDiscoveryRules.server(name: "o", hostTarget: "office.local.", port: 5016))
        XCTAssertEqual(ServerDiscoveryRules.list([office, attic, office]), [attic, office])
    }

    func testTheSearchStates() throws {
        let found = try XCTUnwrap(ServerDiscoveryRules.server(name: "a", hostTarget: "attic.local.", port: 5016))
        func after(_ events: [ServerSearchEvent]) -> ServerSearchState { events.reduce(.idle, ServerSearch.reduce) }
        XCTAssertEqual(after([.started]), .searching)
        XCTAssertEqual(after([.started, .ready, .servers([])]), .searching)
        XCTAssertEqual(after([.started, .ready, .timedOut]), .nothingFound)
        XCTAssertEqual(after([.started, .servers([found])]), .found([found]))
        XCTAssertEqual(after([.started, .timedOut, .servers([found])]), .found([found]))
        XCTAssertEqual(after([.started, .servers([found]), .timedOut]), .found([found]))
        XCTAssertEqual(after([.started, .servers([found]), .servers([])]), .nothingFound)
        XCTAssertEqual(after([.started, .refused, .timedOut]), .refused)
        XCTAssertEqual(after([.started, .refused, .ready]), .searching)
        XCTAssertEqual(after([.started, .failed]), .failed)
        XCTAssertEqual(after([.started, .stopped]), .idle)
    }

    func testOnlyHomeNetworkAddressesAreCheckedForLocalNetworkAccess() {
        XCTAssertEqual(ServerDiscoveryRules.localTarget("http://192.168.1.20:5016")?.port, 5016)
        XCTAssertEqual(ServerDiscoveryRules.localTarget(" http://Tuvima.local ")?.port, 80)
        XCTAssertEqual(ServerDiscoveryRules.localTarget("10.0.0.4")?.port, 443)
        XCTAssertEqual(ServerDiscoveryRules.localTarget("172.20.1.1:5016")?.host, "172.20.1.1")
        XCTAssertNil(ServerDiscoveryRules.localTarget("https://library.example.com"))
        XCTAssertNil(ServerDiscoveryRules.localTarget(""))
    }

    func testTheRefusalSentence() {
        XCTAssertEqual(
            ConnectWords.refused,
            "Library can't see your server without this. Turn it on in Settings > Library > Local Network."
        )
    }
}
