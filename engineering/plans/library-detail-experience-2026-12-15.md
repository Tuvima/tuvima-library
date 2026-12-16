# Tuvima Library · Detail experience

**Implementation plan for review · 15 December 2026**

Dashboard, mobile web, iOS and Android · Baseline local main `4a7ef7471` · Companion [TV and shared behavior specifications](tv-episode-credits-2026-12-15.md)

**Recommendation.** Deliver a complete show-to-episode journey first. Use it to prove the shared controls, the connection between real metadata and the screen, and the return path. Then apply those same components to collections, series, people and audio. A successful release means a person can find an item, recognize exactly what is selected, start or resume it, and get back to where they were on every supported screen.

## Product walkthrough

Today a phone can obscure the subject of a picture, show the title twice or lose episode details. A collection can leave you guessing which edition Play will open. Dense lists, competing filters and inconsistent credits make those problems worse. The changes below describe what a reviewer should be able to do in the finished product. The letters point to the delivery packages.

### 1. Recognize the same title everywhere · A, B

Open Dune on a desktop, then on a phone. Both start with the same picture. On the phone, the picture fills the upper screen behind the navigation, with the subject in view and one smaller, centered logo near the bottom. A wide wordmark and a tall emblem both fit. If the picture already contains the title, it appears only once. Scroll down and the title moves into the top bar. A dark scene such as Shōgun stays legible without a saturated red wash.

**Accept when** switching screen sizes keeps the same source whenever it can be framed safely, with no cropped lettering, stretched artwork, hidden controls or jumps while the logo loads.

### 2. Start exactly what you chose · A, C

Pick an untouched book, a partly watched movie and a finished episode. The main button changes from Read to Resume to Watch again as appropriate. Progress appears on the button and the item, with no duplicate percentage or unreliable ebook page count in the hero. A second row holds My List, Rate, Restart, Extras, Download and More where available. Rate offers Like, Dislike and undo. Songs retain Favorite. Saving to My List never changes a rating.

On phones, Back, AirPlay or Cast, and Share occupy the top bar when supported. The primary button stays centered. Secondary actions follow the same order on every screen. Open More for the selected item's actions. Opening and dismissing the menu leaves progress untouched.

**Accept when** the title, format, resume position and actual file agree, including after a rapid selection change. Unsupported device actions disappear. Restart targets the selected in-progress video. Audiobooks retain their track and bookmark controls.

### 3. Move between a show and its episodes · A, C, D

Open The Expanse. Episodes is the first tab. The season selector, filters and any row arrows sit across from the tabs. There is no second Episodes heading. On desktop, large stills have compact titles, available rating, runtime, year and readable descriptions beneath. Extras comes next. Below it, the synopsis and facts occupy the left column and the main credits occupy the right.

Select Dulcinea. The picture changes to its still, the show logo shrinks, and the episode number, name, synopsis, director and watch target update. The list stays available. Select the logo, text title or active episode again to return to the show. Keep the same season, filters and list position. The show can offer Resume on the correct episode while keeping its own artwork.

**Accept when** a direct episode link and selection from the show produce the same screen. The wrong synopsis, director or action never flashes back after selecting a different episode. No separate All episodes link is needed.

### 4. Browse a phone without losing details · A, C, D

Scroll a vertical list with the still beside the episode number and title. The synopsis can use the full width below. Tap the row's three dots to slide up a card with the complete description, the correct watch and list actions, facts, website and expandable sections for rating, subtitles, audio languages and known contributors. Hide empty sections. Dismiss the card and resume at the same row.

**Accept when** Episodes has no duplicate desktop overview, credit column or extras shelf on a phone. Credits has its own tab. The card and the hero action menu serve different purposes. Long text expands inline and never requires hovering.

### 5. Trust cast and crew information · D, H

Open Breaking Bad. People appear with their names, photographs and known characters or jobs. The show's principal cast and crew stay in the same order when episodes change. Only verified episode directors appear in the changing director row. If the next episode has no director information, that row disappears.

Open Credits. Director cards show a picture, name and seasons. Expand Filters to see exactly which episodes each person directed. Filter by role, director, episode, person or character. Filtering credits never changes the episode queued for playback. Following an explicit episode link does.

**Accept when** two directors can share an episode, guests are scoped correctly, partial coverage is clear, and neither an internal ID nor an invented credit is displayed.

### 6. Find the right extras · D, E

Under the episode list, find one relevant trailer in the server language. It has a recognizable YouTube thumbnail. A season guide changes with the season. In a course, selecting another lesson changes the homework while the course workbook stays available. On mobile, the same materials open from Extras or More.

**Accept when** video extras use smaller landscape tiles than episodes. Documents, images, audio and other supporting materials use square icons at the same visual height. No material appears twice or adds to the episode count.

### 7. Browse a collection and switch formats · C, F

Open the Dune collection. Its name stays visible above the active title. Previous and next controls flank a large cover stack. Book 1 and Audiobook 1 are neighbors with separate artwork, progress and actions. Selecting either updates the hero and visibly marks its tile. Book 2 follows the first work's formats. The cover area stays steady when moving between portrait and square art.

**Accept when** there is one primary action, no collection Shuffle, no extra format switch under the hero and no repeated Collection or count badges. The ordered list mirrors the hero. Book 2 is enough context. The total lives with the list.

### 8. Find one item among a thousand · E, F

Open Batman. Comics use the same stacked hero and sequence behavior as books. Filter to owned issues and search for “Who I Am” or an issue number. The result retains its published number. Switch to missing issues only where the library knows what is missing. Ranges that have no eligible results disappear. A short series has no empty toolbar.

**Accept when** users can find a title outside the first loaded page, clear the search, return to their place and see trustworthy ownership information. The summary can say “You own 4 of 10 books” when the total is known. Ownership choices live in Filters. A comic run shows its owned count without an invented final issue.

### 9. Change a smart collection for yourself · E, F

Open Items, choose Collection default and inspect the editor's order. Change the sort for your profile, combine Book and Audiobook with In progress, then switch profiles. The other profile retains its own order. Return to Collection default to follow future editor changes.

**Accept when** sorting changes only the presentation of eligible items. Membership, editor limits and other profiles stay intact. A saved personal order survives a new session. A separate collection-editor design review will cover new grouping tools.

### 10. See what a person contributed · E, G

Open a contributor from Credits. Their portrait, biography, plain role names and available date and place icons fill the hero. Works follows immediately. Choose several roles and media types together. Compact covers on desktop become a vertical list on phones. Small format icons beside the year distinguish books, audiobooks, films and albums.

**Accept when** one work can show several roles without repetition. Only accessible library works appear. A track credit leads to its album. Back returns to the preceding selection and filters.

### 11. Understand your copy · F, G, H

Open Project Hail Mary. Its three files form one audiobook recording with ordered tracks, a single resume target and expandable file details. Distinct recordings, narrators or translations remain distinguishable when evidence supports them. The description matches the intended edition and language. A French recording keeps its French identity.

**Accept when** selecting a track starts the correct file, the reader or player can close and return, and no file segment masquerades as another edition. Music keeps its own queue, album, song and favorite behavior.

### 12. Trust the rest of the library · A, H, I

Read a long overview, expand the entire text in place and follow a boxed official site beside the other facts. Source and licensing information stays accessible without pushing columns aside. Main pages end with a quiet copyright, Credits and Tuvima site link. Follow Credits to the requested section. Taste displays genre names. Search for a private receipt in Personal Space and confirm its contents stay out of global discovery.

**Accept when** every supported page handles missing data gracefully, links resolve to the right item, and changing profile removes inaccessible content, actions, counts and images.

### 13. Swipe naturally on iPhone, iPad and Android · C, F, J

Swipe the cover stack to move from a book to its audiobook. The cover, title, active tile and main action settle together. Scroll vertically from the same area to reach Items. Swipe a shelf to browse without starting anything. Open an episode card, scroll its contents and pull down from the top to dismiss it. Back returns to the previous screen with the same filters and list position.

**Accept when** a slight diagonal movement does not change titles during a vertical scroll. A canceled swipe leaves the previous selection intact. System Back, the reader's page turn, player seeking and photo zoom still work. Every gesture has a visible or assistive alternative. Test on real Apple and Android devices.

**What stays the same.** Keep Home and lane destinations, the existing reader and playback engines, editorial permissions, known ownership, saved progress, private boundaries and the separate playlist experience. Home keeps its own resume behavior. The proposal changes detail presentation and the data needed to support it. It excludes new provider subscriptions, automatic importing of missing titles, a new collection editor and any reset of the active library during review.

## What is already in place

The following is a source and evidence inventory. A commit on local main does not establish which binary is running. Prior checks refer to their recorded builds. The user-facing release still needs a clean build, a fresh sample library and the checks below.

| Evidence | Retain and verify | Remaining work |
|---|---|---|
| `23396fa0d` and preceding merges | Expanded test library, launcher changes and the earlier 18-area review | Close the untested journeys listed at the end and record the exact build under review |
| `4e2192efe` | Credits section navigation and numeric genre suppression in Taste | Verify saved overrides and clean profiles after refresh |
| `240025a60` | First-season date and episode-title evidence for TV identity | Preserve Foundation without a year and repeat the 17-input comparison |
| `547515658` | Shared series grids, selected actions, larger grouped covers, compact ownership, grouped audiobook files, footer, character handling, TV text and trailer work | Remove the remaining competing controls and layouts. Episode overview currently precedes the primary module on the episode route |
| `ff1546086`, `7e3474f44` | Recording evidence, language-aware audiobook ranking, MP3 language extraction and edition-specific identifiers | Fresh provider-backed validation of the stored edition, synopsis and actual files |
| `c8f566cf3` | Displayed-image color sampling, full credit portrait URL normalization, whole-text expansion and inline website facts | Verify actual images, source attribution and phone geometry |
| `4d39f3b1d`, `462cc7bdf` | Shared circular arrows and responsive editor navigation | Align arrow positions and validate edit, save, cancel and return behavior |
| `4a7ef7471` and local previews | Offline crop policy and six regression checks, interactive screens and gesture proposals | Integrate with the Engine and each client. The browser's iOS and Android choices are visual simulations |

### Current review surfaces

Use these local links while the preview servers are running. The preview selector switches devices. This document governs any conflicting old mock. The [Dashboard](http://localhost:5016/) is a separate build.

| Review | Current examples | Look for |
|---|---|---|
| Watch | [Show and episode](http://127.0.0.1:5120/#overview/desktop) · [Phone](http://127.0.0.1:5120/#overview/ios) · [Film](http://127.0.0.1:5120/#movie/web) | Selection, Credits, website, role coverage and return |
| Collections | [Mixed Dune](http://127.0.0.1:5120/#dune/desktop) · [Smart](http://127.0.0.1:5120/#smart/desktop) · [Course](http://127.0.0.1:5120/#course/android) | Format pairs, personal order, scoped attachments |
| Series | [Books](http://127.0.0.1:5120/#percy/desktop) · [Comics](http://127.0.0.1:5120/#comics/ios) · [Films](http://127.0.0.1:5120/#films/desktop) | Cover size, source numbers, issue ranges and ownership |
| People and Listen | [Person](http://127.0.0.1:5120/#author/android) · [Album](http://127.0.0.1:5120/#music/desktop) · [Audiobook](http://127.0.0.1:5120/#audio/ios) | Biography, Works, roles, tracks and file grouping |
| Art | [Library art and stills](http://127.0.0.1:5121/) · [225-image comparison](http://127.0.0.1:5122/) | Source versus crop, declines, tight framing and missing logos |

## Technical implementation

The latest decisions replace earlier mock variants. Ownership moves into Filters, the TV tab is Episodes, Rate sits in the utility row and the show identity provides the return action. The following packages own delivery. The [TV companion](tv-episode-credits-2026-12-15.md) gives deeper acceptance cases for episode enrichment, filters, extras and artwork. Its letter codes are local to that document.

### A. Shared page structure and visual language · 1–4, 12

- Have the Engine provide the typed primary module and applicable tabs. Keep the canonical detail routes. Compose `CinematicHeroSurface`, `HeroBackdrop`, `DetailHeroContent`, `DetailTabs`, `SurfaceNavigationBar` and `DetailPrimaryModule`. Render the primary array exactly once. Remove the episode-specific early overview branch and retired comic layout. Preserve the shared Home renderer and its distinct behavior.
- Keep the desktop detail stage and its translucent navigation at the foot. Align the identity, facts, primary action, utilities and optional synopsis to a single left edge. Phones use content-driven height, safe areas and generous art. Reserve dimensions while assets load. Use Inter for UI and titles. Reserve Tuvima Sans for the wordmark and top navigation. Use shared spacing, icons, localized labels and focus treatments.
- Render one compact main-page footer on Home, lanes, collections, For Me, View, search and details. Keep the dynamic year, Credits and Tuvima.com. Separate the global software/provider Credits page from a title's contributor tab. Preserve provider name, linked source, license, retrieval and modification information in accessible source details. Keep attribution out of the overview grid's first cell.
- Apply one collapsed text limit across paragraphs. Expand and collapse the whole description inline while retaining paragraph breaks, focus and scroll position. Remove hover copies and description dialogs. Desktop facts use a compact boxed official site aligned after a divider with year, network and language. Suppress empty separators, provider URLs masquerading as official sites, unexplained section numbers and redundant badges. Keep at most two subdued linked genres lower in the detail area.

### B. Shared artwork and color · 1, 3

- Port the [tested crop policy](../../scripts/visual-qa/hero-framing/policy.cjs) into the normal local artwork pipeline. Select one preferred source per title, honor explicit user choices and calculate an independent visible rectangle for each device. Score alternatives only after the preferred crop fails. Keep explicit selections intact and use safe presentation if they cannot be cropped. Keep episode artwork keyed to the episode. Use the parent when its still is absent or unsafe.
- Combine face locations without identification, silhouette contrast, group coverage, cut edges, provider language, two-scale text regions, recognition and logo matching. Account for decorative marks and transparent margins. If one complete embedded title is readable, suppress a duplicate overlay. Use a poster or legible text fallback when necessary. Never let a failed image remove the accessible title. Recompute on rotation and layout change.
- Return bounded rendition references and normalized geometry. Cache by artwork, logo, locale and algorithm version. Respect density, actual CSS size and bandwidth. Analyze local renditions off the request path. Evaluate detector licensing, resource cost and packaging before adopting a runtime dependency. Keep private media out of external analysis. Sample the displayed art for a restrained wash, cap saturation, preserve contrast and fall back to neutral.
- Start with 39–63% of phone width for trimmed title art, capped at 285 px and 13% of viewport height. Use 70% of that width and a 9% height cap for episode logos. Validate wide, square, tall, dark and missing logos plus larger system text.
- **Measured baseline.** The comparison represented the preferred image by the first available source. Final picks passed visual review for 58 of 58, previously 54. Preferred images retained rose from 32 to 55. The Office, Game of Thrones and Fallout switched. Across 225 images, 202 were usable, 20 declined and three unselected alternates were tight. Of 33 embedded-logo cases, 18 were clean, 14 declined and one was tight. The five prior logo failures no longer showed fragments. Keep the three tight cases for Better Call Saul, Fallout and Jurassic Park. Repeat on a separate unseen set, with no manual title rules, before release.

### C. Selection, progress and contextual actions · 2–4, 7, 13

- Maintain one selected work, format, recording and authorized file target per route. Keep the container, selected member and playback target distinct. A show may offer the in-progress or first owned episode. A manual choice takes precedence. On list changes, retain a still-eligible selection. If it disappears in a collection, choose the first eligible owned item. With no playable result show the container and a clear reset. Never start a different item implicitly.
- Bind `HeroActionRow`, progress, file details, download and `OverflowActionMenu` to the resolved target. Use stable IDs, cancel obsolete requests and reject stale responses. Start, Continue or Resume, Restart and finished-state replay must use real reader/player state. Preserve bookmarks and independent profile progress. Opening menus never starts playback. No detached progress pills.
- Keep a single primary row and ordered utility row. My List uses supported identities, including the show for TV. Save the collection separately through a clearly labeled menu action. Rate supports clearing a vote. Keep Favorite and playlist actions for eligible audio. Preserve album-specific controls. Overflow low-priority utilities on narrow screens. Desktop uses an anchored context menu. Phones use a sheet. Respect rights for download, share, edit and delete. Provide feedback and recovery for missing files or unavailable receivers.

### D. TV, episode data, credits and extras · 3–6

- During ordinary enrichment wire `TmdbRetailClient.FetchEpisodeCreditsAsync` through the matched provider mapping to `ITvEpisodeCreditRepository.ReplaceAsync`. Verify the stable show and episode identifiers and provider ordering, including specials. Skip ambiguous cross-provider matches. Store role, job, person, character, billing order and credit identity. Deduplicate repeated files. Keep failures distinct from verified empty responses. Honor limits, locale and cancellation. Discard stale results after rematching. No provider fetch during navigation.
- Compose a canonical show roster independently of per-episode completeness. Add explicit Director jobs only on selection. Preserve co-directors, guest scope, character names and editorial overrides. Batch authorized portraits and use initials if unavailable. Extend the existing season coverage with ordered, accessible episode references and coverage status. A show credit alone proves no episode assignment. Current previews contain illustrative assignments. The earlier database check found zero episode-credit rows.
- Keep Episodes and Credits separate. Show the season selector only with multiple eligible groups. Desktop uses four large 16:9 stills on wide layouts, three or two as space decreases. Smaller caption type and inline expansion protect readability. Preserve keyboard, scroll and deep-link behavior. Credits opens show-wide, retains its own filters and groups directors by season. Expose episode links inside filters and preserve partial coverage. Keep technical information accessible through Details or the contextual sheet.
- In `TitleLinkReader` and `ExtrasSection`, normalize the server metadata language. Dedupe destinations and choose one eligible trailer per active scope, preferring a verified YouTube thumbnail. Do not substitute a foreign or unknown-language trailer when no match exists. Keep missing-thumbnail handling and authorized local video playback. An official website belongs with facts.
- Resolve extras by explicit attachment to member, active group and container, most specific first. Deduplicate by asset, remove stale resources on change and hide empty sections. Desktop order is primary list, smaller Extras row, then supporting information. Standalone titles use the first content area when no list exists. Phones expose resources in the utility row or More. Keep a workbook out of playback, completion and ownership calculations. A person's works never aggregate their attachments.

### E. One filtering and navigation model · 5–10

Keep tabs or section names on the left. Put the most useful selector, Filters and overflow arrows at the right of that same row. Use a compact picker and filter icon on narrow screens. Opening Filters reveals the options. No empty control row, duplicate list heading or permanent search field.

| Surface | First content and selector | Relevant filters and constraints |
|---|---|---|
| Show or episode | Episodes · Season | Title or number, progress and verified director. Only authorized owned episodes |
| Contributor credits | Credits · Episode when covered | Name, character, roles, directors, season coverage and episode links |
| Movie or individual book | Overview · Credits when applicable | No list filters for a lone item. Preserve relevant Details and supporting materials |
| Ordered series and mixed collections | In order, Books, Movies or Issues · Series scope, run or range | Ownership where known, formats, progress, year, creator and original position |
| Smart or unordered collection | Items · Collection default or personal order | Format, creator, year, genre, progress and applicable ownership |
| Course | Lessons · Module or section | Title, lesson number, progress and file type where useful |
| Person | Works heading in the same control position | Multiple roles and media types, year and title. Owned works only |
| Album or audiobook | Overview · Disc or part when needed | Borderless tracks and Details. Preserve existing track tools, with no generic search or invented completion on songs |

- Derive choices and counts from allowed records before paging. Match any selected value within a category and require every active category. Allow multi-select for format, role, creator, director, progress, genre and year. Keep season, series, range, disc and sort single-select. Offer Owned only, Missing only or All only when missing entries are authoritative. Missing only clears incompatible progress. Suppress empty groups. Preserve a removable selection if its matches reach zero.
- Use the shared App controls. Show two or three short choices inline on desktop. Use dropdowns for longer labels or four or more options, with picker search at eight options. Multi-select sheets on phones preserve choices across searches and offer Selected, Clear category and Done. Show the active count and Clear all. Clear temporary filters without changing the personal sort or stored series preference.
- Offer list search above 12 eligible items before paging and the current query. Normalize titles, creators and exact source numbers, including decimals. A short season keeps search hidden unless the user opens a broader scope. A hidden broad-search match must identify its actual season or group. Offer a deliberate way to widen scope. Keep active search accessible while results shrink.
- **Proposed scale rule.** Start with 50 entries per numbered range for long continuous runs. Use real seasons, runs and discs first. Query the entire eligible scope and render a bounded window with stable ordering and an explicit next or previous action. No fabricated entries for gaps. A 1,000-issue run must not load 1,000 images. Preserve tab state and return position by identity. Hide rail buttons without overflow, disable the unavailable end and recalculate on resize. Hero arrows flank artwork, list arrows share the tab row, and ordinary shelves reuse the same circular controls.

### F. Collections, books, comics and ordering · 7–9, 11, 13

- Reuse `GroupHeroCovers`, `GroupMemberGrid`, `GroupMemberCell` and `SequencePlacementPanel` around one ordered selection. Use a fixed visual envelope comparable to standalone covers. Keep portrait and square aspect ratios. Mark selection visually and with accessible current state. Put number, compact year and format icon, progress or completion directly on or adjacent to the tile. A collection's controls, visible order and hero movement must agree.
- Use canonical work identity plus format and recording identity. Group true variants together in the automatic sequence. Proposed tie order is book, audiobook, then other formats, with stable identity as the final tie breaker. Never group by title alone. Explicit manual order wins. Preserve distinct canonical positions and separate editorial sequences. Missing entries remain inspectable with no playback action. Show totals once, with correct units for works, formats, issues, lessons and tracks.
- Remove the old comic-volume path. Respect issue-scoped title, summary and cover even when a series QID supplies context. Preserve named supplementary groups and source ordinals. Keep main-series totals separate from supplementary or collected content. Use `DetailOwnedLine` only for meaningful counts. Map the existing series preference to the initial filter without introducing a second switch.
- `CollectionRuleBuilder` already supplies primary and optional secondary order. Apply rules, permissions, editor order and limits before personal reordering. Use manual order for curated sets. Persist an explicit override by profile and collection in the Engine. Reset by deleting the override. Use a stable final tie breaker before paging. Provide title, date added, release year, creator, rating, format and progress sorts only when meaningful. Keep missing values last. Private overrides never edit a shared definition.
- Coordinate with the separate collection-editor work on saved positions and grouping. Its in-progress changes are outside the reviewed commit. Consume its authorized group order once the contract is settled. Never let a saved position add a removed or restricted member. Test a new rule match, a removed variant and a partially visible group. Keep editor authoring in its own workstream. Include existing editor entry, responsive navigation, return state and round-trip order in this release.

### G. People, music and audiobooks · 10–11

- Use canonical primary contributor eligibility throughout people, search, shelves and Credits. Keep the biography in the person hero with inline expansion, plain roles, accessible birth and location icons, age or age at death when known and valid source links. Preserve credited pseudonyms. Keep Works as the single section heading, with the same filter alignment as tabs elsewhere. No redundant Role label, empty tab strip or invented Play action.
- Deduplicate by work while preserving eligible roles and distinct formats. Resolve all contributor image URLs, including the full Credits payload, through managed image helpers. Reject raw QIDs as names and avoid broken provider links. Keep unmatched identity corrections in the authorized editor. Test both person-to-work and work-to-person directions.
- Group audiobook segments by edition and recording identity, preserving authored track order, filenames, durations and file-specific details. Distinguish narration, language and materially different recordings. Share the album-style borderless table. Keep track starts, bookmarks, history, speed and sleep. No standalone Editions or duplicate Chapters tab. Keep album artwork, artist credits, more by artist, queue, lyrics and song sort behavior intact.

### H. Identity, matching and privacy · 5, 11–12

- Verify the local TV ranking fix with first-season release evidence and episode titles. The prior fresh comparison corrected the yearless Foundation S01E03 to the 2021 show, TVDB 366972 and episode 8682933. Repeat all 17 inputs, including duplicates and the deliberately unmatched episode. Check Cowboy Bebop numbering and distinct adaptations, plus duplicate Shōgun parents.
- Extract embedded language, normalize tags and use recording evidence before title ties. Preserve source-language works. Keep identifiers edition-specific and reject contradictory ISBNs. Never derive a narrator from an unrelated edition. A provider description in a different language must not silently replace a verified local description. Surface ambiguous cases through existing review tools.
- **Previous replay evidence.** The isolated audit checked 244 original files and re-extracted 85. Comparable ebook ISBN conflicts fell from 19 of 22 to zero. Five of 15 cached audiobook selections changed. Project Hail Mary replayed in English. The owner observed Spanish copy, while the captured prior Apple result was Italian. Reproduce both the stored description and displayed source before closing the issue. The replay did not refresh the running database.
- Explicitly verify 1Q84, The Hobbit, Good Omens, Fellowship, both Dune narrations, Le Petit Prince, Harry Potter enhanced editions, Akira's year, Spider-Man's full title and Für Elise's performance. Report inconclusive evidence separately. Use genuinely playable files to test narration, reading and playback. Synthetic containers establish metadata behavior only.
- Trace each relationship from source file to edition, work, series, collection, contributor, episode or attachment, then through the authorized API and actual navigation. Keep personal text, OCR, private media and Vault identities outside general discovery, provider enrichment and shared artwork analysis. Check profile switching, revoked access, direct URLs, thumbnail requests, counts and deep links.

### I. Contracts, accessibility and verification · 1–13

- Put serialized changes in `MediaEngine.Contracts` and explicit boundary mappers. Verify native contract fixtures in `clients/contracts/v1`. Use repositories for database work and a numbered schema step if needed. Keep the server authoritative for audience, playback and sort state. Do not derive data eligibility from the mock or the current page of results.
- Use the normal pipeline and a fresh disposable test ingest under the repository's pre-beta rules. No corrective backfill, startup mutation, dual layout or special-case title mapping. Validate against a clean test environment. Keep the currently running review library and user originals untouched. Coordinate any later exclusive launcher window before using the same machine.
- Verify keyboard, Escape, focus return, screen readers, large text, high contrast, reduced motion, safe areas and localization. Use 48-unit touch targets per the shared design standard. Confirm slow loading, missing art, denied permissions, offline mode, rapid route changes and empty results leave a usable page.
- Update the design system, repository product rules, applicable client specs and public docs alongside delivery. Reconcile older statements about collection Shuffle, one-size Overview navigation, people pages and hero alignment with the approved direction. Keep one current example per surface. Refresh software notices and dependency checks if packaging the artwork detector.

### J. Native touch and navigation · 1–4, 6–10, 13

Build the Apple detail experience in `clients/apple/iOS/DetailView.swift` and its shared child and action models. Build Android in `clients/android/mobile` through `DetailScreen.kt`, `MobileShell.kt` and the core detail models. Reuse the existing navigation, player, download and device integrations. Verify native capability separately from mobile web. Share behavior, state and artwork data across clients while using platform controls.

| Gesture | Required result | Guard against |
|---|---|---|
| Swipe the cover stack | Snap to the adjacent eligible member. Previous and next buttons perform the same action. Reflect reading direction. Announce the settled item | No skipped format, wrapping past the end, autoplay, duplicate tap or network response overwriting the final choice |
| Swipe a horizontal shelf or overflow tab strip | Scroll that surface only. Selection follows an explicit activation. Keep the chosen tab visible | No full-page sideways capture, accidental episode selection or loss of vertical scrolling |
| Scroll vertically through lists | Scroll normally from art, rows and captions. Preserve the visible item as pages load | No hidden swipe-to-delete, rating, bookmark or progress mutation |
| Pull down a sheet | Scroll long content first. At the top, drag to dismiss or use Close. Return focus to the invoking row | No lost selections, accidental destructive action or simultaneous background scroll |
| System Back or edge swipe | Dismiss the topmost picker or sheet first. Respect the platform navigation stack and restore the previous list. A canceled gesture leaves state intact | No interception of iOS interactive Back or Android gesture and predictive Back. Avoid adding a history entry per carousel movement |
| Reader, player and photo gestures | Preserve page turns, timeline scrubbing, pinch zoom and photo navigation in their owning surfaces | No competing hero gesture handler or interruption to playback |

Use platform paging and nested scrolling with directional intent and native movement thresholds. Commit once after settling. Respect system edge insets, rotation, split view, process restoration and canceled gestures. Expose named Previous, Next, Close and Back controls plus VoiceOver and TalkBack actions. Never require a swipe to reach a feature. Mobile web must preserve browser Back and vertical pan.

**Device sign-off.** Run native UI automation and repeat on a compact and large iPhone, iPad, Android phone and tablet. Test slow drags, quick flicks, diagonals, reversal, the first and last item, a single item, long lists, a filter changing mid-drag, returning from playback, rotation and right-to-left layouts. Exercise both Android navigation modes, iOS edge Back, large text, reduced motion, screen readers and a real available receiver. Record OS, build, device, steps and result. Browser simulations cannot close these checks.

## Delivery sequence and release decisions

| Order | Work and dependency | Observable exit condition |
|---|---|---|
| 0 · Establish the baseline | H, I. Record the reviewed commit, build IDs, configuration, fixture hashes and outstanding defects. Capture old layouts | Every open issue has an example and a current status. A stale server cannot be mistaken for a successful deployment |
| 1 · Build the common pieces | A, C, E and J interaction scaffolding. Begin B, D and H data work in parallel after agreeing on contracts | A real selected item drives actions. Controls fit a phone and desktop. A native swipe changes one selection and cancels cleanly |
| 2 · Prove Watch end to end | B, C, D and J with matched films and at least two TV seasons | Show, episode, extras, credits, playback and return work together on the same build. No fabricated director or duplicate logo |
| 3 · Extend to collections and Read | E, F, J using the same selection and permissions | Dune, Batman, a course and a limited smart collection pass ordering, ownership, paging and two-profile checks |
| 4 · Extend to People and Listen | G, H and J after contributor and recording identity are verified | Cross-links, photographs, roles, track grouping and actual playback agree with the files |
| 5 · Validate and release | I plus every prior package | All critical checks pass on the running build. Publish a build-by-build result ledger and update the documentation |

**Defaults proposed for review.** Start with the 12-item list-search cutoff, eight-option picker search, 50-entry long ranges, personal smart sorting, book before audio for tied automatic positions and a single neighboring item per committed cover swipe. Treat these as adjustable product decisions. Preserve editor order, authorization and true media identity throughout.

**Release blockers.** Hold a release for private data exposure, incorrect playback or resume identity, inaccessible native navigation, overwritten user choices, wrong episode credits, duplicated or clipped title art on the approved cases, or a critical test without evidence. Record any lesser visual exception with its device, owner and follow-up. Revert the affected code change if a gate fails. Keep the prior build reference and original test inputs. Do not carry both old and new detail renderers.

## Verification and regression ledger

The earlier review covered 15 LIB fixes and three supporting changes at `23396fa0d`. It recorded 30,490 passing tests, 85 skipped and two storage timing failures that passed in isolation. That history is a baseline. Each row below requires new evidence on the candidate build.

| Area | Recheck and evidence required |
|---|---|
| 01 · Setup tools | Run a real first-run sequence in isolation. Verify tools, failure recovery and return without displacing the review server |
| 02 · Library jobs | Compare both progress indicators, run-specific and total review counts, filters and final history after work settles |
| 03 · Shared history | Verify grouping, long-history paging, edit return and permission visibility |
| 04 · TV review | Open the deliberately unmatched episode. Exercise save, rematch, children and stale provider results in disposable data |
| 05 · Credits | Verify every current page anchor, software inventory and attribution, plus one consistent footer |
| 06 · People | Check Frank Herbert, Breaking Bad, match status versus source links, thumbnails, roles and cross-format destinations |
| 07 · Subtitles | Play a valid clip. Verify sidecar preview, language, find, apply and same-source retry |
| 08 · Shelves | Validate book, film and populated audiobook shelves, comic stacks and permission-scoped totals |
| 09 · Music matching | Reassign a release in test data and verify recording identity, artwork source and album membership |
| 10 · Songs | Favorite and undo, filter, sort and locate the previously indexed playable FLAC |
| 11 · Now Playing | Verify lyrics, queue, chapter reselection, resume, output routing and a playable audio file |
| 12 · Reader | Reproduce Dune's opening delay. Open, advance, close and return from EPUB, comic and PDF |
| 13 · Documents | Test course and workbook identity consistency, both receipts, text PDF, scan and private search isolation |
| 14 · Activity and Taste | Distinguish rating from usage. Test saved and suggested genres including prior IDs 18 and 878 |
| 15 · Provider links | Verify server-language trailer, actual thumbnail, official destination, proper attribution and broken-link handling |
| 16 · Portable defaults | Exercise a clean portable configuration and paths on a second environment |
| 17 · Launcher | Verify certificate-present and certificate-missing startup, local-only binding and correct Dashboard connection |
| 18 · All-media samples | Reconcile the 244-file baseline by hash and role. Keep later playback additions in a separate manifest |

### Evidence required for sign-off

1. **Data.** Reconcile 137 regular assets, eight Vault clips, 94 personal items and five companions. Personal items include 80 images, ten videos and four documents. Wait for jobs to settle. Compare source, database, authorized response and rendered UI. Verify owner, second profile, restricted user and revoked access. Test denied direct requests as well as hidden controls.
2. **Automated checks.** Restore, build and test `MediaEngine.slnx` with the repository SDK. Run focused domain, provider, storage, API, Web, wire-contract and native client tests. Run `node --test tests/hero-wash.test.mjs scripts/visual-qa/hero-framing/policy.test.cjs`, the [Series browser checks](../../scripts/visual-qa/series/README.md) and applicable Home, player, reader and UI checks. Report timeouts and retries separately.
3. **Visual checks.** Capture before and after at 1920×1080, a shorter laptop, tablet portrait and landscape, and narrow and large phones. Exercise mobile web and actual native builds independently. Compare control order, active title, logo geometry, focus, progress, row arrows, touch response and footer. Keep screenshots and private diagnostics local.
4. **Scale and reliability.** Exercise 0, 1, 12, 13 and 1,000 items. Check three versus four choices and seven versus eight picker options. Check first and last pages, filter combinations, repeated episode numbers, gaps, co-directors and empty data. Compare image payloads and time to first usable action on slow connections. Verify bounded queries, no per-card provider calls and no stale assignments after rapid selection.
5. **Live evidence.** For every case record build and commit, fixture, profile, device, expected result, actual result and pass, fail or untested. Verify the running Dashboard and Engine together after deployment. A passing replay or mock does not close a live issue.

## Completion summary

The first reviewable delivery should let someone open a show, choose an episode, see the right director, find its extras, watch it and return without losing their place. Collections, comics, books, audio and people then inherit the same controls and navigation. The local fixes and artwork study provide a starting point. The finished experience still needs production integration, fresh matching evidence and real phone verification.
