import XCTest
import TuvimaCore

final class PlaylistDraftTests: XCTestCase {
    func testReapplyCountsRepeatsAndCarriesOverRenames() {
        let a = PlaylistChoice(id: UUID(), label: "A")
        let b = PlaylistChoice(id: UUID(), label: "B")
        var base = PlaylistDraft()
        base.songs = [a, b, a]
        base.revision = "v1"
        var draft = base
        draft.songs.removeFirst()
        var latest = base
        latest.name = "Updated"
        latest.revision = "v2"
        latest.songs.append(b)
        let merged = draft.reapply(base: base, latest: latest)
        XCTAssertEqual(merged.songs, [b, a, b])
        XCTAssertEqual(merged.name, latest.name)
        XCTAssertEqual(merged.revision, latest.revision)
        let copy = merged.duplicate()
        XCTAssertEqual(copy.saveAction, "create")
        XCTAssertNotEqual(copy.id, draft.id)
        XCTAssertEqual(copy.songs, merged.songs)
    }

    func testYearRequiresNumericValueAndNumericOperator() {
        var rule = PlaylistCondition()
        rule.field = "year"
        rule.value = "2001"
        XCTAssertFalse(rule.valid)
        rule.op = "gte"
        XCTAssertTrue(rule.valid)
        rule.value = "invalid"
        XCTAssertFalse(rule.valid)
    }
}
