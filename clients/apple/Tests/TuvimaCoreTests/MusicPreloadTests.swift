import TuvimaCore
import XCTest

final class MusicPreloadTests: XCTestCase {
    private func song(_ album: String) -> PlaybackQueueEntry {
        PlaybackQueueEntry(assetID: UUID(), title: "Song", kind: .music, album: album)
    }

    func testPreloadRespectsRepeatAndQueueChanges() {
        var queue = PlayQueue([song("A"), song("A")])
        XCTAssertEqual(queue.preloadIndex(repeatChoice: .off), 1)
        XCTAssertNil(queue.preloadIndex(repeatChoice: .one))
        queue.jump(to: 1)
        XCTAssertEqual(queue.preloadIndex(repeatChoice: .all), 0)
        XCTAssertNil(queue.preloadIndex(repeatChoice: .off))
        queue.jump(to: 0)
        queue.clearUpcoming()
        XCTAssertNil(queue.preloadIndex(repeatChoice: .all))
    }

    func testAutomaticGainIsAlbumOnlyForAnOrderedAlbum() {
        var queue = PlayQueue([song("A"), song("A")])
        XCTAssertEqual(queue.gainMode("auto"), "album")
        queue.setShuffle(true)
        XCTAssertEqual(queue.gainMode("auto"), "track")
        XCTAssertEqual(PlayQueue([song("A"), song("B")]).gainMode("auto"), "track")
        XCTAssertEqual(queue.gainMode("off"), "off")
    }
}
