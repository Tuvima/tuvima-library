import XCTest
@testable import TuvimaCore

final class EditInBrowserTests: XCTestCase {
    private let movie = "6f0c2a3e-0000-0000-0000-000000000011"
    private let show = "6f0c2a3e-0000-0000-0000-000000000022"
    private let server = "http://192.168.1.20:5016"

    private func url(_ address: String?, _ type: String, _ id: String, showID: String? = nil) -> String? {
        EditInBrowser.pageURL(serverAddress: address, entityType: type, id: id, showID: showID)
    }

    func testAKidsProfileIsNeverOfferedEditAndAnAdultIs() {
        XCTAssertFalse(EditInBrowser.isOffered(treatAsKids: true))
        XCTAssertTrue(EditInBrowser.isOffered(treatAsKids: false))
        // The shell fails closed: a profile list that has not been read yet is treated as Kids.
        XCTAssertFalse(EditInBrowser.isOffered(treatAsKids: ShellLogic.treatAsKids(activeProfileIsKids: nil)))
    }

    func testEditOpensTheTitlesOwnPageOnTheServerAddressTheAppUses() {
        XCTAssertEqual(url(server, "movie", movie), "\(server)/details/movie/\(movie)")
        XCTAssertEqual(url("\(server)/", "movie", movie), "\(server)/details/movie/\(movie)")
        XCTAssertEqual(
            url("https://library.example.com", "audiobook", movie),
            "https://library.example.com/details/audiobook/\(movie)"
        )
    }

    func testTheLinkIsOnlyThePageAndNeverOpensTheEditorOrCarriesASignIn() throws {
        let link = try XCTUnwrap(url(server, "tvShow", show))
        XCTAssertEqual(link, "\(server)/details/tvshow/\(show)")
        XCTAssertFalse(link.lowercased().contains("edit"))
        XCTAssertFalse(link.lowercased().contains("token"))
        XCTAssertFalse(link.contains("?"))
    }

    func testRouteStyleTypeNamesAreReadTheWayTheDashboardReadsThem() {
        XCTAssertEqual(url(server, "music_album", movie), "\(server)/details/musicalbum/\(movie)")
        XCTAssertEqual(url(server, "comic-issue", movie), "\(server)/details/comicissue/\(movie)")
        XCTAssertEqual(url(server, "tvSeason", movie), "\(server)/details/tvseason/\(movie)")
    }

    func testAnEpisodeOpensItsShowOnThatEpisode() {
        XCTAssertEqual(url(server, "tvEpisode", movie, showID: show), "\(server)/details/tvshow/\(show)?episode=\(movie)")
        XCTAssertNil(url(server, "tvEpisode", movie))
        XCTAssertNil(url(server, "tvEpisode", movie, showID: "not-an-id"))
    }

    func testAPageTheDashboardCannotOpenGivesNoLink() {
        XCTAssertNil(url(server, "movie", "not-a-library-id"))
        XCTAssertNil(url(server, "podcast", movie))
        XCTAssertNil(url(server, "", movie))
        XCTAssertNil(url(nil, "movie", movie))
        XCTAssertNil(url("   ", "movie", movie))
        XCTAssertNil(url("ftp://server", "movie", movie))
        XCTAssertNil(url("http://", "movie", movie))
    }

    func testARouteQueryOrFragmentOnTheIdIsNotPartOfTheLink() {
        XCTAssertEqual(url(server, "movie", "\(movie)?context=watch#top"), "\(server)/details/movie/\(movie)")
    }

    func testTheDetailsMenuEndsWithEditOnlyWhenAllowed() {
        func labels(canEdit: Bool) -> [String] {
            DetailMenuLogic.items(
                canSave: true, isSaved: false, canDownload: false, downloadLabel: "Download", downloadEnabled: true,
                canDownloadNextEpisodes: false, canDownloadAll: false, canEdit: canEdit
            ).map(\.label)
        }
        XCTAssertEqual(labels(canEdit: true).last, "Edit in browser")
        XCTAssertFalse(labels(canEdit: false).contains("Edit in browser"))
    }
}
