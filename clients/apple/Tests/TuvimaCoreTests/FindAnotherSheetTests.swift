import XCTest
@testable import TuvimaCore

private final class FakeFindAnother: FindAnotherServing, @unchecked Sendable {
    let list: TextTrackAlternativesResponse?
    var choice = TextTrackChoiceResponse(assetId: UUID(), status: "Updated")
    private(set) var searched: [String?] = []
    private(set) var previews: [String] = []
    private(set) var chosen: [String] = []

    init(_ list: TextTrackAlternativesResponse?) { self.list = list }

    func alternatives(language: String?) async throws -> TextTrackAlternativesResponse {
        searched.append(language)
        guard let list else { throw URLError(.notConnectedToInternet) }
        return list
    }

    func preview(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackAlternativePreviewResponse {
        previews.append(item.sourceId)
        if item.sourceId == "bad" { return TextTrackAlternativePreviewResponse(assetId: UUID(), status: "NotFound") }
        return TextTrackAlternativePreviewResponse(
            assetId: UUID(), status: "Found",
            item: TextTrackAlternative(
                provider: item.provider, sourceId: item.sourceId, previewLines: [TextTrackPreviewLine(atSeconds: 1, text: "Hi")]
            )
        )
    }

    func choose(_ item: TextTrackAlternative, language: String?) async throws -> TextTrackChoiceResponse {
        chosen.append(item.sourceId)
        return choice
    }
}

@MainActor
final class FindAnotherSheetTests: XCTestCase {
    private func found(_ ids: [String]) -> TextTrackAlternativesResponse {
        TextTrackAlternativesResponse(
            assetId: UUID(), kind: "Subtitles", status: "Found",
            items: ids.map { TextTrackAlternative(provider: "p", sourceId: $0, isCurrent: $0 == ids.first) }
        )
    }

    private func settle(_ done: () -> Bool) async {
        for _ in 0..<200 where !done() { try? await Task.sleep(for: .milliseconds(5)) }
    }

    func testTheBestMatchIsReadAtOnceAndATapReadsARowOnce() async {
        let service = FakeFindAnother(found(["a", "b", "bad"]))
        let model = FindAnotherModel(service: service, kind: .subtitles, language: "English") { _, _ in }
        await model.search()
        XCTAssertEqual(model.phase, .rows)
        await settle { !model.items[0].previewLines.isEmpty }
        XCTAssertTrue(model.items[0].isCurrent)
        model.tap(1)
        model.tap(1)
        await settle { !model.items[1].previewLines.isEmpty }
        model.tap(2)
        await settle { model.readProblems["p:bad"] != nil }
        XCTAssertEqual(service.previews, ["a", "b", "bad"])
        XCTAssertEqual(model.selected, 2)
        XCTAssertEqual(model.readProblems["p:bad"], "Could not read this one")
        XCTAssertEqual(service.searched, ["English"])
    }

    func testUseThisAppliesTheSelectedRow() async {
        let service = FakeFindAnother(found(["a", "b"]))
        var applied: String??
        let model = FindAnotherModel(service: service, kind: .subtitles, language: "French") { _, language in applied = language }
        await model.search()
        model.tap(1)
        await model.useSelected()
        XCTAssertEqual(service.chosen, ["b"])
        XCTAssertEqual(applied, "French")
        XCTAssertTrue(model.isDone)
    }

    func testARefusedChoiceKeepsTheListAndSaysWhy() async {
        let service = FakeFindAnother(found(["a"]))
        service.choice = TextTrackChoiceResponse(assetId: UUID(), status: "Failed")
        let model = FindAnotherModel(service: service, kind: .lyrics) { _, _ in XCTFail("Not applied") }
        await model.search()
        await model.useSelected()
        XCTAssertEqual(model.applyProblem, "Could not download this one")
        XCTAssertFalse(model.isApplying)
        XCTAssertFalse(model.isDone)
        XCTAssertEqual(model.phase, .rows)
    }

    func testLyricsSendNoLanguageAndOfferNoLanguageButton() async {
        let service = FakeFindAnother(nil)
        let model = FindAnotherModel(service: service, kind: .lyrics) { _, _ in }
        await model.search()
        XCTAssertEqual(service.searched, [nil])
        XCTAssertFalse(model.offersLanguage)
        XCTAssertEqual(model.phase, .problem("The search could not be completed."))
    }

    func testTheLanguageButtonGoesWhereALanguageCannotHelp() async {
        for (status, offered) in [("NoneFound", true), ("NoSourceOn", false)] {
            let answer = TextTrackAlternativesResponse(assetId: UUID(), kind: "Subtitles", status: status)
            let model = FindAnotherModel(service: FakeFindAnother(answer), kind: .subtitles, language: "English") { _, _ in }
            await model.search()
            XCTAssertEqual(model.offersLanguage, offered, status)
        }
    }

    func testEntryRowsNeedReadyAndNotADownload() {
        let ready = TextTrackSourcesResponse(assetId: UUID(), kind: "subtitles", status: "Ready")
        let off = TextTrackSourcesResponse(assetId: UUID(), kind: "subtitles", status: "NotAllowed")
        XCTAssertTrue(FindAnotherSheetRules.entryVisible(ready, playingDownloadedCopy: false))
        XCTAssertFalse(FindAnotherSheetRules.entryVisible(ready, playingDownloadedCopy: true))
        XCTAssertFalse(FindAnotherSheetRules.entryVisible(off, playingDownloadedCopy: false))
        XCTAssertFalse(FindAnotherSheetRules.entryVisible(nil, playingDownloadedCopy: false))
    }

    func testOnlyTheSelectedUnreadRowAsksToBeRead() {
        let item = TextTrackAlternative(provider: "p", sourceId: "1")
        func pane(selected: Bool, reading: Bool = false) -> FindAnotherPane {
            FindAnotherSheetRules.pane(item, kind: .subtitles, selected: selected, reading: reading, problem: nil)
        }
        XCTAssertEqual(pane(selected: false), .none)
        XCTAssertEqual(pane(selected: true), .note("Select this result to read its first lines."))
        XCTAssertEqual(pane(selected: false, reading: true), .note("Reading…"))
    }

    func testLanguageChoices() {
        let choices = FindAnotherLanguages.choices(preferred: "fre", others: ["en", nil, "und", "fra", "sv"])
        XCTAssertEqual(Array(choices.prefix(3)), ["French", "English", "Swedish"])
        XCTAssertEqual(choices.count, FindAnotherLanguages.maximumChoices)
        XCTAssertEqual(Set(choices).count, choices.count)
        XCTAssertEqual(FindAnotherLanguages.initial(preferred: nil), "English")
        XCTAssertEqual(FindAnotherLanguages.initial(preferred: "de"), "German")
    }

    func testTheNewSubtitleFileIsChosen() {
        let id = UUID()
        let tracks = [
            PlayerSubtitleTrack(language: "eng", deliveryUrl: "/text-tracks/old"),
            PlayerSubtitleTrack(language: "fre"),
            PlayerSubtitleTrack(language: "eng", deliveryUrl: "/text-tracks/\(id.uuidString.lowercased())"),
        ]
        XCTAssertEqual(FindAnotherSheetRules.chosenSubtitle(tracks, trackID: id, language: "English"), 2)
        XCTAssertEqual(FindAnotherSheetRules.chosenSubtitle(tracks, trackID: nil, language: "English"), 0)
        XCTAssertNil(FindAnotherSheetRules.chosenSubtitle([tracks[1]], trackID: nil, language: "French"))
    }
}
