import XCTest
@testable import TuvimaCore

final class BeaconTests: XCTestCase {
    func testTemporaryPositionRetainsDeviceAndSourceTime() throws {
        let json = """
        {"source":"Book","mode":"strict","links":[],"hidden":[],
         "position":{"kind":"page","number":11,"device":"Reader","recorded":"2026-10-02T13:45:00+00:00"}}
        """
        let view = try JSONDecoder().decode(BeaconLens.self, from: Data(json.utf8))
        XCTAssertEqual(view.position?.device, "Reader")
        XCTAssertEqual(view.position?.number, 11)
        XCTAssertNotNil(view.position?.recorded)
        XCTAssertNil(view.position?.seconds)
    }

    func testLensKeepsRevealsOutOfTheGraphAndDecodesCitations() throws {
        let json = """
        {"source":"Leviathan Wakes","mode":"strict","links":[
        {"id":"00000000-0000-0000-0000-000000000001","from":"00000000-0000-0000-0000-000000000002",
        "to":"00000000-0000-0000-0000-000000000003","name":"Holden","label":"Crew","target":"Canterbury",
        "reference":"Opening","forward":true,"article":{"introduction":"Officer","aliases":"Jim","reference":"Opening"}}],
        "marks":[{"category":"World","label":"Signal"}],"hidden":["00000000-0000-0000-0000-000000000004"],"detail":null}
        """
        let lens = try JSONDecoder().decode(BeaconLens.self, from: Data(json.utf8))
        XCTAssertEqual(lens.links.first?.article?.aliases, "Jim")
        XCTAssertEqual(lens.marks?.first?.category, "World")
        XCTAssertEqual(lens.hidden.count, 1)
        XCTAssertNil(lens.detail)
    }

    func testFollowIsBoundToDeviceAndEdition() throws {
        let json = #"{"deviceId":"tv","client":"screen","assetId":"6f0c2a3e-0000-0000-0000-000000000001","playbackState":"paused","durationSeconds":120,"positionSeconds":30}"#
        func read(_ text: String) throws -> BeaconDevice {
            try JSONDecoder().decode(BeaconDevice.self, from: Data(text.utf8))
        }
        let device = try read(json)
        let body = device.request(profile: UUID(), reveal: nil)
        XCTAssertEqual(body["device"] as? String, "tv")
        XCTAssertNil(body["seconds"])
        XCTAssertNil(body["reveal"])
        XCTAssertFalse(try device.matches(read(json.replacingOccurrences(of: "tv", with: "radio"))))
        XCTAssertFalse(try device.matches(read(json.replacingOccurrences(of: "000001", with: "000002"))))
        XCTAssertFalse(try read(json.replacingOccurrences(of: "paused", with: "stopped")).active)
        XCTAssertNil(try read(json.replacingOccurrences(of: "120", with: "0")).request(profile: UUID(), reveal: nil)["percent"])
    }
}
