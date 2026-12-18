import XCTest
@testable import TuvimaCore

final class PhotoBackupTests: XCTestCase {
    private let owner = UUID()
    private let phone = UUID()
    private let digest = String(repeating: "1a", count: 32)
    private let server = URL(string: "https://library.example")!

    private func assignment(target: UUID? = nil, sole: Bool = false, confirmed: Bool = false,
                            revision: Int64 = 0, device: UUID? = nil) throws -> PhotoBackupState {
        let json: [String: Any] = [
            "device_id": (device ?? phone).uuidString,
            "revision": revision,
            "confirmed": confirmed,
            "profile_id": target?.uuidString as Any,
            "default_profile_id": sole ? owner.uuidString as Any : NSNull(),
            "profiles": [["profile_id": owner.uuidString, "display_name": "Jamie", "requires_pin": true,
                          "is_kids": false, "is_active": false]],
        ]
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(PhotoBackupState.self, from: JSONSerialization.data(withJSONObject: json))
    }

    func testOneEligibleChoiceDoesNotImplySoleHouseholdOrEnableBackup() throws {
        XCTAssertNil(try assignment().suggestion)
        let sole = try assignment(sole: true)
        XCTAssertEqual(sole.suggestion?.id, owner)
        XCTAssertEqual(sole.suggestion?.requiresPin, true)
        XCTAssertNil(sole.binding(origin: server))
        XCTAssertNil(try assignment(target: owner, revision: 3).binding(origin: server))
        XCTAssertNil(try assignment(target: UUID(), confirmed: true).binding(origin: server))
    }

    func testChangingDestinationRevisionDeviceOrServerInvalidatesProgress() throws {
        let active = try assignment(target: owner, confirmed: true, revision: 7)
        let binding = try XCTUnwrap(active.binding(origin: server))
        XCTAssertEqual(binding.owner, owner)
        XCTAssertNotEqual(try assignment(target: owner, confirmed: true, revision: 8).binding(origin: server), binding)
        XCTAssertNotEqual(try assignment(target: owner, confirmed: true, revision: 7, device: UUID()).binding(origin: server), binding)
        XCTAssertNotEqual(active.binding(origin: URL(string: "https://elsewhere.example")!), binding)
        XCTAssertEqual(try JSONDecoder().decode(PhotoBackupBinding.self, from: JSONEncoder().encode(binding)), binding)
    }

    func testFreshSetupIncludesExistingButReassignmentAndClearStartAtConsent() throws {
        let now = Date()
        XCTAssertNil(try assignment(sole: true).initialOptions(previous: nil, now: now).cutoff)
        XCTAssertEqual(try assignment(target: owner, revision: 2).initialOptions(previous: nil, now: now).cutoff, now)
        XCTAssertEqual(try assignment(revision: 3).initialOptions(previous: nil, now: now).cutoff, now)
        let old = try XCTUnwrap(assignment(target: owner, confirmed: true).binding(origin: server))
        XCTAssertEqual(try assignment().initialOptions(previous: old, now: now).cutoff, now)
    }

    func testBackupRequiresSeparatePairingOptIn() {
        let base = "library.read"
        XCTAssertEqual(PhotoScopes.requested(baseScopes: base, includePhotos: false, includeUploads: true), base)
        XCTAssertFalse(PhotoScopes.requested(baseScopes: base, includePhotos: true).contains("view.upload"))
        let optedIn = PhotoScopes.requested(baseScopes: base, includePhotos: true, includeUploads: true)
        XCTAssertEqual(optedIn.split(separator: " ").filter { $0 == "view.upload" }.count, 1)
    }

    func testNewOnlyNeverIncludesUncertainOrOldAssets() throws {
        var options = PhotoBackupOptions()
        XCTAssertTrue(options.wifiOnly)
        XCTAssertFalse(options.downloadFromCloud)
        XCTAssertTrue(options.includes(created: nil, video: true))
        let boundary = Date()
        options.cutoff = boundary
        XCTAssertFalse(options.includes(created: nil, video: false))
        XCTAssertFalse(options.includes(created: boundary.addingTimeInterval(-1), video: false))
        XCTAssertTrue(options.includes(created: boundary, video: false))
        options.videos = false
        XCTAssertFalse(options.includes(created: boundary.addingTimeInterval(1), video: true))
        XCTAssertEqual(try JSONDecoder().decode(PhotoBackupOptions.self, from: JSONEncoder().encode(options)), options)
    }

    func testRecoveryTrustsOnlyAnAcknowledgedOffsetWithinTheSameSession() throws {
        let data = Data("""
        {"id":"\(phone)","offset":42,"complete":false,"result":null}
        """.utf8)
        let response = try PhotoTransfer.decode(data)
        XCTAssertNoThrow(try response.validate(size: 100, digest: digest))
        XCTAssertNoThrow(try response.validate(size: 100, digest: digest, session: phone, expected: 42))
        XCTAssertThrowsError(try response.validate(size: 100, digest: digest, session: UUID()))
        XCTAssertThrowsError(try response.validate(size: 41, digest: digest))
        XCTAssertThrowsError(try response.validate(size: 100, digest: digest, expected: 43))
        XCTAssertEqual(PhotoTransfer.chunkSize, 4 * 1024 * 1024)
    }

    func testCompletionRequiresFilingOrDuplicateReceiptForTheWholeOriginal() throws {
        for outcome in ["filed", "duplicate", "deferred", "rejected"] {
            let data = Data("""
            {"id":"\(phone)","offset":100,"complete":true,"sha256":"\(digest)","result":{"item_id":"\(owner)","outcome":"\(outcome)"}}
            """.utf8)
            let reply = try PhotoTransfer.decode(data)
            if ["filed", "duplicate"].contains(outcome) {
                XCTAssertNoThrow(try reply.validate(size: 100, digest: digest))
                XCTAssertThrowsError(try reply.validate(size: 100, digest: String(repeating: "0", count: 64)))
            } else {
                XCTAssertThrowsError(try reply.validate(size: 100, digest: digest))
            }
            XCTAssertThrowsError(try reply.validate(size: 101, digest: digest))
        }
        let unverified = try PhotoTransfer.decode(Data("""
        {"id":"\(phone)","offset":100,"complete":true,"result":{"item_id":"\(owner)","outcome":"filed"}}
        """.utf8))
        XCTAssertThrowsError(try unverified.validate(size: 100, digest: digest))
        let missing = try PhotoTransfer.decode(Data("""
        {"id":"\(phone)","offset":100,"complete":true,"result":null}
        """.utf8))
        XCTAssertThrowsError(try missing.validate(size: 100, digest: digest))
    }
}
