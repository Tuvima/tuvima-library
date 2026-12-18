# Tuvima for TV browsers (shared web client)

A plain JavaScript television client for the public API v1. It has its own
10-foot interface (it is not the Blazor Dashboard) and is the shared shell that
the Samsung Tizen (N7b) and LG webOS (N7c) packages wrap. There is no framework
and no build step: open `index.html` from any static host, or package the folder
as a Tizen or webOS app.

## What it does

- **Connect**: type the server address (the same address you use for the
  Dashboard). The client calls `GET /.well-known/tuvima` and needs API version 1.
  With no scheme it tries `https` and then `http`.
- **Pair**: starts the device-code flow (`POST /api/v1/oauth/device_authorization`),
  shows the code and the page to open, and polls `POST /api/v1/oauth/token`
  (`urn:ietf:params:oauth:grant-type:device_code`) at the server's interval,
  slowing down on `slow_down`. A person approves the TV in the Dashboard.
- **Home**: Continue first (a Continue card with a known file plays at once),
  then the Home shelves and Recently added.
- **Watch, Read, Listen**: the lane shelves from `/api/v1/display/browse`, with
  See all (`/api/v1/display/shelves/{key}`). **Read is browse-only**: books and
  comics open a details page but there is nothing to play.
- **Collections**: `/api/v1/collections`, one collection's items, and a Universe
  (`/api/v1/universe/{qid}`). Each entry is named by its `group_type` (show,
  series, collection, list, universe).
- **Universe**: the name, a totals line ("3 Series · 14 Works · 2 formats"; a
  zero part is left out) and the description. Then each Series in the order the
  server sends, as a heading (name, kind and "N items") over its numbered run;
  a Series with no run shows no empty row and no "0 items", and an "Also in this
  world" row beneath carries the related items. A Series with neither is
  skipped. Cards open like cards anywhere else. After the rows come two
  read-only text lists, **Cast** (name, "as Character, Character") and
  **Adaptations** ("The Film — Based on The Novel"), each hidden when empty and
  never focusable. A Universe the profile cannot see answers 404 and shows the
  usual "no longer available" message. The wording and row decisions live in
  `universe.js`, which has no page code so Node can test it.
- **Search**: `/api/v1/display/search`.
- **Details**: `/api/v1/details/{type}/{id}`. A TV show lists its seasons and
  episodes; Play or Resume picks the episode in progress.
- **Player**: HLS through hls.js, captions from the manifest, resume from the
  manifest (and `/api/v1/player/state`), progress through
  `POST /api/v1/player/heartbeat` every 10 seconds and on pause, seek and close,
  the transport and tool rows with right-hand panels, paused details, and an
  Up next end card from `/api/v1/details/show/{id}/next-episodes` (see Player
  below).
- **Watch together** (`watch-together.js`): no live channel, so the TV reads
  `GET /api/v1/watch-together/invites` and the room (`GET .../sessions/{id}`) about every
  2 seconds. An invitation shows as a window ("Alex invited you to watch together", Join,
  Not now; never over a playing picture). Join (`POST .../join`) opens the player at the
  room's place; the player reports its place about every 2 seconds (`POST .../report`) and
  does what the Engine's advice says (hold, jump, small speed nudge), the same mapping as
  the Dashboard. A pause, play, jump or speed change on the TV is sent to the room
  (`POST .../control`); a room change of file opens that file here. Leave (a button in the
  tool row, or Back) calls `POST .../leave`; a room that ended is said in a plain sentence.
  A slow Join can finish after the invitation disappears from the server's list.
  If the TV loses the reply, select **Join** again. The server rechecks access and
  returns the current room position. A long interruption can end membership,
  in which case the host must invite the profile again. Back dismisses a pending
  Join. Switching profiles discards the old profile's invitations and chat state.
  The TV ignores late room changes after Leave and stale sync advice after reconnect.
- **Watch together chat** (`watch-together-chat.js`, spec `watch-together-v5` WP10, decisions D34 to D38): read only. The
  Engine says whether chat can be offered (`GET .../sessions/{id}/chat`), keeps the first-use card and this profile's answer
  (`GET` and `PUT .../chat/card`) and signs a seat ticket (`POST .../chat/seat`); it never sees a message. The words go straight to
  Tuvima Social over one WebSocket whose first frame is `{ t: "join", ticket, pass }`. A TV not paired with Tuvima ID gets the status
  `hidden` and draws nothing about chat. Otherwise the player gains a **Chat** tool: the first-use card (Chat or Not now), then the
  latest messages, four reactions on the remote (Laugh, Wow, Heart, Sad; at most five a second) and "Chat on your phone" (a TV does not
  write, mute or block), plus a three-line strip over the picture while the panel is closed. After the 6-hour chat pass ends a
  quiet "Sign in again to keep chatting" line shows and playback is never touched. A TV holding no pass signs in for chat with the device
  flow (a large code approved at Tuvima ID, scope `rooms`). Nothing is stored: the pass and messages live in memory and go when the room
  is left. Tuvima ID's address and this app's client id come from the Engine's chat status (`tuvimaIdAddress`, `tuvimaIdClientId`; `createPass().learn`), and
  the code step reads "Chat is unavailable" until a status gives both (and Tuvima ID would need to allow this app's origin for the browser calls).
  Tests: `tests/native/tv-web-chat.test.js`.
- **Profiles**: `GET /api/v1/devices/current/profiles` and
  `POST /api/v1/devices/current/switch-profile`. A person without an avatar
  shows their initials. `428` opens an on-screen PIN pad; `403`, `409` and `429`
  show a plain message.
- **Settings**: video quality (caps the adaptive ladder), HEVC on or off,
  Row density (Normal, Compact or Large), Reduce animation, profile, server, and Sign out, which revokes the device
  (`DELETE /api/v1/devices/{deviceId}`) and forgets the tokens.

## Tokens and refresh

Tokens are kept in `localStorage` only (`tuvima.tv.tokens`). The access token
lasts 10 minutes. The client refreshes it before it expires and also after a
`401`, with one refresh at a time (refresh tokens rotate, so two uses of the same
token would look like a replay and revoke the device). A refused refresh
(`400`, `401` or `403`) clears the tokens and returns to the pairing screen.
Switching profile replaces the token pair with the one the server returns.

The client id is `tuvima-tv`, one of the ids the built-in native-client
Application accepts on a new data store.

## Playback model

A browser `<video>` element cannot send the app's bearer token, and the
Dashboard's app door needs it on every stream request. So the client plays all
video through hls.js, whose request hook adds `Authorization: Bearer ...`, and
it declares adaptive HLS only: `containers: []`, `video_codecs: ["h264"]`
(plus `"hevc"` when the setting is on), `audio_codecs: ["aac"]`,
`subtitle_formats: ["vtt"]`. The manifest is requested with `client=tv-web`
(or `tv-web-hevc`). The Engine's keyed `tv-web` and `tv-web-hevc` profiles apply
to unpaired or legacy callers only: a paired TV's token carries its client id
(`tuvima-tv`), which overrides `?client=`, and the capabilities stored at pairing
(updated by the HEVC setting) choose the profile instead.
Artwork and subtitles are fetched with the token and shown from blob URLs.

If hls.js is not supported the player falls back to the platform's native HLS,
which cannot send the token and so only works where the server allows it.

A title reached from search or a collection has no file id on API v1 (the
details route works on works). The client finds the file through a browse search
for the title and otherwise says it cannot play it from there; starting it from
Home or Watch always works.

## hls.js

`vendor/hls.min.js` is an unmodified copy of hls.js 1.7.3 (the same file the
Dashboard serves from `src/MediaEngine.Web/wwwroot/vendor/hls/`), with its
license in `vendor/LICENSE-hls.js.txt`. It loads on first playback.

## Cross-origin use (packaged apps)

Served from the Dashboard origin, the client needs nothing special. A packaged
Tizen or webOS app runs from `file://`, `app://`, `tizen://` or `webos://` (or the
`null` origin), so the Dashboard must answer cross-origin requests for exactly that
case. That is **off by default**: an administrator turns on **Allow Samsung and LG
TV apps** in Settings > Network & Remote Access > Home network (it applies
right away, no restart; it is stored as `native_app_access.allow_browser_apps` in
`config/network.json`). Any
website can claim the `null` origin, so with it on a website could reach the
pairing surface; each pairing still needs a person to approve the code on the
pairing page. Turn it on only for a TV web app. The permission covers
`/api/v1/**` and `/.well-known/tuvima`, GET, POST, PUT, DELETE and the preflight,
the `Authorization` and `Content-Type` headers, no credentials, and only routes
the app door allows. See `docs/reference/configuration.md`.

The client sends its bearer token only to the paired server's address (artwork
and caption addresses on other hosts get no token). Leaving the app goes through
the platform (`tizen.application...exit()`, or `webOS.platformBack()` /
`window.close()` on webOS) and only ever happens from Home after the question
"Leave Library?" (see the remote rules below); in a desktop browser it does
nothing.

## Remote control and layout

Arrow keys move focus to the nearest control in that direction, Enter selects,
and Back (Escape, Backspace, Tizen `10009`, webOS `461`) goes back. Media keys
(play, pause, stop, fast-forward `417`, rewind `412`) work in the player: Rewind
and Fast-forward skip by the profile's seconds. The root text size
is 24 px at 1080p (it scales with the screen height), every control is at least
56 px, content keeps 5 percent safe margins, and the focused control has a white
ring.

### Remote rules (spec `tv-speed-and-remote-navigation`, D4 to D6)

The decisions live in `tv-rules.js` (no DOM, tested by `tests/native/tv-web-rules.test.js`); `app.js` and `nav.js` act on them.

- **Back goes up one level.** The screen before this one; a tab or page with nothing before it goes to Home; on Home the first
  Back moves the focus to the top bar and the next one asks "Leave Library?" (Back on that question says no). Only the
  confirmed Leave closes the app. The start, connect and pair screens ignore Back.
- **Focus never jumps when content finishes loading.** A screen shows placeholder shapes while it loads, and when its content
  arrives it takes the focus only if the person has not moved it since asking for the screen (`nav.moves()`); it then restores the
  remembered element, else a preferred one, else the first. When "Load more" had the focus and goes, the first new tile gets it.
- **Long rows wrap.** In a row of 10 or more tiles (a long season), Left on the first tile goes to the last and Right on the last
  goes to the first.
- **PIN entry** takes the number keys (top row, number pad and the remote's 0 to 9, which the Tizen package registers) and
  Backspace or Delete; Enter submits once digits were typed and otherwise presses the focused pad button. Escape and the remote's
  Back still cancel.
- **Play on a focused tile plays it** (the Play and Play/Pause keys; a show plays its next episode, a movie or song its file).
  Books and groups say "Press OK to open this." **OK (Enter) still opens the tile's page**, except on a Continue card and on an
  episode tile, which already play.
- **The player has Previous and Next** (transport buttons, dimmed when there is none).

### Device settings (kept on this TV only)

**Row density** (Normal, Compact, Large) changes the tile sizes and gaps, and **Reduce animation** turns off transitions, the
focus zoom and the placeholder pulse. Both are `localStorage` entries (`tuvima.tv.density`, `tuvima.tv.reduceAnimation`) that
are never sent to the Engine and survive Sign out. Reduce animation is on by default on a slow TV: about 400 ms after the first
start, `requestAnimationFrame` times 30 frames and a median frame slower than 28 ms stores `tuvima.tv.speedProbe = slow`
(`tv-rules.js`, tune `SLOW_FRAME_MS` after the first real measurements). A choice made in Settings always wins over the probe.

### Smaller Home rows (spec `tv-speed-and-remote-navigation`, D7)

Home asks for `GET /api/v1/display/home?includeCatalog=false&limit=12` (`TV.rules.HOME_ROW_LIMIT`); a row the Engine cut says `hasMore`.
When the focus gets within four cards of the last loaded one (`TV.rules.shouldLoadMore`), the row reads the next 12 from
`GET /api/v1/display/shelves/{key}?offset={cards held}&limit=12` and adds them before its "See all" tile. A page that fails shows a toast
and is tried again on the next focus move; a row still waiting for more does not wrap (wrapping starts once the last page is in).
Continue and Recently added keep their own routes and sizes.

### Frame-rate matching

Not offered on the TV web app (spec `hdr-and-surround`, D5): a web page plays video through the browser's `<video>` element on Tizen and
webOS, and neither exposes a way to ask the television for a display mode or refresh rate. Samsung and LG sets switch (or do not) by
their own picture settings.

### Speed measurement (`?perf=1`)

`perf.js` times the spec's D2 numbers on the device: first usable Home (page start to Home drawn and focused), a focus move (key to
the ring painted, two frames later), a title page opened a second time (warm), and playback start (Play to the first frame). Open
the app with `?perf=1` (it stays on in that browser until `?perf=0`): each number is logged as `[tv-perf]`, shown on a line at the
bottom of the screen, and the report is kept in `localStorage['tuvima.tv.perf.report']`. Copy that into a file, one per device, and run

```
node clients/tv-web/tools/measure.mjs samsung.json lg.json
node clients/tv-web/tools/measure.mjs --budget
```

It prints a table per platform against the budget (4 s, 100 ms, 1 s, 5 s, judged on the 95th percentile) and exits 1 on a miss,
2 when a number was never measured. "From cache" is measured as the second open of a title in the same session (its artwork is
cached; the client keeps no cache of the details answer itself). A packaged Samsung or LG app has no address bar, so open the
client once from the Dashboard's address with `?perf=1` to switch it on, or set the localStorage flag from the web inspector.

## Files

| File | Role |
| --- | --- |
| `index.html` | Page shell; loads the classic scripts in order |
| `api.js` | Server address, pairing, token rotation, display, details, playback calls, artwork |
| `tv-rules.js` | Remote rules and device settings logic with no DOM: what Back does, row wrapping, PIN keys, density choices, the Reduce animation default and the speed probe (Node-testable) |
| `perf.js` | Speed measurements against the TV speed budget (`?perf=1`); no DOM in its logic (Node-testable) |
| `tools/measure.mjs` | Reads saved speed reports and prints them against the budget |
| `universe.js` | Universe page logic (totals, cast and adaptation lines, which rows each Series shows); no DOM |
| `nav.js` | Key map and spatial navigation |
| `find-another.js` | Find another (subtitles): the one-second rest rule, read-once cache, key map and wording (no DOM, Node-testable) and the window |
| `watch-together-chat.js` | Watch Together chat (read only): surface rules, frames, retry rules, room log, the chat pass and device sign-in, panel and strip models (no DOM, Node-testable) |
| `player-logic.js` | Player decisions with no DOM: transport and tool rows, the tv-keys key map, panel state, the one line, end card, episode and bookmark rows, skip seconds (Node-testable) |
| `player.js` | hls.js player: controls overlay, the four side panels and Lyrics, captions, resume, heartbeat, end card |
| `app.js` | Screens and routing |
| `styles.css` | 10-foot styles |
| `vendor/` | hls.js and its license |
| `assets/` | Tuvima icon and logo |

## Checks

```powershell
pwsh -NoProfile -File tests/native/Test-TvWebClient.ps1
```

The gate runs `node --check` on every script, refuses hard-coded server
addresses and credentials, checks the required screens and routes, checks the
wire names against `tests/fixtures/native-client-v1`, and runs the Node
behaviour checks for the API layer, the Universe page logic, remote input, the remote rules
(`tv-web-rules.test.js`, `tv-web-remote.test.js`, `tv-web-app.test.js`: Back, focus on load, PIN keys, Play key, density and
Reduce animation, against a fake page), the speed measurements (`tv-web-perf.test.js`) and the player logic
(`tv-web-player.test.js`, which also compares the player's words and rows with the
contract file).

## Not yet done

- Tizen and webOS packaging, store metadata and device sign-off (N7b, N7c). A
  packaged app should also add a content security policy that suits its runtime.
- Photos (View) are not part of this client.
- Search uses the TV's own on-screen keyboard through a text box.

## Player

The player follows the shared contract in
[`clients/contracts/v1/player-controls.md`](../contracts/v1/player-controls.md)
(the Televisions section, the Panels table, Paused details, End card and the
tv-keys table) and the approved layout in
`engineering/design/mockups/tv-player/tv-player-panels.html` (dark only, colours
from `styles.css`, 1920 x 1080 sizes kept as `calc(N * var(--px))`, so 700 px is
the side panel at 1080p and it scales with the screen height). Its decisions
live in `player-logic.js` (no DOM, tested by `tests/native/tv-web-player.test.js`
against the contract file itself); `player.js` draws them.

- **Controls overlay**: the title and the one line ("S1 E1 · The First Wish · 22
  min", "3 · Ball handling · 12 min" for a folder video, "2019 · 1h 52m" for a
  film), the timeline (time played at the left, "-14:59" time left at the
  right), the five transport buttons (Previous, Skip back, Play, Skip forward,
  Next; labels from the contract's transport-tv and transport-film tables, the
  seconds inside the circle, Previous and Next dimmed in place) and one tool row
  (Episodes, Audio & subtitles, Bookmarks, Playback settings; a film has no
  Episodes; a tool the media or the app does not support is absent). Focus
  starts on Play. The overlay appears on any key, hides after 5 seconds, and
  never hides while a panel, the Find window or the end card is open or the video
  is paused. Previous and Next play the episode before or after in the show.
- **Keys** (the tv-keys table, decided by `TV.playerLogic.keyEffect`): Left and
  Right on the timeline skip by the profile's seconds
  (`GET /api/v1/devices/current/playback-preferences`, `skipBackSeconds` and
  `skipForwardSeconds`, 10 and 30 when nothing is saved); Rewind and Fast-forward
  do the same as the skip buttons; Play/Pause; Back closes the open side panel
  (a nested view first), then hides the overlay, and with the overlay already
  hidden leaves the player. Samsung and LG key codes for Back, Rewind and
  Fast-forward are in `platforms/tizen/tizen-keys.js` and
  `platforms/webos/webos-keys.js`; `nav.js` reads them (`TV_PLATFORM_KEYS`) when it
  loads.
- **Side panels** (700 px at the right edge, fixed header with Close, scrolling
  middle, fixed footer, the opening tool stays highlighted, one panel at a time):
  **Episodes** (a Season dropdown, the count, a row per episode with its still,
  "Playing" or "Paused" and the "Up next" chip, the Autoplay next episode switch;
  episodes come from `GET /api/v1/details/tvShow/{id}`), **Audio & subtitles**
  (audio rows with their facts and commentary last, "Not switchable in this
  browser" for a track hls.js cannot switch, subtitle rows starting with Off,
  footer rows Subtitle appearance and Find subtitles... which opens the Find
  another window), **Bookmarks** (a Mine | Global choice only when a Global set
  exists, "Bookmark at {0}" saves at once with no note, a row seeks, Edit
  (rename with the TV's on-screen keyboard) and Delete (Delete or Keep) on the
  person's own, the Show on timeline switch; no note field and no search box on a
  TV) and **Playback settings** (Playback speed with the presets and Left and
  Right fine steps, Skip back, Skip forward, Playback information, Reset
  playback preferences). Bookmarks use the Engine's player routes
  (`/api/v1/player/audiobooks/{workId}/bookmarks`, the same ones the Dashboard
  uses for video; the Engine decides who sees what) and need the work id, so the
  tool is absent when the app cannot give one.
- **Paused details** sit at the bottom left on a local gradient (title, the one
  line, a short description for episodes) and hide while a panel is open. The
  **end card** ("Up next", "Starts in {0} seconds" while autoplay is on, the next
  episode, "Next episode", Cancel and Play now) shows above the controls at the
  right with Play now focused; Back cancels. With autoplay off it stays and has
  no countdown.
- Also kept: Left and Right seek while the timeline has focus, captions come
  from the manifest, resume from the manifest (and `/api/v1/player/state`),
  progress through `POST /api/v1/player/heartbeat`, and the **Find another**
  window (`find-another.js`, spec `find-another-on-tv`): the Engine's results on
  the left, the focused result's first lines on the right, Use this and Cancel at
  the foot, previews read after one second at rest. The Language button lists the
  profile's subtitle language followed by a fixed list of common languages.

Gaps (each is a follow-up, not hidden):

- **The profile's playback preferences are read-only for an app** (the Engine has
  no write route in `/api/v1`). The Autoplay switch, Skip back, Skip forward,
  Playback speed and Subtitle appearance are therefore kept on this TV (one
  `localStorage` entry, cleared by Reset playback preferences, Sign out and a
  profile switch) and the profile's own values apply until the person changes
  them here. They do not change the profile.
- **Lessons (folder videos and courses)**: the tool, panel and "Next lesson" words
  are built, but no `/api/v1` route lists the other videos of a folder, so the
  app never offers Lessons and a folder video plays as a film. The end card's
  "Homework for this lesson" block (supporting files) is not built.
- The rating card at the top left is not built (the playback manifest carries no
  rating); Subtitle appearance has no Custom appearance (font, size, colours).
- A film or folder video has no queue, so its Previous and Next stay dimmed; a
  show's episode list is the window the details route sends (a very long show may
  list only part of it).
- There is no full-screen music Now playing (no cover, title line or Queue panel;
  a song plays in this same player with Lyrics as its only tool and Previous
  track, Play and Next track as its transport, the first and last dimmed), and
  the audiobook player is not built.
- Not checked on a real TV. The player was run in Chrome at 1920 x 1080 against a
  stubbed Engine, and the Samsung and LG packages must be rebuilt
  (`platforms/tizen/package.ps1` now stages `find-another.js` and
  `player-logic.js`) and tried on the simulators.

### Lyrics and Find lyrics

When the playback manifest's `mediaType` says the title is music, the tool row
gains a **Lyrics** button next to Audio & subtitles and it opens the **Lyrics**
side panel (spec `find-another-on-tv` D6, WP5): the heading "Lyrics" with a
**Synced** or **Unsynced** chip, the lyric lines, and the footer row **Find
lyrics...**. The lyrics are the asset's preferred lyrics text track
(`GET /api/v1/stream/{asset}/text-tracks`, then the track as text);
`TV.findAnother.parseLyrics` reads it as the Dashboard's `LrcParser` does: lines with
`[mm:ss.xx]` tags make it Synced (the current line is bright with a purple edge
and the list keeps it centered as the song plays, driven by the audio element's
`timeupdate`), a file without them is plain Unsynced words. The footer row shows
only when `GET /api/v1/stream/{asset}/text-tracks/sources?kind=lyrics` answers `Ready`.

**Find lyrics...** opens the same Find another window (`kind` lyrics): the title
"Find lyrics", six lyric lines in the pane, the checks "Synced" or "Words only,
not timed" and "Fits the song" or "N seconds longer or shorter", and no Language
button (the language is the song's, so no `language` parameter is sent). Keys,
the one-second dwell rule and the Back order are the subtitles ones. **Use this**
posts `alternatives/choose` with kind lyrics, then the panel (which stays open)
says "Updating lyrics..." and reads the lyrics again; the song is paused behind
the window and resumes when it closes. Not built: a cover, title line, timeline
or Queue panel on a music Now playing screen (the existing player is the only
screen); not checked on a real TV.
