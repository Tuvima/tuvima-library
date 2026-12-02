# Library for Roku

This is a native SceneGraph/BrightScript client. Sideload the `clients/roku`
directory as a development application, or package it through the Roku
Developer Dashboard.

The client implements server entry, device pairing, browse rows, search-ready
API plumbing, details metadata, HLS/direct playback, captions supplied by the
manifest, heartbeats, and resume. Roku does not provide a Keychain-equivalent;
the refresh token is stored in the device registry with the minimum consumer
scopes and remains protected by server-side rotation, replay revocation, and
device revocation.

## Package, artwork and store paperwork (spec native-apps, WP13)

Build the channel package offline (Node only, no Roku tools, no zip program):

```
node tools/Package-RokuChannel.mjs            # writes clients/roku/dist/library-roku.zip (git-ignored)
node tools/Package-RokuChannel.mjs --out some/place/library-roku.zip
```

It checks the manifest first (required fields, every `pkg:/` image present) and then zips `manifest`, `LICENSE`, `source/`,
`components/` and `images/`. By hand, from `clients/roku`: `zip -r -X ../../library-roku.zip manifest LICENSE source components images`.
`README.md`, `store/` and `dist/` never go in the package. To sideload it: turn on developer mode on the Roku, open
`http://<roku-ip>` in a browser, sign in with the developer password, choose Upload and pick the zip.

| Manifest field | File | Size (pixels) |
| --- | --- | --- |
| `mm_icon_focus_hd` | `images/channel-poster-hd.png` | 336 x 210 |
| `mm_icon_focus_fhd` | `images/channel-poster-fhd.png` | 540 x 405 |
| `splash_screen_hd` | `images/splash-hd.png` | 1280 x 720 |
| `splash_screen_fhd` | `images/splash-fhd.png` | 1920 x 1080 |

The pictures are drawn from `assets/images/tuvima-icon.svg` and `tuvima-logo.svg` by `node tools/Make-TvStoreImages.mjs`
(no packages; it reads the two SVG files itself). `splash_color` is `#09080D`, the app's dark base. These sizes are the ones
this build knows from Roku's Channel artwork page; Roku can change them, so confirm them there before the first upload (the
checklist has the step). The list lives in one place, `tools/Make-TvStoreImages.mjs`, and
`tests/build/tv-store-packages.test.mjs` checks the files against it.

The listing text, privacy answers and category choices are in [`engineering/validation/native-tv-store-listing-2026-11.md`](../../engineering/validation/native-tv-store-listing-2026-11.md); the
steps a person must do by hand are in
[`engineering/validation/native-tv-store-submission-2026-11.md`](../../engineering/validation/native-tv-store-submission-2026-11.md).

### Open question for Roku: sign-in

Public publication is blocked until Roku answers this, and nothing here guesses the answer.

- **What the app does today.** The person types the server address; the Roku shows a short code and the Dashboard address
  (`POST /api/v1/oauth/device_authorization`); an administrator approves the Roku in the Dashboard in a browser on another device;
  the Roku polls `POST /api/v1/oauth/token` until approved. There is no account with Roku or with Tuvima, and no password is
  typed on the TV.
- **What is not known.** Whether Roku's current certification criteria for on-device authentication accept this
  browser-approved device flow for a channel that has no Roku-hosted sign-in, and whether Roku requires anything extra
  (for example a particular sign-in screen wording, a way to sign out on the device, or its account-linking service).
- **What to do.** Ask Roku through the Developer Dashboard's channel review or developer support before submitting, quoting the
  steps above, and record the answer (and the criterion's number) here and in
  `engineering/validation/native-tv-store-submission-2026-11.md`. If Roku refuses the flow, that is a decision for the product owner
  and a new work packet; do not change the flow to fit a guess.

## Home rows, photos, and profiles

Home shows Continue first, then the home shelves, then a Collections row and a
Photos row. Select a collection to browse its items (Back returns to Home).
A Collections entry that is a Universe (its `group_type` is `universe` and it
carries a Wikidata QID in `universe_qid`, or a QID-shaped `system_key`) opens
that Universe's Series list (`GET /api/v1/universe/{qid}`): one tile per Series
in the Engine's order, showing the item count, or "Also in this world" with its
count when the Series has no numbered run of its own (never "0 items"). Select a
Series to see its items; Back returns to the Series list, and Back from the list
returns to Home. Roku shows Series only: no cast, adaptations or totals. A
Universe the profile cannot see shows the usual error text.

Up and down move between rows and the top buttons; left and right move inside a
row. Photos open in a full-screen viewer: left and right step through the row,
Back closes it. The preview JPEG is fetched by the app with the bearer token
and saved to `tmp:/`, because a Roku `Poster` cannot send headers. A `403` on a
photo call shows that photo access was not allowed; re-pair and tick photos and
videos. Photo videos are not played, and Roku does not download for offline use.

The Profiles button lists the people this paired app may switch to
(`GET /api/v1/devices/current/profiles`) and switches with
`POST /api/v1/devices/current/switch-profile`. A `428` opens a PIN dialog, `403`,
`409` and `429` show a plain message. The app requests the
`view.personal.read` scope at pairing; the person must still tick the photos
and videos option.

## Remote rules and settings (spec tv-speed-and-remote-navigation, WP2 and WP4)

The rules live in `components/NavLogic.brs` (pure: no nodes, no `m`, no network) and are drawn by `MainScene.brs`;
`tests/build/roku-navigation.test.mjs` checks them in CI.

- **Back goes up one level.** Collection or Series items go back to the Universe's Series list or Home; a lane (Watch, Read, Listen)
  and Universe Series list go Home; search results go to the keyboard, and the keyboard goes back to the list it came from (Home
  once results replaced it); Profiles and Settings return to the list; the pairing code goes back to the address screen. Only Back on
  Home (or on the address screen) leaves the app, and only after a "Leave Library?" dialog (Stay, Exit; Stay is focused first).
  `main.brs` ends the app when the scene sets `exitRequested` after Exit.
- **Focus never jumps when content finishes loading.** If focus is already on the list screen (the rows or the top buttons) it
  stays there; it moves to the rows only when it was somewhere else. Each list remembers its focused item per view
  (`m.focusMemory`), so Back to Home returns to the tile that was open and a reload puts focus back on the same item (clamped to
  the new content).
- **Long rows.** Rewind and Fast-forward jump 10 tiles along the focused row and wrap at the ends; a line at the right of the
  detail text shows "3 of 48 · Rewind or Fast-forward jumps 10" for any row longer than 10.
- **Play on a tile.** The Play key on a focused tile starts it (the same path as Select on a title). Select is unchanged:
  Roku has no title page, so Select on a title also plays; a collection, a Universe, a Series or a photo is opened with Select
  and ignored by Play.
- **PIN.** The profile PIN screen is Roku's own `PinDialog`. Number keys from a USB keyboard or the Roku mobile app keyboard
  (`lit_0` to `lit_9`) fill it, and Backspace removes the last digit. The dialog is four digits wide.
- **Previous and Next** in the player already exist (see Player controls).
- **Settings** (top button, per device, kept in the registry): **Row density** (`row_density`: normal, compact, large; compact
  is smaller tiles and three rows, large is bigger tiles in one row) and **Reduce animation** (`reduce_animation`: on or off).
  With no saved choice, Reduce animation starts on for a low-end device: one that draws with the older `directfb` graphics
  platform or runs its UI at 720p (`roDeviceInfo`). Reduce animation switches the row list to fixed focus and stops the
  placeholder pulse.
- **Smaller Home rows** (spec `tv-speed-and-remote-navigation`, D7). Home asks for `?limit=12` (`navRowPageSize`); a row the Engine cut
  has `hasMore`. When the focus is within four tiles of the last loaded one (`navShouldLoadMore`), `maybeLoadMoreRow` reads the next 12 from
  `/api/v1/display/shelves/{key}?offset={tiles held}&limit=12` and `appendHomeRow` adds them to the row in place (and to the page kept for
  when Home is drawn again). A page that fails says so in the status line and is asked for again when the focus next nears the end.
- **Frame-rate matching is not offered** (spec `hdr-and-surround`, D5): a Roku channel has no way to ask for a display mode or refresh
  rate. The Roku system does it itself through its own "Auto-adjust display refresh rate" setting (Settings, System, Advanced display
  settings), which a person turns on once for every channel.
- **Placeholders.** While a list loads, quiet grey tile shapes in the list's density stand where the rows will be; a failed load
  puts the previous list back.

Not checked on a device (no Roku is available to the build): that the Scene receives `lit_*`, Back, Play, Rewind and
Fast-forward while the RowList or a dialog has focus, that writing `PinDialog.pin` refreshes the dots, the RowList
`jumpToRowItem` and `focusAnimationStyle` / `rowFocusAnimationStyle` values, a hidden RowList keeping focus under the
placeholders, the density layouts, and that appending tiles to a RowList row keeps the focus where it is (smaller Home rows).

## Player

The player follows the shared contract in
[`clients/contracts/v1/player-controls.md`](../contracts/v1/player-controls.md)
(transport order and names, skip defaults of 10 seconds back and 30 forward, tool
order, panel names, paused details, end card and the television key map) and the
approved layout
[`engineering/design/mockups/tv-player/tv-player-panels.html`](../../engineering/design/mockups/tv-player/tv-player-panels.html)
(spec `native-apps`, WP6). Video (an episode, a film or a folder video) gets its own
controls; music and audiobooks keep Roku's own playback screen and the Lyrics
panel (see below).

### Player controls

The controls are drawn by `PlayerOverlay` (with `TransportButton` and `ToolPill`)
from a model made in `components/PlayerLogic.brs`; `components/PlayerControls.brs`
keeps the state of the playing video and reads the remote. `PlayerLogic.brs` has no
screen, no `m` and no network, like `FindAnotherLogic.brs`.
`tests/build/roku-player.test.mjs` and `tests/native/Test-RokuClient.ps1` check the
words, the order, the keys and the package.

- **Overlay.** The title and the one line ("S1 E1 · The First Wish · 22 min",
  "2019 · 1h 52m") at the bottom left on a local gradient, the timeline with the time
  played and the time left, the five transport buttons (Previous, Skip back, Play,
  Skip forward, Next; Play is the largest and focused first; Previous and Next are
  dimmed in place, and always dimmed for a film because a Roku film has no queue),
  then the tool row: Episodes (only for a show that lists its episodes), Audio &
  subtitles, Bookmarks (only when the Engine gave the item's work), Playback
  settings. The overlay appears on any key and hides after 5 seconds, never while a
  panel, the Find window or the End card is open, nor while paused. While paused, an
  episode also shows its description.
- **Keys.** Left and Right on the timeline, and Rewind and Fast-forward anywhere,
  skip by the profile's seconds (10 and 30 by default). Up and Down move between the
  timeline, the transport row and the tool row; Select presses; Play is play/pause.
  Back closes the open panel first (a nested view goes to its root first), then
  hides the overlay, then leaves the video. Options (`*`) still opens Audio &
  subtitles.
- **Panels** (`SidePanel`, 700 of the 1920 pixels at the right edge, full height,
  fixed header with Close, a scrolling middle, a fixed footer; the controls stay to
  its left and the tool that opened it stays highlighted; Right moves from the tool
  row into the panel and Left returns):
  - **Episodes** (`GET /api/v1/details/tvShow/{showId}`): Season row (Left and Right
    change the Season), the count, a row per episode with "Playing · 2:23 of 22:41",
    "Paused · 4:10 of 22:00" or its length and synopsis, the "Up next" chip, and the
    Autoplay next episode switch. Previous and Next use the same list.
  - **Audio & subtitles**: the existing rows, now in the shared panel with a check
    on the row in use, and the footer row Find subtitles… (see below).
  - **Bookmarks** (`/api/v1/player/audiobooks/{workId}/bookmarks`, the Engine's route
    for videos too): **Mine | Global** from the Engine's `isYours` and `inEveryone`
    (the choice shows only when a Global set exists; Mine first), "Bookmark at
    {time}" (saves at once, at the time it was pressed, with no note), a row per
    bookmark (Select jumps to it), Show on timeline (ticks on the timeline), and the
    two empty states. The Options key on a row of Mine opens **Edit** (rename with
    Roku's keyboard dialog) and **Delete** (asks once: Delete or Keep). There is no
    note field and no search box: a remote cannot type.
  - **Playback settings**: Skip back (5, 10, 15, 30), Skip forward (10, 15, 30, 60),
    Playback information, and the footer Reset playback preferences.
- **End card** (an episode with a next episode, in its last 10 seconds): "Up next",
  "Starts in {0} seconds" (autoplay on; with autoplay off the card stays and has no
  countdown), the next episode's title with "Next episode", Cancel and Play now
  (focused). Back cancels. When the episode ends with autoplay on, the next episode
  starts.
- **What stays on this Roku.** The profile's playback preferences are read-only for
  a paired app, so the profile's skip seconds and Autoplay next episode are read from
  `GET /api/v1/devices/current/playback-preferences`, and a choice made in Playback
  settings or on the Autoplay switch is kept in the Roku's registry
  (`skip_back`, `skip_forward`, `autoplay`) and wins on this device. Reset playback
  preferences deletes those three keys.
- **Images.** The round buttons and icons are plain white shapes in `images/`, made
  by `node tools/Make-RokuPlayerIcons.mjs` (no packages) and tinted by the player.

### Player gaps (recorded, not built)

- **Playback speed** is not a row of Playback settings: Roku's player cannot change
  speed (the app pairs with `supports_playback_speed: false`), and a tool the app
  does not support is absent. Picture in picture, Volume, Fullscreen and Close are
  absent by the contract's television rules.
- **Subtitle appearance** (the footer row of Audio & subtitles) is not built: Roku
  draws captions with the system's own Settings > Accessibility > Captions.
- **Audio rows** show the language only; Roku does not give the track's facts
  ("Dolby Atmos · 7.1"), and commentary and audio-description tracks are not moved to
  the end.
- **Lessons and Homework**: a folder video gets a film's controls and the line "title
  · length". There is no Lessons panel, no "Next lesson" end card and no Homework
  block, because the Engine has no route for them yet.
- **Stills and frames**: episode stills, bookmark frames not drawn (the frame from
  the bookmark's moment, which the contract shows on each row) and the End card's
  still are not drawn either. A Roku `Poster` cannot send the bearer header, so each picture would
  have to be downloaded to `tmp:/` first, as photos are. The rating card at the top
  left is not shown either (the item answers carry no rating).
- **Bookmarks**: the label "Bookmark at {time}" shows the time when the panel last
  drew (opening it, or after a save); the bookmark itself is saved at the time of the
  press. Edit has no note field.
- **Music and audiobooks** have no full-screen Now playing (no cover, title line,
  timeline or Queue panel, no Chapters or Sleep timer, no Bookmarks): a song plays in
  Roku's own playback screen and only gets the Lyrics panel on Options (see below).
  That is a gap for a later packet.
- **Not checked on a device** (no Roku is available to the build; Local checks):
  focus movement between the overlay and the panel, the white focus rings and the
  tinted icons, text sizes from the sofa, the `KeyboardDialog` rename, the `Dialog`
  menus, `roUrlTransfer` PUT and DELETE for renaming and deleting a bookmark, and the
  Rewind and Fast-forward keys reaching the scene while the video node has no focus.

### Audio & subtitles and Find another

While a video plays, the Audio & subtitles tool (or the remote's Options (`*`) key)
opens the Audio & subtitles panel on the right (`AudioSubtitlesPanel`, which fills the
shared `SidePanel`): Audio rows when the video has more
than one track, then Subtitles (Off, then each subtitle track the Engine has),
then the footer row **Find subtitles…**. The footer row is shown only when
`GET /api/v1/stream/{asset}/text-tracks/sources?kind=subtitles` answers `Ready`.
A subtitle track is fetched with the bearer token, saved to `tmp:/`, and the same
stream is started again at the same position with it attached.

**Find subtitles…** opens the full-screen Find another window
(`FindAnotherWindow`, spec `find-another-on-tv`): the list on the left, the first
lines of the focused result on the right, **Use this** and **Cancel** at the
foot and one **Language** button (the profile's `subtitleLanguage`, with a short
list of languages to switch to; no typing). The best match is read at once; any
other row is read only after focus has rested on it for one second (a `Timer`
restarted on every focus change), once per window. Select on a row opens its
words in full and moves to **Use this**; Back closes the language list, then the
full words, then the window. **Use this** posts `alternatives/choose`, reloads the
text tracks and switches the new one on.

All wording, the dwell rule, the read-once cache and the key map are in
`components/FindAnotherLogic.brs`, which has no screen, `m` or network calls.
`tests/build/roku-find-another.test.mjs` checks the component structure in CI.

Not yet checked on a device (no Roku is available to the build): the Options key
reaching the scene while the video node has focus, a `tmp:/` WebVTT as an external
subtitle track, and the screen layout. The Engine's preview returns three lines per
result, so "full words" shows three lines today (the window takes up to 20 when the
Engine sends them).

### Lyrics and Find lyrics

Roku has no Now playing screen: a song plays in the same full-screen player as a
video (the manifest's `mediaType` says it is music), so the minimal panel is
reachable from there. For a song, Options opens the **Lyrics** side panel
(`LyricsPanel`, with `LyricsLine` rows) instead of Audio & subtitles: the heading
"Lyrics" with a **Synced** or **Unsynced** chip, the lyric lines, and the footer row
**Find lyrics…**. The lyrics are the asset's preferred lyrics text track
(`GET /api/v1/stream/{asset}/text-tracks`, then the track as text, fetched by
`ApiTask` operation `lyricsText`). A file with time tags (`[mm:ss.xx]`, parsed in
`faParseLyrics` the way the Dashboard's `LrcParser` does) is Synced: the current
line has a purple edge and bright words and the list follows the song, driven by
the video node's `position`. A file without them is Unsynced plain words. The
song keeps playing under the panel. The footer row is shown only when
`GET /api/v1/stream/{asset}/text-tracks/sources?kind=lyrics` answers `Ready`.

**Find lyrics…** opens the same Find another window with `kind` set to lyrics:
the title "Find lyrics", six lyric lines in the pane (no times), the checks
"Synced" or "Words only, not timed" and "Fits the song" or "N seconds longer or
shorter", and no Language button (the language is the song's, so no language
parameter is sent). The keys, the one-second dwell rule and the Back order are
the subtitles ones. **Use this** posts `alternatives/choose` with kind lyrics,
returns to the panel (which says "Updating lyrics…") and reads the lyrics again.
The song is paused behind the window and resumes when it closes.

Not yet checked on a device: the `MarkupList` keeping the current line in the
middle (`vertFocusAnimationStyle="fixedFocus"` with `focusRow`) while the list is
not focused, and the panel layout. Not built: a cover, track title or timeline on
a Now playing screen, and any other panel for music (Queue, Bookmarks).
