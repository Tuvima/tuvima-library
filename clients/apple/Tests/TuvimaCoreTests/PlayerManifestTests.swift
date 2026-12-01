import XCTest
@testable import TuvimaCore

/// What a player does with the Engine's playback answer (issues 1509 and 1511).
final class PlayerManifestTests: XCTestCase {
    private func manifest(hlsStatus: String) throws -> PlayerManifest {
        let json = """
        {"assetId":"\(UUID().uuidString)","recommendedDelivery":"hls","hlsUrl":"/stream/hls/grant/package/master.m3u8","hlsStatus":"\(hlsStatus)"}
        """
        return try JSONDecoder().decode(PlayerManifest.self, from: Data(json.utf8))
    }

    func testAStreamTheEngineIsStillMakingPlaysFromItsStart() throws {
        let streaming = try manifest(hlsStatus: "streaming")
        XCTAssertEqual(streaming.playablePath, "/stream/hls/grant/package/master.m3u8")
        XCTAssertFalse(streaming.isPreparing)
        XCTAssertEqual(try manifest(hlsStatus: "ready").playablePath, "/stream/hls/grant/package/master.m3u8")
    }

    func testAStreamStillBeingPreparedWaitsAndAFailedOneDoesNot() throws {
        let preparing = try manifest(hlsStatus: "preparing")
        XCTAssertNil(preparing.playablePath)
        XCTAssertTrue(preparing.isPreparing)
        let failed = try manifest(hlsStatus: "failed")
        XCTAssertNil(failed.playablePath)
        XCTAssertFalse(failed.isPreparing)
    }

    func testTheAppAsksForAStreamFromTheStartOfTheFilmAndJumpsToItsResumePointItself() {
        let route = ClientRoutes.playbackManifest(UUID())
        XCTAssertTrue(route.hasSuffix("connectionPath=local&start=0"), route)
        XCTAssertTrue(ClientRoutes.playbackManifest(UUID(), delivery: "hls").hasSuffix("&start=0&delivery=hls"))
    }
}
