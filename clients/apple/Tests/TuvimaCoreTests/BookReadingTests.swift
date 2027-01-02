import XCTest
@testable import TuvimaCore

final class BookReadingTests: XCTestCase {
    func testDeflatedSpineAndNestedPoints() throws {
        // One synthetic XHTML chapter with a hidden paragraph and inline emphasis.
        let bytes = try XCTUnwrap(Data(base64Encoded: "UEsDBBQAAAgIAAAAIQAaVZ9rMgAAADoAAAAWAAAATUVUQS1JTkYvY29udGFpbmVyLnhtbLNJzs8rSczMSy2ysynKzy9Jy8xJVUgrzcnRLUgsybBVAkmn5pXo5RekKenb2egjlAMAUEsDBBQAAAgIAAAAIQADItxMZwAAAJEAAAALAAAAY29udGVudC5vcGZFjkEOwyAMBL+CfK1aPgD8xQJTrGBqER+S30dKGuU8s6MNinnBL6UgOLjSaimwkTihwvi2XSkCqnbOaPwbfmsm/bVJB9cm1Qi5oRrNzwnAcYmQwafgn+CqPOjqTqqOyzU8rT/z948DUEsDBBQAAAgIAAAAIQDSlQHFUwAAAGwAAAANAAAAY2hhcHRlci54aHRtbD2NywmAMBAFWwlpYBt4vrNtaHYhgfxIAmL3goKnOQzMIK6SiWiHCnE2vYlpYaVWie5iUrW6+Y+e08KwBelE5245NwcrvNrICrHCV8lfkK8o7+UBUEsBAhQAFAAACAgAAAAhABpVn2syAAAAOgAAABYAAAAAAAAAAAAAAAAAAAAAAE1FVEEtSU5GL2NvbnRhaW5lci54bWxQSwECFAAUAAAICAAAACEAAyLcTGcAAACRAAAACwAAAAAAAAAAAAAAAABmAAAAY29udGVudC5vcGZQSwECFAAUAAAICAAAACEA0pUBxVMAAABsAAAADQAAAAAAAAAAAAAAAAD2AAAAY2hhcHRlci54aHRtbFBLBQYAAAAAAwADALgAAAB0AQAAAAA="))
        let archive = try BookArchive(bytes: bytes)
        let pages = try archive.chapters()
        XCTAssertEqual(pages.count, 1)
        XCTAssertEqual(pages.first?.text, "Hello world")
        XCTAssertEqual(pages.first?.point.cfi, "epubcfi(/6/2!/4/2/4)")
        XCTAssertTrue(pages[0].contains(BookPoint(cfi: "epubcfi(/6/2[c]!/4/2/4/1:4)")))
        XCTAssertThrowsError(try archive.comic())
        XCTAssertThrowsError(try BookArchive(bytes: Data(bytes.dropLast())))
        XCTAssertThrowsError(try archive.data("chapter.xhtml", limit: 8))
    }

    func testOfflineEditAfterSendAndConflictingRevision() throws {
        let info = ReadingManifest(hash: "first", format: "pdf", title: "Book",
            sha256: String(repeating: "0", count: 64), author: nil, days: 2, bytes: 123)
        XCTAssertFalse(info.fits(available: 122))
        XCTAssertTrue(info.fits(available: 123))
        XCTAssertFalse(ReadingManifest.supports("audiobook"))
        var value = BookJournal(info)
        value.turn(to: BookPoint(page: 8), percent: 40)
        let sent = value
        value.turn(to: BookPoint(page: 2), percent: 10)
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        let wire = #"{"revision":2,"content_hash":"first","progress_pct":40,"extended_properties":{"page":"8"}}"#
        value.apply(try decoder.decode(BookResume.self, from: Data(wire.utf8)), sent: sent)
        XCTAssertEqual(value.revision, 2)
        XCTAssertEqual(value.point?.page, 2)
        XCTAssertNotNil(value.pending)
        let retry = value
        value.apply(BookResume(contentHash: "first", revision: 4, progressConflictPending: true,
                               extendedProperties: BookPoint(page: 9), progressPct: 45), sent: retry)
        XCTAssertTrue(value.review)
        XCTAssertEqual(value.revision, 2)
        XCTAssertEqual(value.point?.page, 2)
        value.notes.append(BookNote(point: BookPoint(page: 2), text: "Private"))
        let stored = try JSONEncoder().encode(value)
        XCTAssertEqual(try JSONDecoder().decode(BookJournal.self, from: stored), value)
    }
}
