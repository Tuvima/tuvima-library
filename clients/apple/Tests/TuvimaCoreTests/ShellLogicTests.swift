import XCTest
@testable import TuvimaCore

/// The shell's words, order and Kids rules.
final class ShellLogicTests: XCTestCase {
    func testChipsAreHomeThenTheSectionsWithCollectionsLeftToTheMenu() {
        XCTAssertEqual(ShellLogic.chips(isKids: false).map(\.label), ["Home", "Watch", "Read", "Listen", "View"])
        XCTAssertEqual(ShellLogic.chips(isKids: true).map(\.label), ["Home", "Watch", "Listen", "Read"])
    }

    func testTheDockIsHomeSearchMyList() {
        XCTAssertEqual(ShellDockTab.allCases.map(\.label), ["Home", "Search", "My List"])
    }

    func testAnAdultMenuListsEveryPageAndTheAccountRowsBelowTheRule() {
        let items = ShellLogic.menuItems(isKids: false, profileCount: 2)
        XCTAssertEqual(items.map(\.label), [
            "Home", "My List", "Recently added", "Watch", "Read", "Listen", "View", "Collections",
            "Settings", "Switch profile", "Sign out",
        ])
        XCTAssertEqual(items.filter(\.afterDivider).map(\.label), ["Settings"])
    }

    func testAKidsMenuHasNoSettingsOrRecentlyAddedAndSwitchProfileOnlyWithMorePeople() {
        let alone = ShellLogic.menuItems(isKids: true, profileCount: 1)
        XCTAssertEqual(alone.map(\.label), ["Home", "My List", "Watch", "Listen", "Read", "Sign out"])
        XCTAssertEqual(alone.filter(\.afterDivider).map(\.label), ["Sign out"])
        XCTAssertTrue(ShellLogic.menuItems(isKids: true, profileCount: 2).contains { $0.target == .switchProfile })
    }

    func testAnUnknownProfileIsTreatedAsAChild() {
        XCTAssertTrue(ShellLogic.treatAsKids(activeProfileIsKids: nil))
        XCTAssertTrue(ShellLogic.treatAsKids(activeProfileIsKids: true))
        XCTAssertFalse(ShellLogic.treatAsKids(activeProfileIsKids: false))
    }

    func testPagesAChildMayNotOpenFallBackToHome() {
        XCTAssertEqual(ShellLogic.allowed(.recentlyAdded, isKids: true), .home)
        XCTAssertEqual(ShellLogic.allowed(.section(.view), isKids: true), .home)
        XCTAssertEqual(ShellLogic.allowed(.section(.collections), isKids: true), .home)
        XCTAssertEqual(ShellLogic.allowed(.section(.read), isKids: true), .section(.read))
        XCTAssertEqual(ShellLogic.allowed(.section(.view), isKids: false), .section(.view))
    }

    func testTheDockAndChipsFollowThePage() {
        XCTAssertEqual(ShellDestination.myList.litDockTab, .myList)
        XCTAssertNil(ShellDestination.section(.watch).litDockTab)
        XCTAssertEqual(ShellDestination.section(.watch).selectedChip, .section(.watch))
        XCTAssertTrue(ShellDestination.home.showsChips)
        XCTAssertFalse(ShellDestination.downloads.showsChips)
    }

    func testTheAvatarShowsTheFirstLetterOrADot() {
        XCTAssertEqual(ShellLogic.avatarInitial("  mara"), "M")
        XCTAssertEqual(ShellLogic.avatarInitial(""), "•")
        XCTAssertEqual(ShellLogic.avatarInitial(nil), "•")
    }

    func testTheAppPairsAsAClientTheEngineKnows() {
        XCTAssertEqual(TuvimaAPIClient.phoneClientID, "tuvima-mobile")
    }
}

final class CardDetailTargetTests: XCTestCase {
    func testACardWithOnlyAPlayRouteOpensItsTitleNotTheFile() throws {
        let work = UUID(), asset = UUID()
        let json = """
        {"id":"\(UUID().uuidString)","workId":"\(work.uuidString)","mediaType":"Movies","title":"A film","facts":[],
         "actions":[{"type":"playAsset","label":"Play","assetId":"\(asset.uuidString)","webUrl":"/watch/player/\(asset.uuidString)"}]}
        """
        let card = try JSONDecoder().decode(DisplayCard.self, from: Data(json.utf8))
        let target = cardDetailTarget(card)
        XCTAssertEqual(target.entityType, "movie")
        XCTAssertEqual(target.id, work)
    }
}
