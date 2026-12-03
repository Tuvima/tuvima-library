import XCTest
@testable import TuvimaCore

/// The film Download sheet's words and the wire fixture the Engine's own contract test also pins (`film-versions.json`).
final class FilmVersionsTests: XCTestCase {
    private func version(
        _ label: String = "mobile",
        state: String = "ready",
        sizeBytes: Int64 = 734_003_200,
        progressPct: Int = 100,
        picture: String? = nil,
        audio: String? = nil,
        subtitles: String? = nil,
        queueState: String? = nil,
        estimateMinutes: Int? = nil
    ) -> FilmVersion {
        FilmVersion(
            id: "v-\(label)",
            label: label,
            state: state,
            sizeBytes: sizeBytes,
            progressPct: progressPct,
            picture: picture,
            audio: audio,
            subtitles: subtitles,
            audioLanguage: nil,
            lastUsedAt: nil,
            keepForGood: false,
            removedOnPurpose: false,
            lastError: nil,
            queueState: queueState,
            estimateMinutes: estimateMinutes
        )
    }

    private func film(_ versions: FilmVersion..., readOnlyReason: String? = nil) -> FilmVersions {
        FilmVersions(workId: nil, assetId: nil, versions: versions, readOnlyReason: readOnlyReason)
    }

    private func decode<T: Decodable>(_ type: T.Type, fixture name: String) throws -> T {
        var url = URL(fileURLWithPath: #filePath)
        for _ in 0..<5 { url = url.deletingLastPathComponent() }
        url = url.appendingPathComponent("tests/fixtures/native-client-v1/\(name).json")
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: Data(contentsOf: url))
    }

    func testTheFixtureTheEngineAlsoPinsReadsAsAReadyMobileVersionAndAPreparingHighOne() throws {
        let parsed = try decode(FilmVersions.self, fixture: "film-versions")

        XCTAssertEqual(parsed.workId, UUID(uuidString: "11111111-1111-1111-1111-111111111111"))
        XCTAssertEqual(parsed.assetId, UUID(uuidString: "44444444-4444-4444-4444-444444444444"))
        XCTAssertNil(parsed.readOnlyReason)
        XCTAssertEqual(parsed.versions.map { $0.label }, ["mobile", "high"])
        let mobile = parsed.versions[0]
        XCTAssertEqual(mobile.state, "ready")
        XCTAssertEqual(mobile.sizeBytes, 734_003_200)
        XCTAssertEqual(mobile.audio, "One English stereo track")
        XCTAssertEqual(mobile.audioLanguage, "en")
        XCTAssertNotNil(mobile.lastUsedAt)
        XCTAssertEqual(parsed.versions[1].state, "preparing")
        XCTAssertEqual(parsed.versions[1].progressPct, 35)
        XCTAssertNil(parsed.versions[1].picture)
    }

    func testTheFixtureCarriesTheQueueStatesTheEstimatesAndTheHighNumbers() throws {
        let parsed = try decode(FilmVersions.self, fixture: "film-versions")

        XCTAssertEqual(parsed.versions[0].queueState, "ready")
        XCTAssertNil(parsed.versions[0].estimateMinutes)
        XCTAssertEqual(parsed.versions[1].queueState, "preparing")
        XCTAssertEqual(parsed.versions[1].estimateMinutes, 40)
        XCTAssertFalse(parsed.highAddsNothing)
        XCTAssertNil(parsed.highAddsNothingReason)
        XCTAssertEqual(parsed.highSizeEstimateBytes, 5_368_709_120)
        XCTAssertEqual(parsed.highTimeEstimateMinutes, 30)
    }

    func testAReadyMobileVersionReadsAsReadyToDownloadWithItsSize() {
        XCTAssertEqual(FilmVersionWords.stateText(film(version(queueState: "ready"))), "Ready to download \u{00B7} 0.7 GB")
    }

    func testAVersionBeingMadeShowsTheEstimateWhenKnownAndOtherwiseItsPercent() {
        func preparing(_ estimate: Int?) -> FilmVersions {
            film(version(state: "preparing", sizeBytes: 0, progressPct: 35, queueState: "preparing", estimateMinutes: estimate))
        }

        XCTAssertEqual(FilmVersionWords.stateText(preparing(40)), "Preparing \u{00B7} about 40 minutes")
        XCTAssertEqual(FilmVersionWords.stateText(preparing(nil)), "Preparing \u{00B7} 35%")
        XCTAssertEqual(FilmVersionWords.stateText(preparing(170)), "Preparing \u{00B7} about 3 hours")
    }

    func testAnUnfinishedVersionIsWordedFromItsOwnQueueStateWithNoQueueWideNotes() {
        func waiting(_ queueState: String?) -> FilmVersions {
            film(version(state: "waiting", sizeBytes: 0, progressPct: 0, queueState: queueState))
        }

        XCTAssertEqual(FilmVersionWords.stateText(waiting("queued_for_tonight")), "Waiting for tonight")
        XCTAssertEqual(FilmVersionWords.stateText(waiting("paused")), "Paused")
        XCTAssertEqual(FilmVersionWords.stateText(waiting("not_enough_space")), "Not enough space")
        XCTAssertEqual(FilmVersionWords.stateText(waiting("checking_computer")), "Checking this computer")
        XCTAssertEqual(FilmVersionWords.stateText(waiting("trying_again")), "Trying again")
        XCTAssertEqual(FilmVersionWords.stateText(waiting("read_only_folder")), "Not available \u{00B7} folder is read-only")
    }

    func testAFailedVersionTriesAgainAndARemovedOneSaysSo() {
        XCTAssertEqual(FilmVersionWords.stateText(film(version(state: "failed", sizeBytes: 0))), "Trying again")
        XCTAssertEqual(FilmVersionWords.stateText(film(version(state: "removed", sizeBytes: 0))), "Removed")
    }

    func testAFilmInAReadOnlyFolderIsNotAvailableAndSaysWhy() {
        XCTAssertEqual(
            FilmVersionWords.stateText(film(readOnlyReason: "folder is read-only")),
            "Not available \u{00B7} folder is read-only"
        )
        XCTAssertEqual(
            FilmVersionWords.stateText(film(readOnlyReason: "file write-back is off")),
            "Not available \u{00B7} file write-back is off"
        )
    }

    func testAFilmWithNoMobileVersionYetIsNotMadeYetAndAnUnknownFilmHasNoWords() {
        XCTAssertEqual(FilmVersionWords.stateText(film()), "Not made yet")
        XCTAssertEqual(FilmVersionWords.stateText(nil), "")
    }

    func testTheSheetNamesWhatTheCopyHolds() {
        let sheet = FilmVersionWords.sheet(film(version(audio: "One English stereo track", subtitles: "subtitles")))

        XCTAssertEqual(sheet.holdsText, "One English stereo track \u{00B7} subtitles")
        XCTAssertNil(FilmVersionWords.sheet(film(version())).holdsText)
        XCTAssertNil(FilmVersionWords.sheet(nil).holdsText)
    }

    func testTheSheetListsVersionsWithSizesOnlyWhenMoreThanOneExists() {
        XCTAssertTrue(FilmVersionWords.sheet(film(version())).versions.isEmpty)
        XCTAssertTrue(
            FilmVersionWords.sheet(film(version(), version("high", state: "removed", sizeBytes: 0))).versions.isEmpty
        )

        // High is listed as information only: where it lives and where it plays, never as something to download.
        let both = FilmVersionWords.sheet(film(version(), version("high", sizeBytes: 2_684_354_560)))
        XCTAssertEqual(both.versions.map { $0.name }, ["Mobile", "High"])
        XCTAssertEqual(
            both.versions.map { $0.detail },
            ["0.7 GB", "2.5 GB \u{00B7} also on your computer, only plays on your home network"]
        )

        // A High version still being made does not exist yet, so the sheet does not list it.
        let highPreparing = FilmVersionWords.sheet(film(version(), version("high", state: "preparing", sizeBytes: 0, progressPct: 35)))
        XCTAssertTrue(highPreparing.versions.isEmpty)
    }

    func testADeviceDownloadOfAFilmAlwaysAsksForTheMobileKeyEvenWhenHighExists() {
        XCTAssertEqual(FilmVersionWords.downloadProfileKey, "mobile")
        XCTAssertFalse(FilmVersionWords.downloadProfileKey.hasPrefix("mobile-"))
    }

    func testSizesReadInGigabytesFromAboutOneHundredMegabytesAndInMegabytesBelow() {
        XCTAssertNil(FilmVersionWords.sizeText(0))
        XCTAssertEqual(FilmVersionWords.sizeText(734_003_200), "0.7 GB")
        XCTAssertEqual(FilmVersionWords.sizeText(52_428_800), "50 MB")
    }

    func testOnlyAFilmsOwnPageOffersTheFilmSheet() {
        XCTAssertTrue(FilmVersionWords.isFilmEntity("movie"))
        XCTAssertFalse(FilmVersionWords.isFilmEntity("tvEpisode"))
        XCTAssertFalse(FilmVersionWords.isFilmEntity("audiobook"))
    }

    func testTheFilmVersionsRouteIsTheDashboardsOwnAndNamesTheFilm() {
        let work = UUID(uuidString: "11111111-1111-1111-1111-111111111111")!
        XCTAssertEqual(ClientRoutes.filmVersions(work), "/films/11111111-1111-1111-1111-111111111111/versions")
    }
}
