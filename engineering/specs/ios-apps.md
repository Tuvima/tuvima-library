# iPhone, iPad, CarPlay and Apple TV apps (revision of native-apps wave 5)

> **Status:** Built (Locked by Shy, 2026-11-28; built 2026-11-29), awaiting the Local checks; TestFlight and the store wait on the account conversion · **Version:** 2 (of the Apple part of `native-apps.md`) · **Last updated:** 2026-11-29 · **Related docs:** [Native apps](native-apps.md) (Locked, version 1) · [Player controls v1](../../clients/contracts/v1/player-controls.md) · [Apple client README](../../clients/apple/README.md) · Mock-ups: [iOS differences](../design/mockups/ios-differences.html) (approved by Shy 2026-11-28) · Issues #784 (Apple TV), #786 (CarPlay)

## 1. Goal

Bring the iPhone and iPad app to the same screens as the Android phone app (which follows the Dashboard on a phone), add CarPlay and Apple TV, and ship the $4.99 iPhone/iPad app on the App Store. This replaces the thin Apple part of `native-apps.md` (WP14 to WP16) now that a Mac exists; nothing in that spec's Locked meaning changes for TVs, Android or Roku.

## 2. Scope

**In:** iPhone and iPad app (one listing, universal), CarPlay, Apple TV (tvOS), Apple tests in CI, signing, TestFlight, App Store listing.
**Out:** a native editor (Edit opens the Dashboard in Safari, D7), Apple Watch, Mac app, Vision Pro, Photos-library backup, in-app purchases (the app is paid up front).

## 3. Decisions made

- **D1.** The Mac decision is made: Shy's Mac Mini (Apple silicon, Xcode installed, iOS simulators set up) is the build and test machine. This replaces D18 "rent a cloud Mac". *(Shy, 2026-11-28)*
- **D2.** Test devices: an iPhone 18 Pro Max and a regular iPad (a few years old) on the latest iPadOS. Minimum supported version stays iOS and iPadOS 17. *(Shy, 2026-11-28)*
- **D3.** Navigation matches Android and the Dashboard on a phone: top bar, section chips, floating three-tab dock (Home, Search, My List). iPad shows a sidebar with the same names. *(Shy, 2026-11-28, mock sheet screen 1)*
- **D4.** Player screens, lock-screen card, AirPlay button and "Edit in browser" are as drawn in mock sheet screens 2 and 3. Lyrics, Queue and AirPlay are bare icons with small labels. *(Shy, 2026-11-28)*
- **D5.** CarPlay has four icon tabs: Continue, Music, Audiobooks, Playlists (no "Listen" tab: everything in the car is listening). Music holds Recently played, Artists, Albums and Songs. CarPlay's Now playing screen shows the cover, title, artist, album, timeline and Previous/Play/Next with Up Next, Shuffle and Repeat (audiobooks: chapter line, Back 10 s, Forward 30 s, Speed). *(Shy, 2026-11-28)*
- **D6.** The first run asks iOS for local network access with the sentence "Library connects to your server on your home network." If refused, the screen explains how to turn it on in Settings. *(Shy, 2026-11-28)*
- **D7.** Apple developer account: Tuvima is a registered company with a D-U-N-S number; Shy already paid for an individual account and asks Apple Support to convert it to an organization account. Nothing is submitted to the App Store, and the CarPlay entitlement is not requested, until the conversion is done. *(Shy, 2026-11-28; the conversion itself is Shy's, via Apple)*
- **D8.** Commits to `clients/apple` carry a sign-off line with Shy's name and GitHub no-reply address. *(Shy, 2026-11-28)*
- **D10.** Apple TV is built after the iPhone and iPad app; Shy owns an Apple TV. *(Shy, 2026-11-28)*
- **D11.** Apple TV is sold with the phone app (one purchase, one listing family), not separately. *(Shy, 2026-11-29)*
- **D12.** Apple's reviewers get a demo server: a small hosted test server Tuvima controls. *(Shy, 2026-11-29)*
- **D9.** Everything else (Playlists, My List, Places, Details, Search, Downloads, Recently Added, Find another) follows the existing Android and Dashboard designs, with no new mock-ups.

## 4. UI behaviour

Per-screen rules are the mock sheet and the player contract. iPhone-specific:
- Swipe from the left edge goes back; sheets use iOS bottom sheets; iPad keeps all orientations, iPhone is portrait with video rotating to landscape.
- States (empty, loading, error, partly ready, offline) are the same words as Android.
- The contract's car list changes from "Continue, Listen, Audiobooks, Playlists" to the four tabs in D5; Android Auto is updated to match in the same change so the two cars stay identical (WP-A6).

## 5. Data and model changes

None to the Engine. `clients/contracts/v1/player-controls.md` car list updated (D5). `project.yml` gains tvOS target and (later) signing settings; no secrets in the repository.

## 6. Work packets

Depends on: PR 1427 (merged: builds, tests run, local network text).

- **WP-A1. Run the Apple tests in CI.** Add a macOS job that builds the Tuvima scheme and runs the 138 `TuvimaCoreTests`. Files: `.github/workflows/native-clients.yml`. Size: Standard. Done when: a pull request that breaks a test fails the check.
- **WP-A2. Navigation shell.** Top bar, section chips, floating dock, menu, iPad sidebar (mock screen 1), replacing the five-tab bar; Downloads and Settings move to the top bar and menu as on Android. Files: `clients/apple/iOS/MainTabView.swift`, new shell files. Depends on A1. Size: Complex. Done when: simulator screenshots at iPhone 18 Pro Max and iPad match the mock.
- **WP-A3. Players.** Mini player, full Now playing, video player with Picture-in-Picture, panels (Audio and subtitles, Speed, Sleep timer, Bookmarks, Playback settings), Lyrics and Queue, AirPlay route button, lock-screen and Control Center fields per the contract. Files: `clients/apple/iOS/PlaybackCoordinator.swift`, new player views. Depends on A2. Size: Complex. Done when: every contract row shows on the simulator and plays.
- **WP-A4. Lists and gaps.** Playlists (tab and page, Save queue), My List, Places, Recently Added, Home hero card; the audit table lists anything else missing. Depends on A2. Size: Complex (two sittings).
- **WP-A5. Find another and Edit in browser, first connect.** Find another sheet (groundwork exists in `FindAnother*.swift`), "Edit in browser" opening Safari signed in, the first-connect screen with "Find my server" and the refusal message (D6). Depends on A2. Size: Standard.
- **WP-A6. CarPlay.** Four icon tabs and the Now playing buttons of D5, Android Auto matched. Needs Apple's CarPlay Audio entitlement for signed builds; simulator works without it. Depends on A3, D7. Size: Standard.
- **WP-A7. Apple TV (tvOS) app.** New target following the TV player contract and the approved TV panel mock-ups. Depends on A3. Size: Complex. Built after the phone app (D10).
- **WP-A8. Signing, TestFlight and App Store.** Distribution signing with an App Store Connect key, TestFlight build for Shy, store listing at $4.99 ("needs a Library server" in plain words), privacy answers, a demo server for Apple's reviewers (already agreed). Depends on D7 and A2 to A5. Size: Standard. Done when: a TestFlight build installs on Shy's iPhone and iPad.

Order: A1, then A2, then A3 beside A4, then A5, A6, A8, with A7 after the phone app (D10).

## 7. Local checks

- L1 (Mac Mini, simulator): each screen at iPhone 18 Pro Max and an iPad simulator beside the mock sheet; nothing scrolls sideways; touch targets 44 pt or more.
- L2 (real iPhone and iPad): first connect shows iOS's local network question; connects to the home server; video, music and audiobook play; lock-screen card matches the contract; Picture-in-Picture; AirPlay to an Apple TV or speaker; downloads continue in the background.
- L3 (CarPlay simulator, then a real car if available): four tabs with icons, lists with covers, Now playing as D5.
- L4 (Shy): the Apple Support account conversion, then TestFlight install, then store submission.

## 8. Risks and open questions

- **Risks:** Apple's review of a paid app that needs a server (mitigated by the demo server); the CarPlay entitlement can take weeks; converting the account may be refused (then a new organization account, another $99); a future Tuvima ID premium tier may need Apple's in-app purchase and its 15 to 30 percent cut (approximate; verify); Apple's tests depend on a macOS runner (small GitHub cost).
- **Open questions:** none. Android Auto matches CarPlay's four tabs in the same change (WP-A6). Apple TV is built after the iPhone and iPad app (WP-A7); Shy owns an Apple TV for the Local checks. *(Shy, 2026-11-28)*

## 9. Plain English summary

The iPhone and iPad app will look and work like the Android phone app: same top bar, section chips and floating dock, with a sidebar on iPad. We add the players (including AirPlay and the lock screen), playlists, My List and the rest, then CarPlay with four icon tabs (Continue, Music, Audiobooks, Playlists) and an Apple TV app. Everything goes to your phone and iPad through TestFlight before the $4.99 App Store listing, which waits for Apple to convert your account to Tuvima's company account.
