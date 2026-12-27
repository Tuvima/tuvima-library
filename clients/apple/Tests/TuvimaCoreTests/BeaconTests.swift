import XCTest
@testable import TuvimaCore

final class BeaconTests: XCTestCase {
    func testFollowIsBoundToDeviceAndEdition() throws {
        let json = #"{"deviceId":"tv","client":"screen","assetId":"6f0c2a3e-0000-0000-0000-000000000001","playbackState":"paused","durationSeconds":120,"positionSeconds":30}"#
        func read(_ text: String) throws -> BeaconDevice {
            try JSONDecoder().decode(BeaconDevice.self, from: Data(text.utf8))
        }
        let device = try read(json)
        let body = device.request(profile: UUID(), reveal: nil)
        XCTAssertEqual(body["percent"] as? Double, 25)
        XCTAssertNil(body["reveal"])
        XCTAssertFalse(try device.matches(read(json.replacingOccurrences(of: "tv", with: "radio"))))
        XCTAssertFalse(try device.matches(read(json.replacingOccurrences(of: "000001", with: "000002"))))
        XCTAssertFalse(try read(json.replacingOccurrences(of: "paused", with: "stopped")).active)
        XCTAssertNil(try read(json.replacingOccurrences(of: "120", with: "0")).request(profile: UUID(), reveal: nil)["percent"])
    }
}
