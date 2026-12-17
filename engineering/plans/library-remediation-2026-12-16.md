# Tuvima Library remediation after live review

**Final planning review · 16 December 2026 · No implementation authorized**

The first priority is to stop repeated failed work, make existing titles reachable and correct the relationships that determine what people see. Then align the shared pages and controls. Verify both an existing library and a fresh import. The reference for this review was local revision `e2d025162` and the December 16 sample library. Recheck the current branch before implementation.

## Product walkthrough

These are the experiences to accept. Each numbered change points to its technical work below. Examples are regression cases. The rules must work for unfamiliar titles too.

### 1. Know when an update is finished · A

An update that appeared to last six hours made it hard to tell whether the library was usable. Start an import, leave the page and come back after it finishes. You can see what completed, what needs a decision and what will retry later. An optional lyrics lookup can fail without keeping the library busy indefinitely.

**Pass when** a restart or a small later retry does not revive the original six-hour timer. A genuinely stuck job identifies its stage and last progress. Nothing says “up to date” while required work is still running.

### 2. Find the right work and keep every copy · B

Import *The Long Walk*. A verified ISBN and an exact or close title identify the book even when a provider credits Stephen King instead of Richard Bachman or supplies a reissue year. Keep the credited name. A conflicting title still needs investigation. Import both Shōgun files and see one show with one owned episode and two accessible copies. The 1998 and 2021 Cowboy Bebop shows stay separate.

**Pass when** strong evidence survives every lookup, weak guesses never win by themselves, and the two placeholder books still ask for help. A routine unmatched item has an explanation and remains distinct from a pending review.

### 3. See the right series, position and ownership · C, F

Open Batman Begins. The Dark Knight trilogy comes first, with positions 1 and 2 owned and 3 missing. Batman in film remains a wider relationship. Open Neuromancer and see the Sprawl trilogy, **1 of 3** in the main run, with related stories separate. Percy Jackson shows the main books and other groups clearly. Even one owned title can explain its place on its detail page.

**Pass when** series names and relevant selectors are visible without opening Filters. Owned / All appears once beside the list. Changing it does not change the true count. Unknown totals show only the owned count. Empty rows disappear.

### 4. Browse meaningful collections and move between formats · C, D

With just two Nolan films, Watch shows one trilogy. Adding another verified Batman film series can justify a wider automatic collection. A single book in two formats cannot.

#### 4a. Recognize and rename a collection · D1

Look at two collections side by side on Home. A small **Automatic** or **Created** label beside the name tells you how each came about, before opening the menu. A collection someone created using rules still says Created. Its membership may update automatically, but a person chose to create it.

**Only server administrators can rename automatic collections or reset their names.** Once *Batman in film* qualifies as an automatic collection, a server administrator opens **… → Rename** and enters **Batman Movies** as its **Display name**. Everyone who could see it now sees Batman Movies, including after the next scan. The editor still shows the source name and Wikidata link. **Reset to source name** follows the current provider name again. **Sort name** only changes alphabetical placement. Neither name changes the movies, their order in a series, or the connection to Wikidata. Created collections retain their existing owner and editor permissions.

#### 4b. Decide whose screen changes · D2–D3

| Where you are | Action in the … menu | What changes | Who can do it |
|---|---|---|---|
| An automatic collection, including its own details | **Rename** or **Reset to source name** | Changes the displayed name for its existing audience | Server administrator only |
| Home, on a collection or individual media item | **Remove from Home** | Removes that item from your own Home across devices. Undo or **Show on Home** restores normal eligibility. | The active profile, including a household or server administrator |
| A collection outside Home, including its detail page | **Hide for everyone** | Removes the collection from ordinary discovery for every profile, including the administrator. Its films, books and other members stay available. | Server administrator only |
| A hidden collection found through Filters | **Show for everyone** | Restores the collection to its previous audience and eligible locations. Personal Home removals still apply. | Server administrator only |

On Home, the menu offers the personal action even to a server administrator. To change the library for everybody, open the collection or use its menu elsewhere. A household administrator who lacks the server role cannot perform that change. The confirmation names the collection and explains that the titles stay in the library.

Choose **Filters → Hidden** on any page that presents collections, including Collections and applicable Read, Watch, Listen and View results. See only hidden collections you already have permission to see, with a Hidden label. Clear the filter to return to ordinary results. A household administrator can find and open a hidden collection within their existing audience but cannot restore it globally. A private collection stays private. On Home, use the personal recovery control instead.

**Why limit global hiding to collections?** A collection is a way to organize titles. Hiding an unwanted grouping should leave every movie, show, book and file discoverable. Individual items can be removed from Home. They get no new global Hide action. Deletion is a separate, deliberate operation with its existing safeguards. Hiding is for decluttering. Access restrictions still belong to sharing and library permissions.

**Pass when** a household-only administrator sees the friendly name but cannot rename, reset, hide or restore the automatic collection for everyone. A server administrator can do all four from the collection’s menu. One profile removes Batman Movies from Home and another still sees it. After global hiding and restoration the first profile’s Home preference survives. Both can still find Batman Begins throughout. Sorting, renaming, rescanning and switching profiles never reset these choices.

#### 4c. Move between owned formats · D

Open Harry Potter. The smaller collection name gives context to the larger selected title. Book 1 and Audiobook 1 sit together under position 1, followed by Book 2. Move between the first two covers and the artwork, narrator, action and progress change together. Count **two titles and three owned versions**. An unrelated film adaptation has its own place.

**Pass when** you can switch from reading to listening and back without a new search, see distinct sections for different kinds of work, and open the correct copy. My List and rating actions appear wherever supported and clearly identify their target. Filters have room at both edges. The Automatic page has no unexplained or redundant controls.

### 5. Open any available Universe · E, F

From The Matrix or The Lord of the Rings, open the Universe without hitting Close. The same page opens from a direct link. Dune continues to work. A profile without access cannot see restricted items or learn about a hidden Universe.

**Pass when** every offered link opens for the current profile, including a Universe represented by one series. Close and Universe are separate, visible keyboard and touch targets.

### 6. Recognize a title and read its description · F, G

Foundation displays its selected logo even if a background already contains lettering. Turning the logo off shows a text title. Text titles use Merriweather and other interface text uses Inter. Genres are smaller and the official website sits with the title facts. The hero’s More button reveals the rest of the text when needed.

Desktop Overview and biographies show complete, spaced paragraphs without More/Less or an inner scrollbar. Phones may collapse lengthy copy. A reader can identify the actual source of an article, with a licence link where applicable. Wikidata appears once in Sources.

**Pass when** News of the World, long titles, short titles and portraits fit without collisions. Expanding a hero visibly changes what can be read. Both Cowboy Bebop shows credit the correct article.

### 7. Navigate a show and manage one episode · F, H, J

Open Breaking Bad. Choose Season 5 directly above the list, open Ozymandias and see its still, number, synopsis and action. The Overview below stays about the show. Select the clearly labelled show name to return to the show with the season and position preserved. The episode ellipsis offers actions. A separate text control expands a long synopsis.

**Pass when** seasons 1, 2, 3 and 5 are selectable without Filters. A direct episode link also has a return path. Edit, delete, watched status, Watch together and mobile version operations affect only the intended episode or selected file. Permissions still apply.

### 8. Understand who contributed · H, I

At show level, **Cast** is an even grid of actors. Aoi Tada gets the same treatment as other actors. Episode Overview can feature the verified director for that episode. Movie Overview retains directors. Full TV Credits lists directors with verified season coverage, including partial coverage where that is all we know.

Open James S. A. Corey. See the existing identity, biography when available, links to Daniel Abraham and Ty Franck where permitted, and a Works row matching the other detail tabs. Editing a person explains that Library manages the record.

**Pass when** headings agree with the number of people, a person never becomes a director by position, and a known identity never prompts for a redundant link. The automatic cast import stops at the top 20 actors for each applicable roster.

### 9. Pick artwork and use the player · G, J

Choose artwork providers before searching, filter the results and inspect large enough previews. Automatic movie and TV artwork prefers clean backgrounds. Manual choices survive refreshes. During playback, subtitles clear the controls and retain comfortable space below them when controls fade. Every menu row starts at the same edge.

**Pass when** only chosen providers are queried, a missing clean image has a fallback, and subtitles remain readable through pause, fade, resize and fullscreen. A read-only mobile version row stays concise.

### 10. Recognize videos and navigate music · I, J

Standalone videos and folders share a frame-based visual design. A video shows a single-video mark and duration, a folder a stacked mark and count. On albums, tracks use the common detail navigation and credits use the familiar people cards. Choosing News of the World from Songs or Albums opens the same album.

**Pass when** a video cannot be mistaken for a movie poster, Columns has no resting border, and The Beatles appear once with all applicable roles. Track playback, queueing and artist pages remain available.

### 11. Test a library that spans years · K

Scroll through years of photos, revisit a person across trips and find a place visited in several years. Find one fictional supplier’s bill by a word visible only on the scan, then check the correspondent, type and filing result against known answers.

**Pass when** dense months, empty stretches, recurring people, locations and correspondents can be checked repeatedly without using personal files. Document work covers fixtures and tests of existing processing only. **Document UI revisions are excluded.**

### Boundaries and decisions for review

Keep the existing playback, reading, editing and profile permission models. Preserve manual decisions, saved progress and existing routes. No forced reimport, replacement of original files, new public service or redesign of the phone companion. Native clients are included where shared identity, artwork or contract behavior changes. The detailed page layout review targets Dashboard desktop and mobile web.

**Confirmed choices.** Server administrators alone control automatic collection names and global collection visibility. Personal Home removal stays independent. Use one inline Owned / All control. Keep Merriweather for detail titles and Inter elsewhere. Show available logos unless explicitly disabled. Remove embedded-title detection. Limit automatic cast enrichment to the top 20 actors.

**Review assumptions.** Use **Tracks / Credits** for albums with technical facts below. Check audiobook consistency without removing listening tools. Keep format choices adjacent within one numbered position and separate unrelated media into sections. Treat Hidden as a discovery preference within the existing audience, with recovery available to authorized viewers and global restoration reserved for server administrators. The precise Quick Filter complaint remains open. The expanded test volumes below are targets.

## Technical work packages by root cause

The numbers below refer to the running review log. That log reused 19 and 20, and combined two menu issues under 12. The labels here keep each report traceable. “Observed” means reproduced on screen or in stored data. A proposed explanation still requires evidence where marked.

| Work package | Review reports | Main result |
|---|---|---|
| A | #15 | Separate timer diagnosis from failed lyrics retries |
| B | #1, #14, #22 | Reliable matching and TV identity |
| C | #2, #16, #17, #23 | Correct immediate series, order and totals |
| D | #4, #5, #6, #7, #24, #25, #26 | Collection origin, names, visibility, Home preferences, hierarchy and format switching |
| E | #21 | Matrix and Tolkien access |
| F | #3, #5, #8, #13, #16, #18, #19 biography, #20 Works, #27, #28, #29, #30, #34, #38, #39, #43, #44 | Shared layout, navigation, descriptions and attribution |
| G | #9, #33, #40 | Artwork search, logos and backgrounds |
| H | #10, #31, #32, #37, #41 | Bounded cast enrichment and correct credits |
| I | #19 Corey, #20 write-back, #41, #42, #43, #44, #45 | Person editing and music details |
| J | #11, #12a alignment, #12b wording, #35, #36 | Player, video tiles and episode menus |
| K | #46 | Multi-year View and document fixtures |

### A. Completion state and runaway retries · walkthrough 1 · #15

- All 142 ingestion operations succeeded in about 27 minutes. Later enrichment ran separately. Two lyrics jobs exceeded 140 attempts each with a null-to-number error. The Dashboard later showed Idle. **The six-hour indicator remains unexplained.** The file queue excludes lyrics. Do not infer that those retries held the indicator open.
- Capture operation IDs, state transitions, retry deadlines, leases, queue snapshots and Dashboard timestamps on import, reconnect, restart and the ten-item unmatched retry. Compare `IngestionQueueProgressRepository`, `IngestionFileStepMapper`, `IngestionQueueProgressCalculator`, `ShellActivityState` and the activity display. Test whether a new identity attempt reuses the original file creation time. Close periods on terminal outcomes, distinguish waiting from working and reject stale snapshots. Never hide real work with a timeout.
- Replay the failed provider response through `TextTrackProviderAdapter.Lyrics` and the worker. Check nullable durations before numeric conversion. Distinguish absent optional values, malformed content, temporary outages and cancellation. Bound retries using the existing policy, persist the reason and stop exhausted jobs across restarts. Repair only affected outstanding records after replay tests.
- The current `TextTrackRefreshOperationWorker` caps unreachable-provider attempts at three. Its general exception handler instead calls `RetryLaterAsync` with five minutes and no worker-level cap. Verify the exact failing field with a captured payload. Exercise both paths in `TextTrackRefreshOperationWorkerTests`, including an already over-budget operation after restart. Verify normal lyrics and subtitles still succeed.
- Prove with a simulated clock past six hours, interrupted work and a real sample run. Report time to playable, last required completion, optional backlog and provider calls separately.

### B. Evidence lost between lookup, scoring and identity consolidation · walkthrough 2 · #1, #14, #22

- Review all provider attempts, scoring and final acceptance together. Preserve the lookup strategy, validated identifier, source and target scope, actual returned IDs, title comparison and rejection reasons. Distinguish an exact provider lookup from an ordinary search that merely received an ISBN hint. Normalize and validate ISBN-10/13. A trusted exact lookup can establish identity without an echoed identifier if the provider contract guarantees it.
- In `RetailProviderAttempts`, `ConfigDrivenAdapter` and `RetailMatchScoringService`, let verified ISBN plus compatible exact or close title suffice. Demonstrate the close-title boundary on punctuation, subtitle, translation and similar-title negatives. Author, alias and publication year are secondary on that path. Preserve hard conflicts in identifier, work kind or structural position. With weak evidence retain conservative scoring and explicit ambiguity. Never accept solely from a filename, cover or matching name.
- The Long Walk scored 0.5683 on all three attempts. The stored result lacks an ISBN. Verify whether ISBN 9781501143823 actually resolved before granting that evidence. Replay exact, ordinary search, wrong ISBN, contradictory title and provider outage. Keep Bachman’s byline even when King is recognized. Audit comparable ASIN, IMDb, TMDB, TVDB, MusicBrainz and comic volume/issue paths using their own identity scopes.
- Reconcile provisional TV parents after provider resolution. The two Shōgun keys differ by year but share TVDB show 392573 and episode 9240063. Consolidate only with verified matching scope, retain both files, progress, overrides and route references. Preserve remakes, specials and genuinely different cuts. Test both arrival orders, concurrent imports and a second scan. Fix parent resolution before `DisplayCardBuilder` groups by root.
- Audit Needs Review separately from unmatched assets. Baseline had two pending placeholders, A and Untitled Book, and ten unmatched assets. Compare each against fixture intent, including nine apparent negative/probe cases. Avoid generating reviews for deliberate probes or temporary provider failures. Keep genuine blocked or uncertain items actionable.

### C. Conflicting series placement and ownership · walkthrough 3–4 · #2, #16, #17, #23

- Trace `CollectionFinalizationService`, `CollectionAssignmentService`, `SeriesPlacementRule`, manifest linking and `SeriesPlacementRepository` after quick and deep enrichment. The rule already prefers direct membership. Find the last write that reverses it by replaying both provider orders, delayed links and restart. Check stale ownership links, selection aliases, missing positions and the empty Overview row separately.
- A manual lock wins. Otherwise prefer a verified, media-compatible immediate numbered series over collected content, supplementary material and broader relationships. Preserve independent alternate orders and unresolved ties. Never merge by label. Keep series, franchise and Universe relationships separately. Local/provider shelf identity may survive a Wikidata outage. Broader automatic groups require trusted relationship evidence.
- Reconcile providers by verified member identities and sequence scope. Both Batman films point at trilogy Q12859908 but are assigned to Batman in film Q2111133. TMDB collection 263 knows both are owned while the trilogy manifest marks the second missing. Reconcile the shelf, linked works, ordinals and visible selection together. Verify reverse import order and no repeated reassignment.
- Audit scope classification before counting. Sprawl has three numbered entries, Burning Chrome incorrectly counted in the main set for this example, and two unpositioned entries. Check ordinal, chain and membership evidence before changing scope. Do not globally drop unnumbered members. Keep decimals, holes and supplementary groups. Reconcile Percy Jackson’s five owned titles and the provider’s unnumbered entries against verified order. No title-specific rules.
- Replace the combined total in `SeriesOwnedCount.KnownTotal` and `GroupPageRules` with counts for the selected scope and format. Keep wider holdings separate. Determine the correct denominator independently of the visible page and filters. Preserve issue identity and owned counts for comics. No completion target without an authoritative finite total.
- Keep the configured lane threshold, default two distinct owned titles. Automatic Collections require two distinct qualifying lower groups connected by a trusted relationship or one trusted series with two distinct titles across lanes. Exclude duplicate copies, lone groups, same-title variants and redundant rollups. Check before and after adding or removing a second group.

### D. Collection identity, presentation and management · walkthrough 4 · #4–7, #24–26

- Compare the [December detail plan, section 7](library-detail-experience-2026-12-15.md), its Mixed Dune, Smart and Course previews, [group mock B](../design/mockups/group-pages-and-tiles.html) and [Collections mock](../design/mockups/collections-and-lists.html) with matching live captures. The newer plan specifies adjacent formats and a selected title. The older numbered grid alone does not settle format switching. Record conflicts and approved desktop/phone comparisons before visual sign-off.
- Project a single authorized title with its accessible formats across collection members, hero, actions and detail lookup. `QueryOwnedFormatsAsync` currently limits editions to one work ID. Harry Potter book 1 shares Q43361 across two work IDs. Preserve separate assets, narrators and resume state. Keep different adaptations distinct. Group before pagination and counts. Do not silently merge records on title or position alone.
- Replace the flat `SelectMany` presentation and media-first ordering with title positions and adjacent versions in ordered sets. Use labelled media sections for genuinely different works in mixed collections. Preserve curated order, selected filters, focus and active cover. Verify Previous/Next and direct cover selection traverse the same order, including across pages. Show one relevant primary action. Avoid duplicate switches.
- Inspect action generation and visibility for automatic, curated, series and Universe pages separately. My List and Rate were present on Harry Potter. Reproduce the reported missing actions on the affected type and profile before changing eligibility. Distinguish saving a collection from reacting to a selected title. Never create an unsupported reaction or duplicate a personal shelf.
- Capture Automatic’s Quick Filter with its route and active state. Compare shortcuts, lane, type, search and clear behavior. Remove only demonstrated duplication. Test cross-media, zero results and browser Back. Use the common page gutter and flexible field widths for detail filters, including Batman in film’s clipped search field.

#### D1. Origin, identity and presentation · 4a

- Derive origin from how the collection was established. Library-generated relationship groups are Automatic. Explicitly created manual, rule-driven, imported and pack collections are Created. Keep owner, audience and membership mode separate. Map Created to the existing Curated section for now. Use a consistent text marker in card captions, list rows and detail context, including accessible names. Keep artwork clear. Never rely on color, hover or a menu to convey origin.
- Use a shared collection menu on every applicable card, row and detail page. Return allowed actions from the Engine. Require the active profile’s effective server administrator authority for automatic collection rename and reset, including Undo. Retain existing ownership and edit policy for created collections.
- Current code has two different write paths. `CollectionManagementService.SaveDisplayOverridesAsync` refuses Series and ContentGroup. `SeriesEditSubject` permits sort title and tags, while `UniverseEditSubject` supports a local title. Resolve the user-facing automatic collection independently of its backing type. Give that collection a narrowly scoped display-name operation. Preserve native series locks, keep ordinary sort edits separate, and guard equivalent title changes through the existing override, grouping editor, import and bulk paths. A hidden menu, ordinary edit permission or application write scope alone cannot authorize the change.
- Reuse the Engine’s `IsEffectiveAdministrator` check plus target authorization. Resolve origin and audience server-side. Validate the active profile again at save and reset. Test a household administrator, a server administrator switched to an ordinary profile, a restricted viewer, an application without server-admin user authority, a stale open editor and a permitted server administrator. Verify failures leave the displayed name, sort name, source identity, scope and membership unchanged. Test the creator’s normal rename on a created collection as a positive control.
- Separate source label, optional display override and optional sort key. Reuse `CollectionDisplayOverrideRepository` for exact persisted collections. For an aggregate built from several shelves, first verify the target has a durable identity. `CollectionCatalogReadService` can emit a representative collection. Never store a wider group’s choices on a representative shelf or movie. Key an aggregate by verified relationship identity, group kind and applicable scope. Keep IDs, Wikidata alignment, relationship evidence and membership untouched.
- Use the effective display name in cards, headings, menus, search, suggestions, saved references and accessibility labels. Keep source name searchable as an alias and visible in metadata. Sort alphabetically by explicit Sort name when set, otherwise the effective name. Renaming cannot overwrite a custom sort key. Reset clears only the display override. A provider rename updates the source underneath it. Reject blank names and keep same-name collections distinct.

#### D2. Two independent visibility choices · 4b

- Model personal Home exclusions by active profile and stable item kind and ID. Apply to matching Home placements, including hero and repeated shelves, before limits and counts. Refill eligible slots and omit empty rows. Removing a collection never suppresses its members. Preserve progress, Continue history, My List, favorites, sharing and existing Home placements. Provide Undo and a durable **Removed from Home** list in Home preferences, plus **Show on Home** on eligible excluded items elsewhere. Restoring eligibility does not pin the item.
- Model server-wide collection visibility independently of personal exclusions, publication, membership refresh and deletion. Apply to actual automatic and created collections wherever displayed. Explicitly exclude individual media, native series shelves, TV shows, albums, video folders, people, playlists and View galleries even if they reuse collection storage. When a collection appears in View, apply the same rule there. Preserve existing personal photo privacy features and other unrelated visibility controls.
- Enforce actual server administrator authority and access to the target in the Engine on hide and restore. Recheck at mutation time, including profile changes, stale sessions, bulk operations and generic edit endpoints. Reject attempts to use a legacy enabled flag or ordinary editor permissions to bypass the restriction. An administrator cannot discover inaccessible private items through this feature. Record actor, collection, change and time. Make repeated requests safe and refresh affected sessions and caches.
- Preserve decisions across enrichment, regrouping and temporary loss of qualifying members. Use durable identity from D1. Never bring back a hidden group under a newly chosen representative. Do not carry overrides between unrelated groups with similar names. Keep existing disabled or unpublished records in their original states unless a migration can prove a matching intent.

#### D3. Discovery, recovery and proof · 4b

- Current catalog reads filter on `IsEnabled` before the Dashboard can filter. Simply flipping that flag would risk making the item impossible to recover. Add explicit visibility selection to the authorized catalog query. Apply access and audience rules first, then visibility, then counts, paging and presentation. Normal browse, recommendations, search, saved shelves and Home omit globally hidden collections. Preserve saved references. An authorized direct link can open a hidden collection with its status shown. Hiding never confers or revokes access.
- Use the shared **Hidden** filter on collection-bearing discovery, browsing and search surfaces. It selects hidden collections only, combines with existing scope, search and sort, and supports active chips, Clear and Back. Provide recovery in Collections even when the last visible collection is hidden. Omit irrelevant filters on media-only lists. Keep personal Home exclusions out of global Hidden results. Use the same menu to restore. Keep collection hiding separate from Universe authorization in E.
- Test two households, server administrator, household-only administrator, ordinary adult, restricted profile, private collection owner and a profile outside the audience. Exercise UI and direct API requests. Cover Automatic and Created, duplicate display names, renamed sources, sorting, hiding the last result, regeneration, restart, old deep links, revoked access and concurrent requests. Check that no restricted name, image or count leaks. Verify personal removal before and after global restoration, undo while hidden, and no global Hide on a movie or TV show. Compare desktop and phone cards without covering artwork.

### E. Universe discovery and access disagree · walkthrough 5 · #21

- Direct live routes for Matrix Q20019907 and Tolkien Q81738 returned unavailable under the same owner that opened Dune Q769936. Both rely on one series. Neither has a stored Universe or qualifying direct asset path through the current generic QID lookup. Confirm the exact rejection point in an endpoint test before changing it.
- Compare `CatalogueQidAccessFilter`, `CatalogueResourceReadRepository`, `UniverseClientReadService` and the overview builder. Use the same permitted member shelves and visible standalone works for links, route authorization and content. Require a genuine Universe distinct from the single shelf. Retain scope checks and inaccessible responses. Do not create dummy rows or grant access based on a QID alone.
- Test owner, allowed and denied profiles, mixed permissions, revoked access, disabled groups, stale links and cold/warm caches. Confirm direct links, tile menus and hero links agree. Validate Dune and Nolanverse as controls. Keep this independent of the separate Universe design draft.

### F. Shared detail layout and navigation · walkthrough 3, 5–8, 10 · #3, #5, #8, #13, #16, #18, #19 (bio), #20 (Works), #27–30, #34, #38–39, #43–44

- Use `DetailPage`, `DetailTabs`, `SurfaceNavigationBar` and the shared hero as the layout owners. Restore Merriweather only for rendered detail titles, Inter elsewhere. Review the abrupt four-to-five-word size change measured at 88.9 versus 74.9 px on the two Queen albums. Check wrapping and text zoom before changing the scale. Keep up to two linked genres and overflow, with smaller visual padding and accessible targets.
- Lay out Universe and Close together with separate hit areas and visible focus. The absolutely positioned controls currently share the same right edge. Verify desktop, narrow overlay and phone safe areas. Place Official website once with release, language and network facts, including Batman Begins. Remove detached duplicates.
- Display the actual series name even with one choice. Move season, alternate series set and scope controls out of the hidden `Filters.SequenceTools` section. Show selectors only when meaningful, preserve jump navigation for long sets and keep active choice across refresh and Back. Remove the competing Ownership facet wherever Owned / All exists. Respect inherited defaults and profile overrides. Keep search, sorting and other filters independent.
- Separate hero copy from body copy. Replace the unconditional 520-character Overview and 360-character biography previews with complete desktop paragraphs. Preserve line breaks, avoid invented breaks, remove inner desktop scroll limits and keep mobile expansion accessible. Fix competing hero line clamps. Harry Potter’s More changed 492 to 2,036 characters but stayed 61 px tall. Require a visible expansion, usable collapse and no overlap. Hide More when everything fits.
- For TV, return the full show description and its source separately from the selected episode synopsis. Keep the lower Overview stable on show and episode routes, including after progress changes. Use episode title, still and short synopsis for the selected episode. Preserve show art for untouched shows and use show fallback if a still or synopsis is missing. Never mislabel fallback text. Replace the ambiguous clickable Pilot title with a visible, accessible show-name link preserving the owning show, season and scroll position.
- Carry actual text provenance through reconciliation. Wikipedia extracts stored under the Wikidata provider currently bypass the article attribution branch. Render the correct article, licence and applicable notices once with the text. Keep Wikidata in Sources and remove the redundant Overview link without suppressing attribution for Wikipedia, TVDB or other providers. Test both Cowboy Bebop versions, Breaking Bad, episodes, movies, biographies and edited text.
- Replace the person-only Works heading with the shared tab row and right-aligned filters. Preserve the continuous biography and works journey. Keep role and lane selectors conditional. No invented empty tabs. Coordinate the album variant with I.

### G. Artwork selection and display rules · walkthrough 6, 9 · #9, #33, #40

- Remove embedded-title analysis and suppression across Home, detail and consuming mobile clients. Retire detection jobs, cache writes, title-region use and the Dashboard clipping branch in `hero-wash.js` and hero CSS. Preserve unrelated image framing and washes. Retire shared fields compatibly while older clients exist. Foundation’s loaded logo was clipped with `inset(50%)`. Confirm the same selected logo displays on the show, episode and Home. Only explicit opt-out, absence or an unavailable image yields a rendered text title.
- Check both the server-provided region and the browser’s own image matching. `DetailHeroPresentation` also requires `BackdropWithLogo` today. Test a valid logo with no landscape backdrop, fallback cover art, an episode still and a background with lettering. Verify that turning the logo back on takes effect immediately. Keep legacy payloads readable on Apple and Android while removing suppression. Replace obsolete detector expectations with display tests and retain the unrelated wash tests.
- Preserve manual backgrounds. For movies and TV, prefer suitable provider-labelled text-free artwork, then neutral artwork, then the best usable alternative. Neutral language is a hint and cannot guarantee blank artwork. Examine TMDB’s neutral-only filter and TVDB’s language-first sort separately. Preserve episode stills. No new image recognition. Validate high-density screens and bounded responsive renditions.
- Unify `ProviderImageSearch` and matched artwork controls where applicable. Select one or more configured providers **before** requests. Show source, dimensions, language, size, orientation and role filters, larger previews and accessible full inspection. Separate remote query options from local filtering. Preserve selections and handle cancellation, empty results and partial failure. Test provider call counts and explicit save versus cancel.

### H. Credit scope and cost · walkthrough 7–8 · #10, #31–32, #37, #41

- Cap automatically imported actors at **20 distinct billed people per applicable roster** before expensive person lookup, portrait work and relationship expansion. Apply consistent provider order and deduplication across fallback sources. Preserve actor, character, provider ID and image alignment. Keep directors, writers and other non-actor credits separate. Reconcile existing oversized projections without deleting shared identities or manual credits. Measure calls, elapsed ingestion time and displayed counts against the same input.
- The current `PersonCreditReadService` limit is effectively unlimited. Test the ingestion and read sides separately with 19, 20 and 21 actors, repeated roles and two providers. The combined automatic show cast must not grow beyond 20 when episode credits are merged. Keep episode evidence available on the relevant episode. A cap on one production must never truncate an actor’s unrelated works.
- Replace the unconditional first-person lead slot in `OverviewTab`. At show level use Cast only with equal cards. Keep verified episode directors on episode Overview and film directors on movies. Use Director or Directors based on the visible group size. Do not pluralize individual role labels.
- `BuildTvCreditsAsync` filters to owned episodes before deriving seasons. Breaking Bad showed 24 directors and only four with labels. Use verified season or episode evidence for show-wide coverage, separate from owned episode navigation. Combine distinct seasons in numeric order. Mark partial evidence clearly, never infer seasons, and never list provider episodes as playable. Keep the owned episode picker and season filters tied to authorized works. Verify no extra full-series fetch per page or per actor.

### I. Person and album identity in shared details · walkthrough 8, 10 · #19 (Corey), #20 (write-back), #41–45

- James S. A. Corey has Q6142591 and both alias links but no stored biography. Trace the missing biography through provider response, language, claim selection, storage and refresh. Do not substitute a member’s biography. Show a truthful empty state when unavailable. Display the existing canonical link and permitted linked identities. Align `ItemFieldEditSession.CanMatch` with `PersonMatchEndpoint`. Show matching only for eligible unlinked people and handle stale sessions cleanly.
- Replace the media-file status in `EditorWhereLine` for people with Library-managed wording. Preserve authorized database edits, read-only provider facts, history and permission checks. No file-setting lookup or file-write side effect for a person.
- Reuse shared credit cards, spacing, heading and full-credits navigation instead of album-specific group layouts. Combine roles for the same identified artist. Test Abbey Road with The Beatles once. Use the common tab strip with Tracks selected, no duplicate heading, consistent count and tools. Preserve the song table, Show missing tracks, multi-disc order, More by, direct play and queue. Remove only the Columns trigger’s resting border in Songs and albums. Keep hover and focus. Check audiobook tracks, bookmarks, speed and sleep tools for regressions.
- In Songs, use the track’s actual parent album identity before the wider collection. Check row links, overflow, Now Playing, search and album browse. Two Queen albums linked to The Complete Works from Songs but opened correctly from Albums. Verify both, plus Under Pressure, a compilation, multi-disc and a missing-parent case. Preserve the chosen track and never create a standalone song detail page.

### J. Playback controls and video actions · walkthrough 7, 9–10 · #11, #12a–b, #35–36

- In `playback-chrome.js`, keep a lower inset relative to the visible picture when controls hide. Preserve intentional authored positions, user offsets and clearance above visible controls. Test native and converted cues, multiline text, letterboxing, fullscreen, resizing and touch. Record before/after at both control states.
- Align Watch together and Invite with Go to video using the same row markup, label sizing and alignment. Check scoped styles and the different button defaults. Shorten the unavailable Mobile version label to the reason, such as Read-only, with details available on demand. Do not imply the action is enabled.
- Replace the `SequenceItemFiles` ellipsis information dialog with the episode-scoped menu. Keep synopsis expansion separate and provide the menu even without a synopsis. Reuse hero actions and authorization. Extend movie-only mobile version support through eligibility, API, queue, status and cleanup for episodes. Cover multiple editions, storage restrictions, duplicate requests and cancellation. Verify confirmation identifies the episode and file before deletion. Test destructive paths only on disposable fixtures.
- Consolidate `MediaTile` video still and video collection branches into one visual treatment. Use a clear frame over a blurred backing, manual artwork precedence, extracted-frame fallback and an accessible empty state. Distinguish singular duration from plural count and keep destinations separate. Test Sample Talk, Playback Check and Sample Course across browse, search and Home without changing movie tiles or Continue geometry.

### K. Representative fixtures and repeatable verification · walkthrough 11 and regression coverage for 1–10 · #46

Keep a small deterministic smoke set. Add a reproducible expanded profile through `BaselineSampleGenerator`, `BaselinePrepare` and `ViewDensityFixtures`. Verify what actually lands in the View database. The reviewed run had 80 photos within 57 minutes on one day, 10 videos on one date and four documents on one date. A large generated folder alone is insufficient.

| Proposed expanded set | Coverage | Expected answers to record |
|---|---|---|
| 1,000 photos and 100 personal videos, 2016–2026 | Dense days, repeat visits, sparse years, empty months, year boundaries, leap days, timezone crossings, late imports and missing capture dates | Counts by year, month, day and kind, stable order for ties, expected timeline inclusion and first/last item after scrolling |
| 15–20 recurring fictional people within those photos | Same identities across years and places, solo, pairs, groups, different ages, glasses, hairstyles, light, pose, partial occlusion, lookalikes and no-face controls | Face locations, stable person IDs, expected clusters, false merges/splits, correction persistence and links between People, Places and timeline |
| Recurring places in multiple countries | Several sites per city, repeated sites in different years, nearby coordinates, trips and missing GPS | Embedded coordinates and dates, expected place groups, map and date-filter intersections, no invented location |
| About 200 fictional documents over multiple years | Four recurring senders with 36 monthly statements each, plus insurance renewals, mortgage, tax, retail receipts and correspondence. Include bank, card, utility and internet series. Mix text PDFs, scanned PDFs, photos of paper, Office and plain text | Correspondent, document date versus import date, account suffix, reference, type, tags, filing rule and expected search hits and exclusions |

- Use offline, licensed or synthetic fixtures with stable identities, synthetic addresses and accounts. Use realistic recurring faces, not just drawings or identical file copies. Keep the answer manifest separate from files so metadata and filenames cannot leak OCR or face answers. Use fixed seeds, stable IDs, hashes and explicit expected duplicate handling. Keep large assets outside ordinary source control. Preserve existing fixtures and baseline hashes.
- Include layout changes for the same sender, similar sender names, multipage statements, skew, rotation, noise, low contrast, repeated scans and ambiguous cases. Test local text extraction and OCR separately, then automatic filing, repeat runs and search. Include a token present only in scanned pixels. Compare known clean fields exactly, report difficult-case errors and establish measured tolerances before sign-off. Check that uncertain documents stay available for review, private results remain profile-scoped and document words never enter global discovery. No document screen changes.
- Exercise incremental import, rescan, restart, missing optional tools and offline behavior. Measure timeline load, smooth navigation, memory, thumbnail requests, face grouping quality, OCR throughput, filing accuracy and search results against the manifest. Test the regular launch path as well as the expanded harness. Record actual counts and timing on the same hardware.

## Current-code review and remaining evidence

Reviewed the working tree at `e2d025162` on 16 December. Concurrent local edits include Universe labels, relationships and enrichment. Recheck those changes when integration starts. The source review below supplements the earlier live observations. It does not establish that a fix has shipped or that the running binaries match every local edit.

| Package | What the checkout confirms | Evidence required before closing |
|---|---|---|
| A | Queue progress counts ingestion files. Lyrics use a separate worker with distinct retry paths. | Replay the original clock and retry timeline independently. |
| B | The adapter recognizes ISBN lookup context. Scoring still evaluates identifier evidence and author contradiction separately. TV cards group by root ID. | Prove the actual lookup strategy and the first stage at which the duplicate show parents can safely converge. |
| C | The domain rule already ranks main membership first. Stored placement, linked ownership and the default detail option can disagree. | Identify the last conflicting write and verify a repaired library as well as a new one. |
| D | The catalog excludes disabled rows early. Generated groups can use a representative. Format ordering and work-scoped edition lookup split linked copies. | Compare mixed and curated cases to the December plan, including a custom cover, missing actions, and the reported Quick Filter. A passing Harry Potter menu alone is insufficient. |
| E | A one-series Universe can be built dynamically. The overview endpoint first checks a different set of accessible resources. | Record the exact rejected stage for Matrix and Tolkien under allowed and denied profiles. New display-label handling alone does not prove access. |
| F | Shared controls hide season and series choices inside Filters. Overview and biography have distinct text limits. TV attribution branches on provider. | Verify all detail types at desktop and phone widths, including deep links, long copy and source credit. |
| G | Both title-region and browser matching paths exist. Movie and TV language rankings differ. | Validate no suppression and inspect actual artwork selections. Neutral language alone does not guarantee clean artwork. |
| H | Director season coverage comes from owned episodes. A leading card can promote the first actor. | Record coverage and unknowns, heading counts, cost and actor ordering. |
| I | Matching is offered for linked people. Person edits write local overrides. Album navigation and Songs links use different models. | Isolate Corey’s missing biography upstream and verify the two Queen album routes, role deduplication and table controls. |
| J | The episode ellipsis opens a sheet, mobile versions are movie-scoped, and standalone and grouped videos render separate templates. | Verify the action target, permission checks, video frames and cue position through controls fading. |
| K | The observed library is much narrower in time than the intended test dataset. | Compare generated, imported, deduplicated and visible counts against the manifest. Include known outcomes for People, Places, OCR, filing and search. |

## Delivery order, data recovery and acceptance

| Order | Work and dependencies | Evidence needed to move on |
|---|---|---|
| 1. Establish the baseline | Capture the reported cases in an isolated copy, start K, reproduce A and E, compare the referenced mocks. | Failing examples, routes, profile permissions, source IDs, job timeline and screenshots. Separate reproducible failures from open hypotheses. |
| 2. Restore reliable operations | A and E can proceed independently. B precedes C and the identity-dependent parts of D and I. | Bounded retries, honest activity, correct allowed and denied Universe results, match decision traces and stable parent IDs. |
| 3. Reconcile existing libraries | C, D and H after identity evidence is available. Pilot repairs on a disposable copy before any rollout. | Dry-run differences, preserved ownership and overrides, no duplicate titles or lost copies. Repeat run produces no further changes. |
| 4. Align presentation | F and G supply shared behavior. D, H, I and J consume it. Artwork and menu checks can start earlier against fixtures. | Desktop and mobile comparison by walkthrough number. Verify real navigation, keyboard, touch, focus, loading, empty, restricted and failure states. |
| 5. Validate and release separately | Complete K and rerun all affected paths on an upgraded copy and a fresh library. | Evidence for every numbered journey, remaining limitations, measured performance and a tested rollback. This draft authorizes no rollout. |

**Existing-library safeguards.** Back up database, configuration and artwork references consistently before any approved repair. Preview old and proposed IDs, links, counters and affected profiles. Use resumable transactions with a change journal and stable redirects where IDs change. Preserve source files, distinct editions, profile access, progress, bookmarks, history, reactions, lists, custom order, locked placement and user-selected art. Quarantine ambiguous conflicts for review. Verify backup restoration and roll back the affected batch on mismatched counts, lost access or broken references. Avoid global resets and indiscriminate provider re-fetches.

**Verification suite.** Start with focused .NET tests for queue calculations, retry policy, provider scoring, storage, series locks, catalog grouping, permissions, endpoint contracts, detail composition and Web components. Add provider response fixtures and negative controls. Exercise the JavaScript hero and playback tests, [Series browser checks](../../scripts/visual-qa/series/README.md), visual checks at phone, tablet, desktop, ultrawide, high density and enlarged text, then the .NET 10 solution build and affected client suites. Verify older clients against changed contracts. Review fixture or snapshot changes explicitly. Use isolated data and retain evidence under ignored QA storage.

**Sign-off.** Record expected and observed outcomes for all eleven journeys, including retry metrics and counts by scope. Specifically resolve the original timer, final Batman placement writer, Quick Filter report, missing-action context, Corey biography source and season coverage limitations before claiming those items fixed. Include both the [prior verification record](library-detail-verification-2026-12-16.md) and [TV credit design](tv-episode-credits-2026-12-15.md) when comparing regressions.

## Plain-English completion summary

When the work passes, an update finishes predictably, a title appears where people expect it, and selecting another format, season or episode keeps the right context. Everyone can recognize how a collection was created and tidy their own Home. Only server administrators can rename or reset automatic collections or hide and restore collections for everyone. Source links stay intact. Details explain what is owned, display the chosen artwork and credit the right contributors and text sources. Music and videos use familiar controls. People, Places, timelines and document processing can be tested against years of realistic examples with known answers. Existing personal choices and files remain intact. This document records the work to do. No product or test changes are included.
