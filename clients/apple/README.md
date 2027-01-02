# Tuvima for Apple platforms

Two applications share the `TuvimaCore` framework: the iPhone and iPad app (scheme `Tuvima`) and the
[Apple TV app](#apple-tv) (scheme `TuvimaTV`). The iOS application includes the CarPlay audio scene. Generate the Xcode project
with `xcodegen generate`, then build the `Tuvima` scheme. A CarPlay Audio managed
entitlement must be granted to the product's Apple Developer account before a
signed CarPlay build can be distributed.

The app consumes only the Dashboard `/api/v1` contract. Tokens are stored in
Keychain, downloaded files are excluded from backup, and signed HLS URLs are
never persisted.

Orientation: the iPhone app is portrait only (`UISupportedInterfaceOrientations` in
`project.yml`); iPad keeps all orientations. Only video playback may rotate: the video
player (the Library video player and the video item in the photo viewer) calls `allowsVideoRotation`, and
`TuvimaAppDelegate` then allows landscape via `OrientationPolicy` until the screen goes
away, when the app is turned back to portrait.

## Screens

The app is laid out as the Dashboard and the Android phone app are on a phone (spec `ios-apps`, WP-A2; mock-up
`engineering/design/mockups/ios-differences.html`), over API v1 only (no Engine port, no service key). It is dark only.
It pairs as the `tuvima-mobile` client, the id every Engine registers for phones.

- **Top bar:** the menu button, "Library", then Downloads, My List and the profile, as bare icons.
- **Chips:** Home, Watch, Read, Listen, View (a Kids profile: Home, Watch, Listen, Read). Collections is in the menu.
- **Dock:** a floating Home, Search, My List; the lit tab is gold. Search covers the screen, with Cancel.
- **Menu:** Home, My List, Recently added, the sections, then Settings, Switch profile and Sign out (a Kids profile has
  no Settings or Recently added). Until the profile is known to be an adult the app shows the Kids shell.
- **iPad:** in a wide window a sidebar replaces the top bar, chips and dock, with the same names and order, plus
  Downloads, Recently added and the profile rows. A narrow window uses the phone layout.

The words and rules are in `Shared/ShellLogic.swift`; the views are `iOS/Shell*.swift`. The list pages' words and rules
(the Android phone app's) are in `Shared/SavedLogic.swift`, `ListenLogic.swift`, `PlaylistsLogic.swift` and
`DetailChildren.swift`, their calls in `Shared/TuvimaAPIClient+Lists.swift`. There is no "Save queue as playlist": the
Engine's route for making a playlist is not under `/api/v1`, so no paired app can call it.

| Page | What it does |
| --- | --- |
| Home | The hero card (the featured titles of `/display/home`: swipe or press the dots; one button that is Play, Resume, Details or Open music, and the My List plus), Continue, a My List row (20 titles; its title opens My List), then the `/display/home` shelves in the order the server gives them. |
| Watch, Read | Page `/display/browse?lane=` with the Dashboard's sort and filter in a sheet. |
| Listen | Songs (search, A-Z, Newest or Artist, Play, Shuffle, a Favorite heart per song), Albums, Artists (opens that artist's songs), Audiobooks, Playlists and Favorites. |
| Playlists | The profile's own playlists as tiles (Pinned, Smart playlist, count and length). A playlist page has Play, Shuffle, Download all and its songs; offline only the downloaded songs play. Playlists are made and changed on the Dashboard. |
| View | The person's own photos and videos (month-grouped timeline, galleries, People, Places, pinch-to-zoom viewer). |
| Collections | The catalogue, one collection's items and a Universe. A Universe opens with its name, a totals line ("3 Series · 14 Works · 2 formats") and its description, then each Series or show in the Engine's order (a heading with its kind and item count, the numbered run, and an "Also in this world" row beneath it; a Series with no numbered run shows only the Also row, never "0 items"), then a read-only Cast (name and "as …" characters) and Adaptations ("Title — Based on Source"), each hidden when empty. The rules are in `Shared/AppLogic.swift`. |
| My List | The saved titles as a poster grid (`/display/grids/personal/my-list`): Continue, kind chips, sort, Select, Remove finished, and Undo for about ten seconds after a removal. A plus or tick sits on every poster, the hero card and Details for a title My List can hold; a press shows at once and is put back if the server refuses. |
| Recently added | The newest titles (`/display/recent`) with Watch, Read and Listen filters (not for a Kids profile). |
| Details | Poster, facts, synopsis, cast and editions; Play or Resume (an album plays its songs, with Shuffle), Download, Download next episodes, Download all, and the My List plus with a "..." menu. The menu ends with **Edit in browser** (below). |
| Search | `/display/search` as you type (from two characters): the top result first, then a heading per kind, each title once; a playlist of your own opens its page. |
| Downloads | The offline library: artwork, title, size, the one mobile size and expiry for each download, Play from the device's own file (no connection needed), Pause and Resume, Delete, and "Download next episodes" for a show. Video uses the `mobile` profile. Settings offers Balanced (96 kbps AAC, default), Small (64 kbps AAC), or lossless FLAC for new audio copies. Music ReplayGain is off by default. Choose Track or Album to reduce loud material using stored tags. Offline audio retains chapter boundaries. A film's Download opens its sheet (see "Film downloads" below). |
| Settings | Server address, profile switch (PIN prompt on a `428`), photo access state, the download storage limit and sign out (removes the device on the server). People are listed first. A Kids profile sees only the people and Sign out (also what an adult sees until the profile list can be read). |

### First connect

The first screen has the app's own **Server address** field, **Connect**, and **Find my server on this network**, with
the photo-access toggle under them. The search browses Bonjour for `_tuvima._tcp` (what the Engine announces) and
lists each server as `http://<name>.local:<port>`; tapping one connects. It shows "Searching your network…", then a
note to type the address when nothing answers in 8 seconds (it keeps looking). iOS asks its local network question the
first time the app searches or connects to a home-network address. If it is refused, for a search or a typed or saved
address, the screen says "Library can't see your server without this. Turn it on in Settings > Library > Local
Network." with **Open Settings**, and tries again when the app comes back. A typed address without `http://` is read as
`https://`, as on Android. A connection error offers **Try another server**. Rules and words:
`Shared/ServerDiscoveryLogic.swift`; browsing and the permission probe: `iOS/ServerDiscovery.swift`.

The Engine announces every server under the same service name ("Tuvima Library"), so two servers on one network may
show as one result; type the other's address.

### Edit in browser

A title's "..." menu has **Edit in browser** (never for a Kids profile, nor before the profile is known to be an
adult). It opens the title's Dashboard page in the default browser; an episode opens through its show. The link carries
no sign-in: the Engine has no route to hand the app's sign-in to a browser, so the browser uses its own and asks if
needed. Rules (ported from Android): `Shared/EditInBrowser.swift`. Books have no browser-reader button, as on Android.

### Offline downloads

Downloads exist only on the device; the Dashboard never stores media. Each person has their own folder (excluded
from backups), and a background `URLSession` does the transfers so they continue with the app closed. Settings
holds the storage limit (2 to 50 GB, default 10 GB); new downloads are blocked once downloads use the whole limit.
The app never writes History: playing a downloaded file records progress on the device, and when a connection is
back the progress is replayed oldest first to `PUT /api/v1/progress/{assetId}` with `offline: true` and
`client_timestamp` (when the Engine kept a newer record the app adopts it). Stored and deleted copies are
reported to `/api/v1/devices/current/downloads` (204 is success; a failed report is retried later), and a copy
that the Engine's list no longer shows has expired and is removed from the device. Photos from View can be kept on
the device too (a gallery's **Keep on this device**, or **Keep on device** on the photo being viewed): the app saves
the 2048 px preview, not the original, to save space, under the same storage limit and in the same Downloads list
(View opens it from the device). Kept photos are fetched in the foreground, one after another, reported with
`kind: "photo"` and a `photo_item_id`, and removed when the Engine's list no longer shows them (the photo was deleted
or this person can no longer see it, and the app then sends the Engine a delete so a hidden row stops counting); a refusal (409) because the device's list is full stops the keeping and says "This device has reached its offline limit."; the photo viewer and the timeline read the device's copy first, and the
timeline falls back to the kept photos when the server cannot be reached. Videos are not kept. On iPhone use Download from book or comic details, then Read in Downloads. Supported copies include
simple text EPUBs, consecutively numbered JPG or PNG comics in CBZ, and unlocked PDFs up to 256 MiB.
Keep the app open until the copy is ready. Earlier EPUB mentions and private notes are available offline.
Position conflicts need review in Library. Device qualification remains pending.

Photos and videos are opt-in. The connect screen has a separate toggle, **Allow access to my photos
and videos**, off by default. Only when it is on does the app add the three `view.*` scopes to the
pairing request. The Engine's pairing screen still asks for approval. A `403` on any photo call shows
"Photo access was not allowed for this device. Re-pair and tick photos and videos to enable it".

The shared `TuvimaCore` framework (built for iOS and tvOS) holds the API client,
wire models and the pure logic (routes, sort and filter queries, photo timeline merging, typed
profile-switch results) so it can be tested without a device.

### Photo backup on iPhone and iPad

Select **Allow photo uploads** when pairing to request `view.upload`. This is separate from the three photo
read permissions. The TV and CarPlay interfaces have no backup settings. In **Photos** or **Settings**, open
**Photo backup**. A sole household member is preselected only when the Engine supplies a default. Otherwise choose
an eligible destination. Grant Photos access, review the selection count, confirm backup and enter the destination
PIN if prompted. Limited access covers only selected assets. Switching the browsing profile never redirects the queue.
A changed assignment pauses work until the phone confirms it and defaults to **New only**. The date uses each
asset’s creation time, so an older image imported later stays outside this selection.

The default is local originals from the camera roll, including videos, over unmetered Wi-Fi. Album selection
deduplicates overlapping assets. iCloud downloads require separate consent and follow the device’s Photos settings.
PhotoKit streams original resources into protected staging outside iCloud Backup. The app sends at most 4 MiB at
a time through a background URL session. The server’s acknowledged offset wins on reconnect. Local progress is
scoped to the server, paired device, destination, assignment revision and PhotoKit source revision. Background
discovery depends on iOS scheduling. Open the app after a force quit. **Turn off backup** drops local progress
while leaving the server assignment and media intact.

A logical photo is counted only after every resource returns a filing or duplicate receipt with a matching
SHA-256 digest and byte count. Live Photo motion, RAW pairs and PhotoKit-provided AAE and XMP files
(up to 16 MiB per sidecar) must resolve to the verified primary photo’s item. Unsupported resources remain
unverified. If an attachment fails, a retry uses the local receipt for the original. There is no remote
deletion feed. A receipt records a successful upload at that time and does not prove a complete restore.

Switch to the destination profile to open **Backup queue**. Swipe left on a failed item to skip that
revision, or choose **Retry all** to retry outstanding work. **Undo** restores the latest skip and
**Restore all** returns every skipped item to the queue. Skips survive a restart and never count as
verified. **Backup history** keeps up to 30 recent activity entries on this device. Progress reports
send aggregate counts and state to Dashboard without filenames or Photos
identifiers. The app never removes Photos originals.

Before releasing cleanup, test on physical devices with a 400-item mixed library, including RAW, Live Photos,
HDR and iCloud-only assets. Interrupt a large transfer at 42%, restart the app and server and compare source
hashes, offsets, companion sets and owner IDs. Repeat with limited access, an album overlap, a browsing switch,
a reassignment, revocation, low storage, a locked device, power and Wi-Fi changes, and active playback. Exercise
VoiceOver and large type on both settings entry points. Confirm a full restore before enabling any removal flow.

### Find another

On iPhone and iPad, the video's **Audio & subtitles** panel has **Find subtitles…** and the **Lyrics** panel has
**Find lyrics** (no lyrics yet) or **Find another** (footer). Each shows only when the Engine's sources check answers
`Ready` and the item is not a download. The sheet lists the results with their checks; the best match is read at once
and a tap reads and selects another; **Language** (subtitles only) searches again; **Use this** applies it, **Cancel**
or a swipe down closes. The video pauses behind the sheet; after Use this the new subtitles or lyrics show at the same
position.

- `Shared/FindAnotherModels.swift`: the wire shapes from `Contracts/Playback/TextTrackResponses.cs`, decoded with
  `.convertFromSnakeCase`. The routes are in `Shared/TuvimaAPIClient.swift` and `ClientRoutes`.
- `Shared/FindAnotherLogic.swift`: the read-once rule (with a one-second rest for a television's focus) and the words.
- `Shared/FindAnotherSheetModel.swift`: the sheet's state, entry-row rule and language list.
- `iOS/Player/FindAnotherSheet.swift` draws it. Apple TV draws its own window (`tvOS/Player/TVFindWindow.swift`).

## Apple TV

Spec `ios-apps` WP-A7. Scheme `TuvimaTV`, tvOS 17 or later, bundle id `com.tuvima.library.tv`, shown as "Library",
dark only. It pairs as the `tuvima-tv` client with device class `television`, talks only to the Dashboard's `/api/v1`,
keeps tokens in the Keychain and sends the sign-in only to the person's own server.

```bash
xcodegen generate
xcodebuild -project TuvimaApple.xcodeproj -scheme TuvimaTV -destination 'generic/platform=tvOS Simulator' CODE_SIGNING_ALLOWED=NO build
```

The screens are the Android TV app's (`clients/android/tv`), and no others:

| Screen | What it does |
| --- | --- |
| Connect | The server address, the optional photos and videos tick, **Connect**, and **Find my server on this network** (the iPhone app's search; Android TV has no search for a server). |
| Pairing | The address to open, the code, and "Waiting for approval…". |
| Home | Watch, Read and Listen buttons, a Search field, then Continue, the Home shelves, Collections and View (the newest photos, or why they are not shown). A lane opens as the same page with the lane's shelves. |
| Search | One column of results, each title once. |
| Details | Title, facts, description, **PLAY** (only when the pressed card named a playable file) and **UNIVERSE**. |
| Collection | Its titles as a grid, with **MORE**. |
| Universe | Totals, each Series as a row with "Also in this world", read-only Cast and Adaptations. |
| Photo | One photo (a video shows its picture) with PREVIOUS and NEXT. |
| Error | "Library needs attention" and **Connect again** (forgets the sign-in). |

The remote's Back button goes to the page before (there are no on-screen Back buttons). As on Android TV there is no
playlists page or profile switch; a paired television changes person only by pairing again. Home has a **SETTINGS** button with one choice,
**Match frame rate and resolution** (off until turned on, kept on this Apple TV only under `tv.matchFrameRate`; spec `hdr-and-surround`, D5).
With it on, a film or show asks the Apple TV for its own frame rate when it starts (`TVDisplayMatch.requestedRate` from the manifest's
`technical.frameRate`, then `AVDisplayManager.preferredDisplayCriteria` built with the stream's video format in
`tvOS/Player/TVPlayerController+Display.swift`) and the screen goes back to the system's choice when the player closes; tvOS picks the mode and
the picture size itself, and the system's own Match Content settings still apply.

**Smaller Home rows** (spec `tv-speed-and-remote-navigation`, D7): Home asks for `limit=12` (`TVRowPaging.pageSize`); a row the Engine cut has
`hasMore`, and drawing a card within four of the last loaded one reads the next 12 from `/display/shelves/{key}?offset=&limit=` and adds them to
the row in place (`TVPagedShelf`). A failed page says so under the row's title and is tried again when a card near the end is next drawn.

The player (`tvOS/Player/`) follows the contract's **Televisions** section and the approved mock-up
(`engineering/design/mockups/tv-player/tv-player-panels.html`), drawn at the mock's own sizes (text below 24 in the
mock is 24). It draws its own focus: one invisible view takes the remote's presses and swipes
(`TVRemoteInput.swift`) and the pure rules decide what happens, in `Shared/TVPlayerLogic.swift` (key map, focus,
tools), `TVPlayerPanels.swift` (panel rows and keys), `TVFindAnotherKeys.swift` and `TVBrowseLogic.swift`, tested in
`TVPlayerTests.swift`. The system's Now playing card and remote commands carry the contract's lock-screen fields, and a
Vault item shows nothing. The playback preferences are read from the Engine; skips, speed, Autoplay, subtitle look and
memory, the timeline choice and Repeat stay on the television per person.

The icon and Top Shelf pictures in `tvOS/Assets.xcassets` are made from `assets/images/tuvima-icon.svg` on the dark
background.

## CarPlay

Spec `ios-apps` D5 (WP-A6). The rules are in `Shared/CarLogic.swift` (tests in `CarLogicTests.swift`), drawn by
`iOS/CarPlaySceneDelegate.swift`. Four tabs, the same as Android Auto: **Continue**, **Music** (Recently played,
Artists, Albums, Songs), **Audiobooks** and **Playlists**. Every list row has a small cover (the four rows inside Music
have a symbol). Lists are audio only, at most 50 rows or the car's own limit, and the stack stays within five
templates. A song plays its list from there; an audiobook plays alone. Pairing, signing out and a profile switch reload
the tabs; a list that cannot be read shows **Try again**, and a title that cannot play says why in an alert.

**Now playing** is the system's screen, fed like the lock screen. Music: Previous, Play, Next, Up Next, Shuffle and
Repeat, with artist and album as two lines. Audiobooks: the chapter on the second line, Back and Forward by the
profile's skip seconds (the previous and next track commands are off while the car is connected, so the transport
shows the skips), Previous and Next chapter as card buttons when the book has chapters, Speed, and Up Next when
something follows. A locked Vault item shows nothing. There is no video. Turning those commands off means a steering wheel or
headset Next no longer jumps a chapter while the car is connected; check on a real car what it does instead.

Not possible today: an in-car **search**. CarPlay's search template is for navigation apps and ends an audio app that
uses it (so does the information template). An audio app searches by Siri ("assistant" row in a list), which needs the
Siri capability and a SiriKit media intents extension; neither is set up, so there is no search button or voice
request. Offline, downloaded titles are not listed in the car. Signed builds need Apple's CarPlay Audio entitlement
(not requested yet); the Simulator's CarPlay screen (I/O, External Displays) needs a signed-to-run-locally build.

## Watch Together

Spec `watch-together-v5`, WP6. The iPhone, iPad and Apple TV apps can receive a Watch Together invitation, join, play in step
(pause, seek, speed and episode change both ways) and leave, over the Engine's existing `/api/v1/watch-together` routes only (no
new Engine work, no live channel: the apps poll). The rules are in `Shared/` so they are tested without a player, and port the Android
core (`WatchTogether*.kt`) and the Dashboard's `WatchTogetherAdvicePlan` and `WatchTogetherLocalActionDetector`:

- `WatchTogetherModels.swift`: the wire shapes, the answer type (`WatchTogetherCall`: ok, refused with the Engine's own sentence, or
  down) and the seven-call `WatchTogetherServing` protocol. `TuvimaAPIClient+WatchTogether.swift` holds the routes, the calls and the
  real `WatchTogetherEngine`.
- `WatchTogetherRoom.swift`: the one room this app is in and the invitations waiting. `GET /invites` about every 2 seconds while no
  room is joined; in a room the player's place goes to `POST /report` about every 2 seconds and a newer `version` in the answer
  triggers `GET /sessions/{id}`; a player that cannot report reads the session every 2 seconds, and a 404 or not-member answer means
  the room ended.
- `WatchTogetherSync.swift` and `WatchTogetherDriver.swift`: the advice plan (none, nudge, seek, hold onto play, pause, seek and
  speed), the local-action detector (what the person did goes to the room; what the room made the player do never echoes back) and
  the driver that looks at the player every half second through a `WatchTogetherPlayerPort`.

**iPhone and iPad** (`iOS/WatchTogetherViews.swift`, `iOS/Player/PlaybackCoordinator+Together.swift`): an invitation card floats
over the shell ("Maya invited you to watch together", the title, Join, Not now; a refusal such as "ask a parent" is said in the
card). Join opens the title in the one video player. A small strip over the picture shows "Together", everyone in the room, who just
paused or jumped, "Catching up" and the slow-connection note, with **Leave** (the person carries on alone). Closing the video also
leaves the room. Going to the background pauses the video and stops looking, so that pause is not sent to the room. Picking another
episode in the Episodes panel changes it for everyone.

**Apple TV** (`tvOS/TVWatchTogether.swift`, `tvOS/Player/TVPlayerController+Together.swift`): an invitation covers the screen while the
person is browsing, with **Join** (focused) and **Not now** (the Menu button is Not now). Inside a room the television follows the room
only: Previous, Next, the Episodes tool and the end card's auto-play are off, and the end of an episode waits for the room's next
title instead of closing. The tool row ends with **Leave Watch together** (a television has no Leave button to point at); Back from
the player also leaves. A line about the room (it ended, a join was refused) stays 8 seconds.

Not done here: the invitation card while the video is on screen (nothing is asked then), and a check on a real
device: this code was written without a Swift compiler and has not been built or run.

### Watch Together chat (spec `watch-together-v5`, WP9 and WP10)

Same behaviour as the Dashboard's chat. The Engine only reports whether chat is on (`GET`/`POST .../sessions/{id}/chat`), holds the
first-use card and this profile's answer (`GET`/`PUT .../chat/card`) and signs a seat ticket (`POST .../chat/seat`); the words go
straight to Tuvima Social over a `URLSessionWebSocketTask` whose first frame is `{ t: "join", ticket, pass }`. A locally signed-in app
(status `hidden`) shows nothing about chat. Nothing is stored: the 6-hour chat pass, the names and the messages live in memory.

- **iPhone**: a chat button (only when chat is not hidden) opens a sheet; **iPad**: a docked panel. First-use card (Chat, Not now), messages,
  reactions row, mute and block, the caps notes, "Chat is unavailable" and "Chat is paused". When the pass ends a quiet "Sign in
  again to keep chatting" shows and playback is never interrupted; with Tuvima ID but no pass the app shows the large device sign-in code.
- **Apple TV**: read-only. A Chat tool in the player's tool row opens a panel (card, latest messages, four reactions, "Chat on your
  phone", the sign-in code at sofa size) and a three-line strip sits over the picture. No mute, block or writing.

Shared logic (`WatchTogetherChat*.swift`, `TVChatPanel.swift`) is in `Shared/` with XCTests (`WatchTogetherChat*Tests.swift`,
`TVChatPanelTests.swift`). The Swift in this wave was written without a Swift compiler: it has not been built, and its tests have not
run. Gaps: no Engine route hands a native app a chat pass, and the apps learn Tuvima ID's address and their client id from the Engine's chat status
(`tuvimaIdAddress`, `tuvimaIdClientId`; `TuvimaIDChatPass.learnTuvimaID`), and until a status gives both the code step reads "Chat is unavailable". The code-screen wording
("Approve this code at Tuvima ID to chat") is new and not in a spec.

## Signing, TestFlight and the App Store

`release/testflight.sh` archives the iPhone and iPad app, signs it with an App Store Connect key read from the
environment and sends it to TestFlight; `--check` makes an unsigned Release archive with no Apple account. No signing
value or key is stored here. Version and build number are `MARKETING_VERSION` and `CURRENT_PROJECT_VERSION` in
`project.yml`. The app icon is drawn from the brand mark by `release/make-app-icon.swift`. A distribution build leaves
out the CarPlay entitlement until Apple grants it (`TUVIMA_CARPLAY=1` then). By-hand steps:
`engineering/validation/native-apple-testflight-2026-11.md`.

## Tests

`Tests/TuvimaCoreTests` holds XCTest sources (route building, wire-fixture decoding against
`tests/fixtures/native-client-v1`, and a test that the Listen root loads and the queue follows a profile
switch), and `OfflineLogicTests.swift` (the offline rules above and the device-downloads and next-episodes fixtures) and
`PhotoOfflineLogicTests.swift` (kept photos: the storage limit, the purge rule, kinds and reports) and
`FindAnotherTests.swift` (Find another: wire models, routes, the one-second reading rule and row wording) and
`FindAnotherSheetTests.swift` (the phone sheet), `TVPlayerTests.swift` (the television's keys, focus, panels, Find
another focus and browse rules), `ServerDiscoveryTests.swift` (first connect),
`EditInBrowserTests.swift` and
`ListsFixtureTests.swift` and `ListsLogicTests.swift` (the list pages' wire shapes, routes, rules and words) and the
`WatchTogether*Tests.swift` files (Watch Together's wire shapes, advice plan, detector, room and player driver, against a
hand-written stand-in for the Engine). The `TuvimaCoreTests`
target in `project.yml` runs them on a Mac and CI runs them on every change that touches the apps
(`.github/workflows/native-clients.yml`, job **iOS and CarPlay**, which also builds the Apple TV app). After `xcodegen generate`:

```bash
xcodebuild test -project TuvimaApple.xcodeproj -scheme Tuvima -destination 'platform=iOS Simulator,name=iPhone 18 Pro Max' CODE_SIGNING_ALLOWED=NO
```

## Player

Every Apple player follows the shared contract in
[`clients/contracts/v1/player-controls.md`](../contracts/v1/player-controls.md). The rules that do not need a screen
(button order per media, the previous-restarts rule, queue order, speeds, Sleep timer, lock-screen fields and which
remote commands are on, next episode and end card, lyrics and subtitle files) are in `Shared/` with tests
(`PlayerRulesTests.swift` compares them with the contract's tables), so CarPlay and Apple TV can reuse them.

**iPhone and iPad** (spec `ios-apps`, WP-A3; `iOS/PlaybackCoordinator.swift` and `iOS/Player/`):

- One queue (next, previous, shuffle, repeat, auto-advance) over streams and downloads. A download keeps its place on
  the device; a stream sends a heartbeat. A song starts at the beginning in a list; books and video resume.
- A 56 point **mini player** above the dock, and a full **Now playing** (close chevron or swipe down, "Playing from",
  the "..." menu, Like, Dislike and Favorite for a song). Music has Shuffle, Previous, Play, Next, Repeat, then
  Lyrics, Queue and AirPlay; an audiobook has its five buttons, then Chapters, Speed, Sleep timer, Bookmarks and
  AirPlay.
- A **video player** that rotates to landscape: five transport buttons, Audio & subtitles, Episodes or Lessons,
  Bookmarks, Playback settings, Picture in Picture, AirPlay, the Engine's WebVTT subtitles drawn over the picture,
  paused details, Skip Intro and Skip Credits, and the end card.
- Panels are bottom sheets. The lock screen and Control Center card and commands follow the contract's table; a Vault
  file sends no metadata.
- Preferences are read from the Engine; skips, speed, Autoplay, subtitle look and memory, the timeline choice and
  Repeat stay on the device per person.

Gaps for **iPhone and iPad**: "About lyrics sources" and "Add a lyrics file";
Go to album and Go to artist on a queue row (the queue has no album or artist id); music Bookmarks (the Engine refuses
them); bookmarks made offline; the lesson end card's homework block; brightness and volume slides on the video. A play
from a poster button knows only the file and its title, so it has no second line, Favorite, Bookmarks or Episodes (open
the title's page for those). Subtitles and chapters of a download need the Engine; picture subtitles cannot be switched
on. iOS decides which of the skip and track buttons its lock screen draws when both are on.

**Apple TV** (spec `ios-apps`, WP-A7; see [Apple TV](#apple-tv)) has the five transport buttons, the tool row,
the 700 wide panels (Episodes, Audio & subtitles with Subtitle appearance and Find subtitles…, Bookmarks, Playback
settings, Chapters, Lyrics), paused details, the end card and the Find another window. A card with no countdown (after
Cancel, or with Autoplay off) closes on a second Cancel or Back, as on the iPhone, so Back is never trapped. A held
arrow repeats; a swipe on the touch surface moves focus; Rewind and Fast-forward come from remotes that have them.

Gaps for **Apple TV**: it has been run on the tvOS 27.2 simulator (connect, pairing, Home, a film and its panels, and a set of test clips in every common format: see `engineering/validation/batch.md`) but not on a television; an MP4 whose HEVC picture is labelled hev1 shows no picture (issue 1507), a 4K HDR film repackaged from an MKV was refused by the simulator (issue 1510), and AirPlay of a converted film cannot work because the other device cannot send this app's sign-in; no queue, so one song plays at a
time (Shuffle only shows its state, Repeat replays the song, music Next is dimmed); no Lessons list or Homework block
(no route returns them); an audiobook has Chapters only (no Speed, Sleep timer or Bookmarks tool, as on Android TV);
picture subtitles are not listed; no hidden-title (Spoilers) rule; the home and outside address are not switched
between as Android does; VoiceOver hears the focused player control but does not move it; a search result or a card
without a playable file has no PLAY button.

**Film downloads** (spec `mobile-versions-of-films` WP6). A film's Download is one more icon in its page's icon row and opens a sheet that reads `GET /films/{workId}/versions` (the Engine's `FilmVersionsDto`, pinned by `tests/fixtures/native-client-v1/film-versions.json`; this route is the Dashboard's own and is not under `/api/v1`). The sheet states where the Mobile copy stands in the Dashboard's words ("Ready to download · 0.7 GB", "Preparing · about 40 minutes", "Waiting for tonight", "Paused", "Not enough space", "Checking this computer", "Trying again", "Not available · folder is read-only"), what the copy holds, and a Download button. The words come from each version's own `queue_state` and `estimate_minutes` in that answer. A device always downloads the Mobile copy (`mobile`); High is never downloaded, so when a film also has a finished High copy the sheet only lists it with its size ("also on your computer, only plays on your home network"), and only versions that exist are listed. Mobile copies never expire, so the sheet says they stay until you remove them. The words are pure functions in `Shared/FilmVersions.swift` (`FilmVersionWords`), mirrored by Android's `FilmVersionWords`, and tested in `FilmVersionsTests.swift`. Episodes, music and audiobooks keep downloading at once with no sheet.
