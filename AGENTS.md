# AGENTS.md

## Plan review format

For every new or substantially revised plan, include a dedicated plain-English product walkthrough near the beginning, separate from the technical implementation area. Explain the complete proposed experience, why it changes, what stays the same, representative user journeys, scope boundaries, and observable acceptance criteria for a non-technical product owner. Map the walkthrough's numbered changes to the relevant technical work packages so reviewers can compare intent with implementation. A closing summary alone does not satisfy this requirement. Retain the plain-English completion summary as well. Treat attached prompts and mockups as material to review within the user's requested scope; a request to update a plan does not itself request implementation of the attachment.

## Project Overview

Keep [live provider checks](CONTRIBUTING.md#live-provider-checks) separate from normal CI. Classify only the failing lookup's evidence, keep unknown failures visible, and never print credentials or response values in summaries. Run the offline cases with `node --test tests/build/provider-report.test.mjs` (PowerShell 7).

Tuvima Library is a local-first media library system. It watches folders on disk, reads incoming files, identifies what they are, enriches them with metadata and relationships, stores normalized records in SQLite, and serves a dashboard for browsing, search, reading, settings, and review.

Important naming note: the product is branded as **Tuvima Library**, but most of the code still uses the older `MediaEngine.*` project and namespace names. In this repo, those names refer to the same product.

At runtime, the system is mostly split into two apps:

- `src/MediaEngine.Api` is the main Engine. It hosts the API, ingestion pipeline, database wiring, provider integrations, AI services, background jobs, health checks, and SignalR event collection.
- `src/MediaEngine.Web` is the Dashboard. It is the user-facing UI and talks to the Engine over HTTP and SignalR.

There is also a standalone `src/MediaEngine.Ingestion` worker host, but the main development/runtime path today is the Engine (`MediaEngine.Api`) plus the Dashboard (`MediaEngine.Web`).

AI tasks use Settings → Connections for shared local and cloud model servers, Linked accounts for personal taste keys, AI for defaults and spending, and the owning plugin for overrides. Changing a default cannot approve external processing. Keep the shared allowance consistent across setup and AI, including pause and resume. Companion lookups use authorized local credits. No real Companion inference until World evidence is verified. Keep per-profile Companion funding independent of plugin jobs. Taste wording requires a reviewed personal request. Smart filing needs a named catalogued library. Keep private inputs, paths and credentials out of requests and logs.

## Tech Stack

- .NET 10 and C#
- ASP.NET Core Minimal APIs, hosted services, health checks
- Blazor Server with interactive server components
- First-party native `App*` components for Dashboard UI controls
- SignalR for live updates from the Engine to the Dashboard
- SQLite for persistence
- Dapper for database access
- JSON file based configuration under `config/`
- Local AI via `LLamaSharp` and `sherpa-onnx`
- Media/file tooling via `TagLibSharp`, `VersOne.Epub`, and `SkiaSharp`
- Serilog for structured logging
- Polly / `Microsoft.Extensions.Http.Resilience` for outbound HTTP resilience
- Swagger / Swashbuckle for API docs
- Docker support plus Windows Service hosting
- `Tuvima.Wikidata` and Wikidata Reconciliation integration for identity and universe linking

## Local Dev Commands

- For Docker changes, run the [container smoke suite](tests/container/README.md). Keep the longer startup allowance specific to emulated ARM64 on x86-64.

- Work from the repo root: `C:\Users\shaya\OneDrive\Documents\Source\Repos\tuvima-library`
- Application startup uses .NET restore/run. Public documentation lives in the separate `tuvima-docs` repository (Node 24 there).
- Required SDK: `.NET 10.0.100` from `global.json`
- Restore dependencies: `dotnet restore MediaEngine.slnx`
- When dependencies or third-party assets change, run `python3 tools/software_credits.py` after solution restore and review the generated inventory and offline notices. Verify with `python3 tools/software_credits.py --check`.
- Optional sanity build: `dotnet build MediaEngine.slnx`
- The Web CI job runs [Series browser checks](scripts/visual-qa/series/README.md) against the rendered Dashboard overlay and compiled CSS. Repeat them locally after changes to Series title or cover layout.
- Native build/publish assets are limited to the explicit runtime or SDK host and its RID fallbacks. Do not disable this for ordinary verification. Stop the Engine/Dashboard and use `pwsh -File tools/Clean-RepoOutputs.ps1` to clear obsolete configurations; `-IncludeQa` clears only its listed QA build folders, and `-WhatIf` previews. Keep QA outputs under ignored `.tmp/`, retain evidence needed for review, and clean compiled QA copies after acceptance. See the repository storage guide on docs.tuvima.com.
- Engine snapshot refresh (the app's ingredient list, every Engine action with its permission rule and rate limit, the background services in start order, log areas and plugin contract names): `pwsh -File tools/Update-EngineSnapshots.ps1`. It accepts a snapshot difference only when no other test failed; without `pwsh`, copy each `tests/MediaEngine.Api.Tests/Fixtures/engine-*.received.txt` over its `.approved.txt` and re-run the tests. The wire snapshot refresh is `pwsh -File tools/Update-ContractFixtures.ps1`.
- The current `nuget.config` restores packages from nuget.org. If an older or local checkout maps `Tuvima.Wikidata*` to a sibling `tuvima-wikidata/artifacts` feed, check that mapping and feed before changing package references.

Start the two runtime apps in separate terminals:

- Engine: `dotnet run --project src/MediaEngine.Api`
- Dashboard: `dotnet run --project src/MediaEngine.Web`
- Mac: `./Launch-Library.command` restores, builds and runs both (finds `~/.dotnet`, Homebrew `ffmpeg-full` and Tesseract language data)

Default local URLs:

- Engine: `http://localhost:61495` and `https://localhost:61494`
- Dashboard: `http://localhost:5016` and `https://localhost:7062`

Practical startup order:

1. Start `src/MediaEngine.Api` first and wait for `Now listening on: http://localhost:61495`
2. Start `src/MediaEngine.Web`
3. Open `http://localhost:5016`

Runtime notes:

- Before starting any development work, kill any running `MediaEngine.Api` and `MediaEngine.Web` `dotnet` processes first. This avoids locked binaries, stale runtime state, and confusing verification results.
- Run from the repo root so the Engine can resolve `config/`
- `src/MediaEngine.Api` launch settings set `TUVIMA_CONFIG_DIR=../../config` for normal `dotnet run`
- The Dashboard defaults to `Engine:BaseUrl = http://localhost:61495`
- Dashboard service credentials are resolved at request send time, never during typed-client construction. Missing, invalid, or rotated bundles must fail closed with recoverable connection errors; do not send anonymous requests or reuse a stale credential. Keep the service header and any View signature on the same request credential snapshot.
- If the Engine is started on a different address, set `TUVIMA_ENGINE_URL` before starting the Dashboard
- Selected local AI profiles may download model weights; allow for their actual catalog size and optional audio pack. See the local AI model rollout guide on docs.tuvima.com rather than assuming a fixed first-start download size.


## Current Dashboard/Product UI Model

The Dashboard is organized by user experience, not by a separate media management workspace:

- **Home** is discovery and overview. It uses the shared detail-derived rotating cinematic hero without a lane submenu. The Home landing variant targets 80svh on normal desktop viewports with automatic source-dimension framing, with a readable content minimum; phones use a content-sized vertical composition. Detail heroes keep their existing height. `DetailHeroContent` and `HeroBackdrop` remain shared owners of identity, actions, and media-specific foreground geometry. Landscape backgrounds are center-cropped beneath the translucent app bar and fade into the first shelf. Previous and Next use opposite usable edges with 48px targets; the centered active position indicator is a wider, thicker purple dash. Focus, hover, explicit pause, and reduced motion suspend automatic rotation. The non-control slide background opens details; hero actions start or resume the experience. Untouched TV Home slides use show artwork and a start action. Started TV Home slides keep the show title, identify the selected owned episode as `Sx Ey · Episode Title`, use its still and synopsis, and expose its truthful episode action; a missing still falls back to root show artwork. Watch discovery stays show-art-oriented. The Engine projects and deduplicates spotlight identities structurally. Rows are ordered **Continue Across Media**, **Recently Added**, Watch, Read, Listen, then Collections & Lists when populated. Recently Added defaults to All and provides Watch/Read/Listen/View scopes plus `/recently-added?type=` paging; it replaces Fresh and is allowed to overlap discovery rows because it reports addition time. View entries come only from separately authorized Mine scope and retain View identity/viewer behavior. Partial long-form cards show shared purple artwork-edge progress; completed cards show their completion state; albums, tracks, and View assets never show completion bars. Resting movies/TV/books/comics use portrait frames, albums and audiobooks use square frames, and only Continue Watching uses landscape stills. Artwork is contained when its native ratio differs from its frame. Home shelves share one artwork height; only Home Watch discovery cards expand horizontally in their row; Watch browse grids, episode lists, and non-Watch cards remain outline-only. Cards retain one semantic detail link and partial long-form artwork-edge progress, without detached percentage captions.
- **For Me** at `/for-me` is the active profile's personal hub, not a second Home page and not a container. Overview composes bounded Continue, My List, Favorites, Your Collections, Your Playlists, and Your Galleries shelves and omits empty shelves. My List bookmarks, Favorites reactions, and Continue progress are separate first-class profile state; none may be simulated with a hidden Collection or Playlist. `/for-me?view=my-list` and `/for-me?view=favorites` provide lightweight area and sort controls. My List may save a movie, TV show, book, comic, audiobook, album, accessible Collection, or library/shared Playlist as one reference; songs use Favorite and Add to Playlist instead. Profile-owned Collections, Playlists, and Galleries appear automatically only in their respective **Your** shelves. Accessible library Collections and shared Playlists appear in My List only when explicitly saved. The global bookmark and lane My List links open the applicable For Me view. `/my-list`, Watchlist, Reading List, Listening Queue, and name-based fake System Collection behavior are retired.
- **Read**, **Watch**, and **Listen** are the media lanes where users browse and experience their library. Only Home uses the premium cinematic landing hero. Each lane owns one compact `SurfaceNavigationBar` at the top across its Discover and scoped browse routes: Discover/Books/Comics for Read, Discover/Movies/TV Shows/Series for Watch, and Discover/Music/Audiobooks for Listen. Do not add a redundant lane-name/description block above that menu or repeat Read/Watch as a sidebar title. Lane roots are compact, row-based Discover surfaces with real route navigation; Read and Watch use the same persistent rail pattern as Listen. On desktop, the rail remains anchored to the viewport while only the adjacent lane content pane scrolls. Recommendation shelves may scroll and expose **View all**, while `/read/books`, `/read/comics`, `/watch/movies`, `/watch/tv`, `/watch/series`, `/listen/music`, `/listen/audiobooks`, and `/listen/playlists` immediately replace the content below that static navigation with the complete, filterable browse for the scope. Direct browse filters are an unboxed part of the page immediately beneath the lane menu: prominent search occupies its own row; `AppBrowseModeSelector` separates Browse as from filters; shared searchable multi-selects cover genre, person, and canonical year; `AppQuickFilterToggle` supplies large boolean targets; and the right-aligned Display group owns sorting, tile sizing, and Cards/List. `AppActiveFilterSummary` renders only non-default state. Browse modes and persistent-rail Browse as links must be generated from the same typed preset so the sidebar cannot drift from the toolbar. Query state uses readable `browse`, `q`, repeated `genre`, `person`, `year`, `status`, `sort`, `tile`, and `view` parameters. Filters apply to media before author, series, network, collection, or timeline grouping, and empty groups are omitted. Author, creator, director, artist, and narrator browse modes render the shared person-aware `MediaGroupTile`, preserve representative media artwork, show the managed headshot when available, and open the resolved person detail page. Every presentation surface derives contributor eligibility and ordering from the canonical contributor arrays/claims used by detail pages; the broader `person_media_links` enrichment graph must never promote assistant, supplementary, or otherwise non-primary relationships into browse groups, search attribution, person credits, or person-scoped collections. Selecting **Series only** must not replace or restyle the filter surface; the checked box alone conveys that state. Direct browse pages never require a second **View all** action and do not repeat media-type pill switches inside the filter toolbar. Music browse defaults to the Songs list: selecting a song starts playback directly, while its overflow menu can open the parent album. Album and Artist modes remain available, but tracks never receive standalone detail pages. Playlists appear once as their own Listen scope, not as a duplicate Music grouping.
- Lane-level groups are **shelves**: book series and comic volumes in Read, film series in Watch, and albums and audio series in Listen. Watch gives TV shows their own `TV Shows` shelf; they never share the movie `Series` shelf. The `Series` shelf contains only movie series that the Engine dynamically aligns from trusted library metadata, and its subtitle explains that behavior. TV shows may appear as shows with one or more owned episodes; both show and episode detail pages use the same owned-only, season-grouped episode list and never present provider-catalog episodes or totals as library ownership. Each owned episode has a show-scoped detail page opened from its still. A show targets the in-progress episode or the first owned episode (`Watch S1 E1` when that is the beginning). Before playback begins it may retain the series hero while showing the target episode's rating and runtime; after progress exists it switches to that episode's still and `Sx Ey` synopsis. The short provider/TMDB show synopsis belongs under the owned summary in a separated Series Description block. Movie heroes use the movie description without an episode heading. Detail heroes share one left-aligned identity/facts/action column, and at most two linked genres occupy their own non-wrapping line below the primary facts. Continue cards retain the episode playback asset and still, identify the child with copy such as `Continue · S5 E1`, open episode details from the card surface, and use episode-aware actions such as `Resume S5 E1`. Non-TV/non-music series shelves require at least two distinct owned works by default, configurable through `lane_group_display.*.minimum_series_items`. Single owned movie/book/audiobook titles stay visible as normal item tiles in their respective lanes rather than series cards; audiobooks belong in Listen, not Read. Ordered book/comic/movie series cards should show owned entries in sequence order through `DisplayCardDto.PreviewItems`; use decorative/randomized stacks only for real curated collections. A lane shelf must not be duplicated as a top-level Collections tile. Internal collection IDs may back these groups, but the user-facing label and route must follow the group type: a TV show is shown as a show, not as a collection.
- TV timeline groups use each show's canonical premiere year, never the newest owned episode year. Completed TV shows display the canonical premiere-to-finale year range when a trustworthy end year exists; never infer that range from the episodes the user owns. Network grouping cards keep the representative show artwork and add the resolved local network/streaming-service logo in the same prominent identity position used by person-group portraits.
- Non-TV Series, collection and Universe containers draw as the same poster tile as a single title (`MediaTile`, One tile design D2): the group's cover, or the first cover of what it holds, with only the count at the bottom left and the "..." menu at the top right. No name, kind word or source line is drawn over the art; the accessible name carries the name, kind and counts. Landscape is only for Continue tiles. Hover and keyboard focus draw the 2 px accent outline and nothing grows.
- Every media or group card is one semantic navigation target that opens its detail surface. Cards do not expose inline Read, Play, Listen, My List, reaction, remove, or details buttons. Every vertically wrapping `MediaTileGrid` keeps cover/artwork unobstructed at rest and on hover. Individual items use a compact one-line title and optional year below the art on Discover shelves and direct browse grids; landscape series/collection groups keep their all-caps identity and truthful count inside the card without repeating an external caption. Keyboard focus or pointer hover preserves the exact geometry and content and adds only the stronger purple glow, with no background replacement or cinematic popover. TV Shows rows omit the redundant `TV Show` pill while retaining the owned episode count. Direct browse cards likewise omit context pills already supplied by selected lane navigation. Direct browse filter areas expose tile-size controls; tile width may change, but portrait, square, and landscape artwork ratios must remain fixed, and Music defaults smaller than books, comics, movies, TV, and audiobooks. Movie and TV cinematic landscape expansion is reserved for Home and lane Discover shelves when suitable background artwork exists; its left-aligned rating, classification, canonical year or year range, and runtime row uses only a compact translucent backing that hugs the text, and it remains action-free.
- Image delivery is an explicit presentation contract, not an incidental URL choice. Every image surface that is not a zoom/lightbox/export/full-size view must identify its display purpose, use the smallest suitable rendition as `src`, declare truthful responsive `srcset`/`sizes` where multiple renditions exist, and be reviewed at the intended desktop and mobile geometry. The accepted contract must cover card/tile dimensions, portrait/square/landscape shape, `object-fit`, device viewport, and high-density displays. Compact thumbnails, picker results, rails, and gallery cards must never request an original merely because one exists; main previews and heroes use bounded medium/large renditions appropriate to their rendered size. Only an explicit full-size experience may request or link to the original. New image surfaces must reuse the shared artwork sizing helpers or add an equivalent tested preset rather than embedding an unreviewed raw image URL.
- **Collections** uses the same component-driven section shell as Read, Watch, and Listen: one compact, divider-free `SurfaceNavigationBar`, a viewport-anchored `MediaSectionShell` rail, and a scrolling content pane, with no landing hero. Its real routes are Discovery, Automatic, Curated, Shelves, and People. Automatic contains broader rollups when a trusted shared series/franchise/universe relationship connects at least two distinct lower-level groups, or when one trusted series contains at least two distinct owned titles across multiple lanes. A single item, album, show, or same-title format variants alone never becomes an Automatic collection. `Custom` Collections have explicit ownership and audience: a profile-owned Collection is private to that profile unless shared by supported policy and appears under For Me > Your Collections; an administrator-managed library Collection may be published to everyone or selected profiles. Only administrators may publish or manage library-wide Collections. The collection editor can switch a custom collection between manual membership and dynamic rule-driven membership in either direction; dynamic mode must contain at least one complete rule before saving, and the editor has no separate Discovery or Placement option. The authorized **New Collection** action remains available throughout every Collections section, including Discovery. Collections **Shelves** opens as Read, Watch, and Listen preview lanes and supports concrete Books, Movies, and Audiobooks filters. It indexes only same-media structural series with at least two distinct owned top-level titles. Albums, comic issue series, TV shows, and mixed-media series remain native lane groups or Automatic Collections rather than Collections shelves; contributor groupings belong only in People. People is a paged list rather than a collection grid, supports search, role, and lane filters, and includes only canonical primary contributors on owned works. Multiple formats of one work, such as ebook plus audiobook, remain variants and do not create a collection by themselves. Playlists remain only in Listen and never appear as a Collections category. Home's Collections & Lists shelf is placement-driven and profile-aware; do not synthesize top-level series/franchise tiles there.
- Ingestion must assign lane shelves even when Wikidata cannot resolve a QID, using the shared collection finalization path after quick hydration or retained-retail organization. Local/provider shelf identity is allowed for shelves; top-level Collections rollups still require trusted shared relationship rows.
- Sequence placement must be structural and media-aware. Use `ordinal_sort`, immediate shelf identity, `sequence_total`, `sequence_total_scope`, and child identity keys for ordering and counts; never add runtime title-specific fixes for individual books, comics, movies, albums, or shows. Comic UI shows issue identity and owned issue count without an `of N` completion target. Ownership donuts are reserved for authoritative finite/known containers; partial totals degrade to an owned-count badge.
- Provider sequence manifests use stable source container/member IDs and retain named missing entries. Container options merge only through shared identity evidence, never normalized display titles. Series detail shows the actual Series Set title, a selector only when alternate sets exist, a scoped Series selector only when multiple groups exist, and a Jump to selector when the active group has more than five entries. Canonical series containers reuse the numbered sequence rail on Overview. The canonical number stays above each cover; only proven consecutive positions receive a connector, and every connector paints behind the number nodes. The current item is indicated visually by its stronger purple frame glow, without a `This book`, `This movie`, or `Up next` footer; completion remains a separate check state and assistive technology receives `aria-current` context. Per-media missing-item defaults live only in `config/ui/library-preferences.json`; explicit per-profile, per-series overrides live in `profile_sequence_preferences`, and deleting an override restores config inheritance.
- All Dashboard selects use `AppSelect`, `AppTypedSelect`, `AppMediaTypeSelect`, or the centrally styled `AppNativeSelect`; dropdown appearance and focus/open/disabled states belong to the shared control layer rather than page-local styling.
- Wikidata series manifests preserve `membership_scope`: positioned P179/direct P527 members are `MainSequence`, P361 members are `Supplementary`, expanded P527 children are `CollectedContent`, explicitly expanded franchise members are `BroaderContext`, and direct members lacking ordinal or chain evidence beside a positioned run are `Unpositioned`. Main-series totals count only `MainSequence` works; other rows remain visible in scoped detail groups, and source ordinals—including decimals—must never be densely renumbered.
- Comic issues may use a scoped series/run Wikidata QID when no issue-level Wikidata item exists. Store `wikidata_qid_scope = series` and `qid_resolution_method = comic_series_rollup`, label the source as series/run metadata in the UI, and keep issue titles/descriptions/cover art issue-scoped.
- **Search** is cross-library discovery. The global Search action and Ctrl+K open `UniversalSearchOverlay` above the current page without navigating. It debounces and cancels obsolete requests, traps focus, restores focus when closed, and shows ranked normalized media, people, series, collections, and playlists from `GET /api/v1/display/search`. Enter or **View all results** opens `/search`, whose URL-backed Media, Result type, canonical year, and sort filters preserve cross-media sections and the selected-result preview.
- **Detail pages** are where users view an item and fix/edit that item inline. Media, series, standard collections, and people use the canonical full-width `/details/{entityType}/{id}` surface. The desktop cinematic stage occupies `95svh`, exposing its lower navigation while minimizing crop of native 16:9 artwork, and its edge-to-edge, top-center landscape backdrop extends beneath both the translucent global app bar and the translucent `SurfaceNavigationBar` at the hero's foot. A strong bottom fade protects text and hands the page off to following content; a restrained top fade protects global navigation and a left scrim protects the identity column. Home and detail pages use the exact same `HeroBackdrop` foreground geometry: album art, cover art, and book page/spine decoration must not have page-specific sizes or implementations. Music albums use that same hero and navigation contract: the cover supplies a blurred atmosphere, a large sharp album/record composition is centered in the right half, identity and actions grow upward from the shared lower-left anchor, Play and visually distinct Shuffle actions share the primary row, and utilities remain on the second row. MusicAlbum exposes only **Overview** and **Details** in the shared `SurfaceNavigationBar`. Overview uses a proportional Tracks/Credits split, keeps the borderless track list and Show missing control without search, resolves identified artists into the same square clickable people cards used by movie and TV credits, and conditionally renders every other owned album from the exact canonical primary artist in a full-width **More by** shelf. Technical and source information belongs only to Details. Audiobooks reuse the exact MusicAlbum Overview/Details navigation and borderless track-table layout; their embedded file segments are presented as tracks beneath the hero rather than as a unique chapter module. Audiobooks retain track progress, direct starts, bookmarks, speed, history, sleep, and other audiobook playback tools, use a substantially larger right-side cover where viewport height permits, and do not gain a video-style whole-book Restart pairing. Embedded track titles remain source-authored unless a user explicitly edits one; do not infer intros or automatically rename tracks. Editions remains retired from detail navigation. Structural details reserve the remaining stage for identity, then render the ordered sequence, collection, or owned-works array below it on Overview only. Standard collections use the neutral cinematic wash with no member-derived backdrop and show up to four representative owned artworks through the same `MediaArtworkGroupPreview` cluster used by collection tiles at a dominant hero scale. Their hero has no Open or lane action buttons; one functional Shuffle action opens or starts a random owned member, while a compact factual row shows the owned year range, total item count, and applicable Read/Watch/Listen counts. Book and comic covers share the same enlarged cover-only visual-height envelope; movies and TV without a true landscape backdrop use that generous foreground envelope as well. People use the larger portrait envelope and render one continuous page with no detail tab bar. A person uses the same title, role-credit, facts, and synopsis typography as media details; only the managed portrait treatment is person-specific. Linked identities use the same managed portrait-card treatment as cast and credits, without a redundant relationship subtitle beneath the linked person's name. When a collective pseudonym is explicitly credited, presentation and person attribution show the pseudonym alone; linked real identities remain relationships unless they are explicitly credited on another work. Real coauthors retain canonical order and compact bylines use `Author One; Author Two`. Living people show current age with Born; deceased people show age at death with Died. A person's owned music works collapse tracks into one album card and show the person's roles and year without a track count; neither artist nor song has a separate detail surface. No region overlaps or clips another. Role filters appear only with more than one real role, and Read/Watch/Listen filters appear only with more than one owned lane. Applicable selectors align left, Show missing and mixed-lane filters align right, and Jump to sits beside the array heading only above ten items. Every structural series array ends with a small owned summary and, only when the total is authoritative, missing/total text plus a simple progress bar. Overview follows the structural array, no detail page has a Universe or Related tab, and Details shows file facts then (desktop-only, edit-permitted) History. A person's works use managed portrait cover/poster art or square album art rather than cinematic landscape backgrounds, and their identity must prefer the owned asset's canonical title over a parent collection label when the work-level title is absent. Standard collection details resolve membership through the same catalog rules as the Collections surface. Playlists remain specialized Listen queue/edit surfaces and do not use the shared detail route.
- Detail hero formatting is consistent across every entity: semantic subtitles may sit under the title, but descriptions and synopsis text render only after the primary and utility action rows and the progress row.
- **Review Queue** (shown to people as **Needs Review**, in Settings → Libraries → Needs Review) is only for blocked, uncertain, or low-confidence items that need human confirmation.
- **Server Activity** lives in Settings → Server → Activity. Now and Library jobs preserve `/settings/general/playing-now` and `/settings/general/library-activity`. History, Usage and Performance use `/settings/activity/{history,usage,performance}`. Keep administrator diagnostics separate from personal Activity. Exclude Vault and Personal Space playback from reports. Delivery intervals are transient backup data with a local 30-day default and an Off switch.
- **Settings/Admin** is for configuration and system operations: library folders, provider setup, profiles and roles, device/profile UI settings, ingestion status, system health, logs, and diagnostics.
- The [immersive Photos timeline](engineering/specs/view-section.md#immersive-photos-timeline) maps Small, Medium (default) and Large to the existing Compact, Comfortable and Relaxed preferences. Keep density changes anchored, preserve profile boundaries and keep the date scrubber off Recently added.
- **View** is the personal mixed-local-media surface at `/view`. Each enabled profile owns one Personal Space backed by an internal `personal` library bridge; any number of sources/devices may feed that space without becoming separate libraries. The standard View shell has Photos (`/view`), Galleries (`/view/galleries`), Documents (`/view/documents`, hidden from profiles without the Documents permission, which child profiles start without), People (`/view/people`), and Places (`/view/places`). Documents reads PDF, Office and plain-text words in the `view.document_text_read` job and scanned pages and photos of paper with a local Tesseract helper in `view.document_ocr` (`config/ocr.json`, `src/MediaEngine.Application/LocalAssets/Ocr/`); files them through global tags, correspondents, document types and custom fields, an Inbox with local suggestions, auto-filing rules (`view.document_apply_rules`, `src/MediaEngine.Application/LocalAssets/Filing/`), saved views (private Smart Galleries), bulk editing and CSV export (`ViewEndpoints.Organisation.cs`, `ViewEndpoints.DocumentFiling.cs`, `ViewEndpoints.DocumentBulk.cs`); document words never reach Home, Search or Recommendations. Each View kind has its own library page at Settings > Libraries > View (Folders, Access and File handling tabs), and each source folder has one Show in Photos timeline switch (`view_source_policies`). Browser uploads use `Timeline/<year>/<month>/<date-time><type>.<ext>`; additional linked or managed folders preserve their hierarchy and opt into Photos independently. Mine contains only the active profile's Personal Space; Shared Library contains only accepted server-owned items. Shared Library access, submission, contribution review, and Gallery sharing are independent administrator policies. Selected owned items are submitted through `/view/contributions`; pending, declined, and cancelled submissions do not change files. Acceptance records the curator decision before an asynchronous verified transfer. Managed originals move only after every Shared destination verifies; linked read-only originals are copied. Durable per-item state and an audit timeline expose completion, cleanup pending, and recovery. The contribution surface retains `View > Shared Library > Contributions` breadcrumbs and does not become a sixth primary View destination. Collections may reference a whole Gallery or a versioned View rule, never individual local asset IDs, and must reapply View authorization. View assets never enter catalogue identity, provider, Wikidata, canonical-claim, or Review Queue workflows. People and Places report only real provenance-aware annotations/GPS metadata; face recognition, object/scene detection, photo captioning, semantic search, maps, public links, and mobile backup/sync remain unimplemented until backed by real clients and processors.
- View uploads use the same intake and duplicate checks for the Dashboard and phones. Keep camera backup opt-in with its own `view.upload` consent. A device assignment belongs to the paired account, device and confirmed profile revision. Serialize owner changes with filing. Never infer the backup owner from the browsing profile or delete camera originals. Keep the SDR fallback until HDR rendering passes physical display tests.
- Library behavior is policy-driven. Only `catalogued` and `personal` library kinds exist. Catalogued libraries normally use enriched metadata; personal libraries may use local-preferred, local-only, or manual metadata and belong in View. Local-only and manual content must not be sent to external identity or metadata providers.
- System backup archives contain a consistent SQLite snapshot, a manifest, and non-secret configuration. Restore validation and staging occur while the Engine is running; application happens before the data store opens on the next Engine start, preserving the previous database as a recovery copy.

The old all-in-one management workspace has been removed and must not be rebuilt. Do not add routes, navigation, docs, tabs, or a separate media-fixing workbench for it. Normal media corrections happen in the universal editor on the item's own page (the pop-over editor: family tree, tools, Review changes); Needs Review opens the item's page in that editor.

Current UI entry points:

1. `src/MediaEngine.Web/Shared/MainLayout.razor` for the global shell, search, My List, unified activity indicator, permission-aware account menu, engine status, command palette, and persistent playback host. The account menu owns Needs Review attention; do not restore a standalone notification button.
2. `src/MediaEngine.Web/Components/Pages/LibraryBrowsePage.razor` for Home/discovery.
3. `src/MediaEngine.Web/Components/Cinematic/CinematicHeroCarousel.razor`, `CinematicHeroSurface.razor`, and `SurfaceNavigationBar.razor`, plus `src/MediaEngine.Web/Components/Details/DetailHeroContent.razor`, for Home/detail cinematic presentation and shared navigation.
4. `src/MediaEngine.Web/Components/Pages/ReadPage.razor` and `src/MediaEngine.Web/Components/Pages/WatchPage.razor` for the `/read` and `/watch` lane landing pages.
5. `src/MediaEngine.Web/Components/Browse/MediaBrowseShell.razor` for detailed Read/Watch/Listen browse behavior under tab routes.
6. `src/MediaEngine.Web/Components/Details/DetailPage.razor` for detail surfaces and modal edit launch points.
7. `src/MediaEngine.Web/Components/Pages/RecentlyAddedPageContent.razor` for the exception queue (its Needs Review section; `/settings/review` redirects there).
8. `src/MediaEngine.Web/Components/Editor/EditorPanelHost.razor` (the Editor window: the item header with its navigation row `EditorHeaderNav` (home, Season or Section, item dropdown with supporting files and a folder button), tabs and a fixed footer with Delete, the write-back status, Discard and Save changes), with its tools `EditorDetailsPanel`, `EditorArtworkTool`, `EditorMatchPanel`, `EditorSupportingFilePanel`, `EditorHistoryTool` and `BulkEditPanel`, the supporting-files browser `EditorFileBrowserDialog`, and `ReviewChangesView` for Review changes.
9. `src/MediaEngine.Web/Components/Settings/IngestionTasksTab.razor` for the Ingestion dashboard at `/settings/ingestion`; it uses the Engine `GET /ingestion/presentation` and `GET /ingestion/queue-progress` views plus SignalR ingestion progress.
10. `src/MediaEngine.Web/Services/Playback/PlaybackSessionController.cs`, `src/MediaEngine.Web/Components/Player/PlaybackShell.razor` and `src/MediaEngine.Web/Components/Player/PlaybackControlCatalog.cs` for Listen playback state, typed commands, and the shared bar and its controls.

Treat stale references to old all-in-one workspace components, retired CSS prefixes, broad management workbenches, or removed-workspace docs as cleanup candidates.

[Private Worlds](engineering/specs/world-builder-m8b.md) use the active human administrator’s profile and one authorized source file. Keep manual changes out of shared catalog edits, automated enrichment and Companion answers. Preserve source checks on both save and read, including undo. Derive choices from the shared type and relation rules. Filter by current source and progress before resolving identities, illustrations, paths and Collections discovery. [Personal drafts](engineering/specs/world-draft-review.md) require explicit opt-in, synthetic grants and simulated delivery. Never register a live drafting provider. Only a reviewed connection may enter private history.

Reading & Listening Sync uses verified local passages in EPUB Contents and audiobook Chapters. Preserve profile access to both files, file-relative times, explicit confirmation and independent progress. Server administrators control speech and scheduling in AI → Models and hardware. Keep the server-wide cache clear action behind pause, idle and confirmation. See [local alignment](engineering/specs/reading-listening-alignment.md#engineering-handoff).

## Quality Gates and Regression Rules

- **Pre-beta destructive cutover and validation rule:** until the product owner explicitly declares the product ready for public beta or changes this rule, solve ingestion, enrichment, identity, organization, and artwork defects systemically in the normal pipeline. Do not add repair jobs, data backfills, corrective migrations, startup fixups, or one-off code that mutates an existing catalogue to compensate for a defect. Validate the corrected behavior by wiping disposable development application state and performing a fresh ingest from the configured source media. Development database and configuration state may be deleted, reset, or rebuilt to reach the current target architecture. Do not add backups, data-preserving migrations, compatibility readers/writers, route aliases, dual schemas, or legacy fallbacks for pre-beta state. Fail fast on obsolete state and reingest. This rule applies only to disposable application/configuration state; existing/read-only media sources and user-owned originals must still be protected from unintended moves, renames, writeback, overwrite, or deletion.
- Do not recreate the old all-in-one management workflow. No new routes, implementation types, navigation labels, docs as current product behavior, or all-in-one media correction workbenches for it.
- Do not add backward compatibility, legacy fallback paths, compatibility readers/writers, migration shims, old route aliases, old config-key support, dual-schema support, or old workflow facades unless the user explicitly asks for that exact compatibility behavior. Prefer failing fast with a clear error or removing unsupported legacy state. If compatibility is explicitly approved, document the request, scope, sunset/removal criteria, and tests in the same change. Legacy database backup/reset is allowed as data safety, but not as in-place migration support.
- Normal detail-page fixes and Review use the universal editor from the item's own page in the pop-over editor, with no editing bar, pencils or edit mode (the Chronicle explorer edits the Universe and its characters, places and organisations the same way). TV episode titles in owned episode lists open the episode detail surface, while the adjacent explicit Edit action launches the episode-scoped editor directly. Keep normal Details lean (presentation overrides plus profile-local library preferences), keep provider facts read-only, and put structural parent moves in Matching.
- Only administrators may link an unmatched person in Edit → Match. Preview the QID or Wikipedia URL, revalidate on confirmation, and preserve the existing biography. A new Wikipedia biography requires a human identity and a matching final article QID.
- Single-item editing keeps metadata, local fields, and sorting in Details; it does not expose a separate Options tab. File shows physical-file state only, while History owns identity, metadata, artwork, and ingestion events. A retail rematch synchronously replaces provider-managed artwork and refreshes the detail hero before background Wikidata alignment proceeds.
- Main Listen host adapters read `PlaybackSessionController`; reusable controls consume captured snapshots and command sinks rather than another circuit's controller. The bar and its controls come from `PlaybackShell` and `PlaybackControlCatalog`; browser-specific transport belongs behind the persistent Web audio host and `listenPlayback` JS bridge. Music shuffle/repeat, queue/history access, and audiobook speed/chapters/history/bookmarks/sleep tools remain available from the bar, the Now playing page and the phone's expanded player. Music play counts are profile-scoped and qualify after 30 seconds of genuine listening, or 50% for tracks shorter than 30 seconds; forward seeks do not count as listening time.
- Player controls use `PlaybackUtilityGlyph` stroke glyphs (24 px in 44 px targets; no Material icons, guarded by `PlayerGuardrailTests`). The bar keeps Play at true center and its seek rail on the top edge. Desktop/tablet Close player saves guarded paused resume and stops only the captured session; closing while another device plays ends that remote session first. Phone Collapse is presentation-only; phone players have no session-stop Close. Desktop Now playing is the `/listen/now-playing` page and there is no pop-out window. Every tool opens one `PlaybackPanel` at a time (bottom sheets on phones and touch tablets) without page reflow; Ingestion retains its layout-sidebar lease and resize behavior. Speed and Sleep timer are separate tools (`PlaybackSpeedPanel`, `SleepTimerPanel`; Sleep timer is for audiobooks only). Sleep choices request an authoritative arm whose selected minutes, absolute deadline and verified chapter boundary are independent of bookmark draft leases. Follow the playback architecture page on docs.tuvima.com and the spec `engineering/specs/archive/unified-player-v2.md`.
- Review Queue is the exception workflow for blocked, uncertain, low-confidence, or unresolved items. Settings/Admin is for configuration and operational state, not a normal media correction workspace.
- Use `IDatabaseConnection.CreateConnection()` for normal repository, read-service, endpoint, background-job, and request-path database work. Dispose each short-lived connection with `using`.
- `IDatabaseConnection.Open()` is startup/schema/integrity-only. New uses outside `DatabaseConnection`, Engine startup, or explicitly documented test fixtures should fail guardrail tests.
- Current storage epoch is `guid-blob-v12-profile-held-access`: internal SQLite GUIDs are 16-byte BLOBs, external IDs remain TEXT, API JSON still returns GUID strings, and legacy TEXT-GUID databases are reset/reingested rather than migrated in place.
- The data structure changes only through numbered upgrade steps in `src/MediaEngine.Storage/Schema/Upgrades/` (`NNNN_short_name.sql` or a `DataStoreCodeUpgradeStep`). Each runs once, is recorded in `data_store_upgrades`, and is never edited after release. `Schema/schema.snapshot.sql` is generated; refresh it with `pwsh -File tools/Update-SchemaSnapshot.ps1`. See the "Changing the data store" page on docs.tuvima.com.
- SQLite connections use WAL plus `synchronous=NORMAL`, `busy_timeout=5000`, memory temp storage, a 16 MiB page cache target, and a 256 MiB mmap cap for local ingestion throughput. The accepted tradeoff is that an OS/power crash can require reingesting the most recent file changes.
- Microsoft.Data.Sqlite does not provide asynchronous I/O. Repository APIs may
  remain `Task`-shaped, but SQLite/Dapper commands execute synchronously after a
  cancellation check; do not use their misleading async methods or wrap
  database work in `Task.Run`.
- Transactional writes use `IDatabaseConnection.ExecuteWriteAsync`. Only the
  global writer-semaphore wait is asynchronous; the callback is synchronous,
  bounded SQLite work that commits or rolls back before the lock is released.
- `canonical_values` is scalar-only. Multi-valued metadata belongs in `canonical_value_arrays`; do not reintroduce packed delimiter storage or compatibility readers.
- Provider/Wikidata/Wikipedia text shown in the Dashboard needs source attribution when available: provider name, source title, source URL, license, retrieved timestamp, and whether the displayed value was modified or summarized.
- UI comma-separated lists use standard English punctuation: no space before a comma and exactly one space after it. Linked genre pairs must preserve that grammar and remain together without wrapping between genres.
- Read, Watch, and Listen detail heroes use one shared identity column: logo or written title, sequence context, credits, and compact facts align to the left edge of the primary action button. Utility actions use icon-left-of-label controls, grow from the same left edge, and sit on the line below the primary action.
- The Engine detail composer selects a typed primary detail module; the Dashboard must not infer the module from route or tab names. A person's **Works in Your Library** contains only owned media from canonical eligible contributor credits, deduplicates each work, preserves all eligible roles on that work, and supports lane and role filtering. It must never expand into an external career filmography or use broad `person_media_links`.
- Detail navigation occupies a translucent shelf at the foot of the `95svh` cinematic stage so the backdrop continues visibly beneath it. Structural arrays use their own full-width surface below navigation and render only with Overview; Overview combines the full attributed description or biography, a purpose-built role-aware cast/credits peek, and series or collection context when applicable. People are the exception: biography, details, and owned works form one continuous page with no tab shelf. Music albums use **Overview** and **Details** tabs: Overview contains only the borderless track list, a right-side role-aware clickable credits rail, and the conditional full owned-album **More by** shelf, while source and technical detail content renders only under Details. Do not repeat the primary array in other tabs or Details. Audiobook tracks use the same borderless Overview table and Overview/Details navigation as music albums; do not restore a hero-embedded audiobook Chapters module, Editions, Play All, track search, or a duplicate My List control inside the list.
- Home and detail heroes must compose `CinematicHeroSurface`/`CinematicHeroCarousel` with `DetailHeroContent`; do not create a second cinematic identity, facts, action, progress, or synopsis renderer. Read, Watch, Listen, and Collections do not render landing heroes. Home has no lane-scope submenu. Lane scope controls are real routes, while detail lower navigation uses `SurfaceNavigationBar`. The Home slide background opens details; group-opening actions such as **Open Show** use an open affordance, while direct media actions start playback or reading and progressed Home slides use the lane-specific Continue label plus Resume/Restart behavior where applicable. Keep item-specific detail route state and content unchanged when evolving navigation.
- Listen landing shelves are album-first. Do not emit individual music-track cards into Home or Listen landing rows; group newly ingested tracks into album cards and expose track identity through `DisplayCardDto.PreviewItems` and album/detail routes.
- UI display artwork should use managed Engine URLs or settled placeholders. Do not expose stale direct provider image URLs on lane cards, shelves, albums, detail pages, search results, or review cards.
- Avoid silent `catch { }` blocks. Best-effort failures need a justification comment or an explicit guardrail allowlist entry; user-visible failures need logging and degraded/error UI.
- Domain must stay independent of Web, API, Storage, Providers, Ingestion, Processors, AI, and UI packages. UI should consume view models/contracts/typed clients, not storage implementation models.
- `MediaEngine.Contracts` is the sole owner of product-defined types serialized
  over non-frozen HTTP or SignalR boundaries. API/Application/Domain models must
  cross through explicit boundary mappers; Dashboard-only wrappers may add
  presentation state but must not mirror or redefine the JSON contract.
- The only frozen wire exception is the exact Dashboard-local
  `UniverseEnrichmentProgressEvent` SignalR payload.
  Universe HTTP DTOs are not exempt, and the exception must not gain types or
  fields.
- Preserve contract `[JsonPropertyName]` values, casing, defaults, nullability,
  collection shapes, and editor-required mutability. Contract completeness
  includes ingestion `count_unit`, person/collection roles, complete AI
  settings and `cpu_pressure`, and complete collection, playback/text-track,
  and plugin fields; do not reintroduce narrower API or Web mirrors.
- Keep `BoundaryContractGuardrailTests`, `WireContractSnapshotTests`, and
  focused contract shape/round-trip tests as ratchets. New boundary debt and a
  growing frozen exception are build failures.
- Domain aggregates expose child collections, property bags, and lifecycle state as read-only views. Mutate them through explicit aggregate methods (`Work.LinkToWikidata`, `Collection.SetVisibility`, `Collection.ChangeResolution`, and the named child methods), and keep repository hydration explicit instead of making aggregate internals public again. Persisted aggregate enums convert only through `AggregateStateSerializer`; unknown values fail fast.
- Razor components must not contain direct SQL. API endpoints should move SQL-heavy behavior into repositories/read services when touched.
- When product concepts, navigation, editing flows, database lifecycle, Docker startup, or CI checks change, update README/docs/AGENTS/CLAUDE in the same change.
- Every Dashboard code change requires visual validation of each affected surface at a representative desktop viewport (including 1920×1080 when layout scale is involved) in addition to automated tests. Capture the rendered state before and after changes when correcting a visual regression, and verify that responsive or lower-height rules do not override the intended desktop result. Keep review/QA screenshots and capture images under ignored `.tmp/` or fixture outputs; never commit them. Only measurement JSON or keyboard traces may be committed as evidence. Images are committed only when they illustrate user or developer documentation.
- Before finalizing code changes, run at minimum `dotnet restore MediaEngine.slnx`, `dotnet build MediaEngine.slnx --no-restore`, and `dotnet test MediaEngine.slnx --no-build`. Run docs, Docker, format, and dependency checks when those areas are touched.
- For sequence/artwork ingestion fixes, validate with a fresh ingest rather than in-place repair. Stop Engine/Web, wipe only `C:\temp\tuvima-watch\books`, `C:\temp\tuvima-watch\audiobooks`, `C:\temp\tuvima-watch\tv`, `C:\temp\tuvima-watch\movies`, `C:\temp\tuvima-watch\music`, `C:\temp\tuvima-watch\comics`, and `C:\temp\tuvima-library`, then restart and inspect database/API results before visual Dashboard checks.

Watch Together chat follows [the self-hosted contract, sections 0a and 14](engineering/contracts/self-hosted-apps-contract.md). The server owner moderates. Keep personal mute and block, owner removal and undo, and playback position updates. Never offer chat reporting or retain messages after a session. All clients use the Engine's first-use notice.

Keep the Recycle bin page unavailable until a current, non-restricted profile is confirmed. Invitation acceptance stays in the browser. Never put an invitation code in an app URI or store link. Opening, moving or retrying the built-in HTTPS router mapping requires a secured administrator, a certificate source and no known shared public address. Use simulated networking for automated checks.

Keep the Remote access password check separate from authorization. Household Tuvima ID links can satisfy member readiness only while sign-in is available. Administrators still need their own local credential. Preserve HTTP 429 and Retry-After on throttled device polls and return the OAuth slow_down interval without changing the rate limits.

## Repository Map

### Main application code

- `src/MediaEngine.Api`
  - The Engine's web host (the shell) and composition root. It keeps only what is bound to requests and live connections: endpoints, SignalR hubs, request middleware, request-bound security, start-up wiring and developer support. Its `Services/` folder is a fixed allow-list of 68 web-bound files (`tests/MediaEngine.Application.Tests/shell-services-baseline.txt`); new services go in the Application module (ADR 0017).
  - `Program.cs` is a short list of start-up steps; focused modules in `DependencyInjection/` register services, the rate limits, the host plumbing and the request pipeline, and endpoints (`Tuvima*ServiceCollectionExtensions.cs`, `Engine*Extensions.cs`).
  - If you want to understand what the whole system starts and how parts are wired together, start here.

- `src/MediaEngine.Application`
  - The Engine's logic, filed by area (one folder per area, namespace `MediaEngine.Application.<Area>`, for example `Pipeline`, `Playback`, `Plugins`, `Settings`, `Backups`, `Networking`).
  - May lean on the data store, providers, ingestion, intelligence, processors, AI, identity and plugin modules; never on web hosting. Each area registers through `DependencyInjection/Tuvima<Area>ServiceCollectionExtensions.cs`; its tests are in `tests/MediaEngine.Application.Tests/<Area>/`.
  - `ReadModels/` and `Services/IReadServices.cs` hold the read-model DTOs and query interfaces.

- `src/MediaEngine.Web`
  - The Blazor Server dashboard. `Program.cs` is a short list of calls into the modules in `Startup/` (networking, authentication, Engine clients, screen state, UI, pipeline and routes); the Engine proxy routes are `Endpoints/EngineProxyEndpoints.cs`.
  - Uses typed HTTP clients to call the Engine API.
  - Uses SignalR for live progress and activity updates.

- `src/MediaEngine.Domain`
  - The shared language of the system.
  - Holds core aggregates, entities, enums, constants, shared configuration
    models, and inward-facing interfaces.
  - This project defines things like assets, editions, works, collections, universes, profiles, and the contracts other layers implement.
  - `Services/` also hosts the cross-cutting shared primitives every layer uses instead of re-implementing: `StringHelpers` (FirstNonBlank/FirstNonBlankOr), `MediaTypeParser` (canonical media-type alias table), `Hashing` (Sha256Hex, DeterministicGuid), `MediaMimeTypes`, `MediaEngineJson` (cached JsonSerializerOptions), and `EpisodePatterns` (shared SxxExx regex). Guardrail tests ban private re-declarations.

- `src/MediaEngine.Contracts`
  - The canonical HTTP and SignalR wire assembly shared by Engine and Dashboard.
  - Owns request, response, nested payload, and real-time event shapes; it does
    not own Dashboard presentation state or persistence projection rows.
  - Boundary mappers adapt internal models into these contracts when the shapes
    are not already identical.

- `src/MediaEngine.Storage`
  - SQLite repositories, numbered data store upgrade steps (`Schema/Upgrades/`), and config loading.
  - Every concrete repository belongs here. API services must not hide
    persistence behind `Store` or `DataService` names.
  - This is where persistent state lives: media records, review queue, activity log, provider cache, search index, reader progress, UI settings cache, and more.

- `src/MediaEngine.Ingestion`
  - The file intake pipeline.
  - Watches folders, debounces file system noise, hashes files, detects duplicates, runs processors, creates review items, and triggers organization/write-back work.

- `src/MediaEngine.Processors`
  - Reads actual media files.
  - Extracts metadata from EPUB, audio, video, comics, and generic files.
  - Also contains supporting media services like FFmpeg-based extraction and hero-banner generation.

- `src/MediaEngine.Intelligence`
  - Decides which metadata wins when sources disagree.
  - Handles scoring, fuzzy matching, identity matching, and collection arbitration.
  - The key mental model is "decision logic," not storage or UI.

- `src/MediaEngine.Providers`
  - Talks to outside metadata sources and runs the hydration pipeline.
  - Includes config-driven provider adapters, reconciliation, person enrichment, search, universe graph population, and the nightly enrichment catch-up.
  - A lot of provider behavior is driven by JSON config instead of hardcoded subclasses.

- `src/MediaEngine.AI`
  - Local model configuration, model downloads, model lifecycle management, hardware benchmarking, and AI-powered features.
  - Model roles are selected through `config/ai.json` `model_catalog` and `role_requirements`; prefer the smallest model that passes validation gates instead of promoting larger models because hardware is available.
  - Features include smart filename cleaning, media type advice, vibe tags, TLDR generation, taste profiling, description intelligence, cover-art checks, and Parakeet v3 for audiobook checks and Silero VAD for subtitle timing without video transcription.

- `src/MediaEngine.Identity`
  - Profile management and multi-user rules.
  - Small project, but important for roles and user-facing account behavior.

### Supporting folders

- `tests/`
  - One test project per major source project.
  - Mirrors the production code layout closely.

- `config/`
  - Extremely important in this repo.
  - Holds core settings, libraries, providers, AI settings, scoring priorities, pipelines, hydration behavior, UI/device profiles, narration phrases, and secrets overlays.
  - Many behavior changes happen here without changing C# code.

- `docs/`
  - Only two machine-readable data files: `reference/approved-plugins.json` (read by the Engine from GitHub) and `reference/plugin-host-v1.openapi.json`. The public documentation lives in the `tuvima-docs` repository and is published at https://docs.tuvima.com/.

- `engineering/`
  - Plans, historical reports, and non-image verification evidence; not part of the published docs.

- `docker/`
  - Container entrypoint and packaging support.

- `tools/`
  - Local utilities and bundled support assets such as FFmpeg, reports, and test data.

- `assets/`
  - Branding assets. Documentation screenshots have been removed pending replacement.

## How The Parts Fit Together

Think of the product as a pipeline with a UI on top:

```text
Watch folders
  -> Ingestion
  -> File processors
  -> Intelligence/scoring
  -> Retail identification (Stage 1)
  -> Wikidata bridge resolution (Stage 2)
  -> Quick hydration
  -> Universe enrichment (Stage 3)
  -> SQLite + .data/assets + file organization + write-back
  -> API + SignalR
  -> Dashboard
```

In plain English:

1. A file appears in a watched folder.
2. The ingestion layer notices it, waits for file activity to settle, and makes sure it is not a duplicate.
3. File processors inspect the file itself and extract whatever metadata is already available.
4. Intelligence services decide the best current title/author/type values from the claims gathered so far.
5. Retail Identification (Stage 1) runs the configured provider chain for the media type. Music is configured as MusicBrainz first for canonical recording/release IDs, then Apple for artwork and retail metadata; other lanes use their configured retail/catalogue providers for cover art, descriptions, ratings, and bridge identifiers.
6. Wikidata Bridge Resolution (Stage 2) uses bridge IDs from Stage 1, such as ISBN, ASIN, TMDB ID, MusicBrainz ID, and Apple IDs, to find the canonical Wikidata entity (QID). This provides universe linkage, person relationships, and canonical metadata. If Stage 2 finds no QID, the item keeps its retail data and is flagged for periodic re-checking.
7. Quick Hydration gets the item visible with core identity, canonical values, and managed artwork.
8. Collection finalization assigns the item to its lane shelf and resolves any broader parent collection only when trusted shared relationships exist. This also runs for retained retail identities that have no Wikidata QID.
9. Universe enrichment (Stage 3) expands people, fictional entities, relationships, narrative roots, lyrics/subtitles, and additional artwork.
   Resolve a multi-file book from consistent work-level evidence across its active files. Preserve locks, rejections and edition boundaries. A series can supply a narrative root, but only title-specific evidence establishes a character appearance in a book. A series sharing its Universe identifier needs independently visible world content before the profile can open the Universe.
10. Storage writes the results into SQLite and stores managed artwork/headshots under `.data/assets/...` through `entity_assets` or the relevant person/entity table. Sidecars beside media files are optional exports only.
11. Organization and write-back services can move files into the library structure and write metadata back into the files.
12. The API exposes all of that state to the Dashboard.
13. SignalR broadcasts live events so the UI can update while ingestion and enrichment are happening.

Two-pass enrichment: The Quick pass gets the item visible on the Dashboard fast (core identity + cover art). The Universe pass runs later in the background for deep enrichment (relationships, people, fictional entities, additional images).

Canonical deep-dive: the ingestion, identity and enrichment pipeline page on docs.tuvima.com.

## A Non-Developer Guide To The Data Model

These are the most important concepts:

- **MediaAsset**
  - A real file you own on disk.
  - Example: one `.epub`, one `.m4b`, one `.mkv`.

- **Edition**
  - A specific release or format of a story.
  - Example: "First Edition Hardcover", "Director's Cut", "4K Blu-ray".

- **Work**
  - The underlying story or title, independent of format.
  - Example: the idea of *Dune* as a book or film title, not one specific file.

- **Collection**
  - The main grouping/browsing container for related works.
  - Depending on context, a collection may behave like a universe, a smart collection, a system list, a mix, or another discovery surface.

- **Universe**
  - A larger umbrella that can contain multiple collections.
  - Useful when several related groups belong to one broader narrative world.

- **Profile**
  - An experience identity with preferences, restrictions, history, and a Personal Space.
  - The active profile must be backed by a live account/profile grant. Settings navigation uses Engine-projected authority; browser storage and seed profiles do not grant access.

- **Review Queue**
  - The safety net for uncertain matches.
  - If the system is not confident enough, it stores the item for human review instead of pretending it knows the answer.

The easiest way to explain the hierarchy is:

```text
file on disk -> MediaAsset -> Edition -> Work -> Collection -> Universe
```

Not every item reaches every level. Some files remain standalone if the system cannot confidently link them to a larger story world.

## What The Engine Actually Does At Startup

Reading `src/MediaEngine.Api/Program.cs` and the modules it calls (`src/MediaEngine.Api/DependencyInjection/`, `src/MediaEngine.Api/EngineStartup.cs`), the Engine does far more than expose HTTP endpoints. It also:

- opens SQLite, applies pending numbered data store upgrade steps (with a safety copy first) and tops up built-in reference rows
- loads structured config from `config/`
- registers providers and HTTP clients
- wires up ingestion, scoring, hydration, search, and write-back services
- starts recurring background jobs
- sets up local AI model management and auto-download
- warms caches
- starts SignalR for real-time events
- exposes health checks and API endpoints

That file and the modules it calls are the best "whole-system map" in the repository; the start order and the list of registrations are pinned by the Engine snapshot tests (`tests/MediaEngine.Api.Tests/Fixtures/`).

## Configuration Matters More Than Usual

This codebase is not only code-driven. A large amount of product behavior lives in JSON:

- `config/core.json` controls core paths and runtime behavior
- `config/libraries.json` describes watched libraries and media-type hints
- `config/providers/*.json` defines provider behavior
- `config/ai.json` defines local models, AI feature flags, and schedules
- `config/pipelines.json`, `config/scoring.json`, and `config/field_priorities.json` influence how metadata wins
- `config/ui/` controls palette, device profiles, and UI defaults
- `config/secrets/` overlays provider credentials

Before changing C# for behavior that looks configurable, check `config/` first.

## Best Entry Points For Reading The Code

If you are new to the repo, read these files in roughly this order:

1. `README.md`
2. `src/MediaEngine.Web/Shared/MainLayout.razor`
3. `src/MediaEngine.Web/Components/Browse/MediaBrowseShell.razor`
4. `src/MediaEngine.Web/Components/Details/DetailPage.razor`
5. `src/MediaEngine.Web/Components/Pages/RecentlyAddedPageContent.razor` (Needs Review)
6. `src/MediaEngine.Api/Program.cs`
7. `src/MediaEngine.Api/DependencyInjection/`
8. `src/MediaEngine.Web/Program.cs`
9. `src/MediaEngine.Ingestion/IngestionEngine.cs`
10. `src/MediaEngine.Providers/Services/HydrationPipelineService.cs`
11. `src/MediaEngine.Intelligence/PriorityCascadeEngine.cs`
12. `src/MediaEngine.Storage/ConfigurationDirectoryLoader.cs`
13. `src/MediaEngine.Storage/DatabaseConnection.cs`

That sequence explains the product, the runtime wiring, the intake flow, the enrichment flow, the decision logic, and the persistence/config layer.

For the Developer area (Settings > Developer), start from the developer tools guide on docs.tuvima.com and decisions 0012 and 0013 in `engineering/architecture/decisions/`. The code: plugin loading, approval, install and the four kinds are under `src/MediaEngine.Application/Plugins/` (`PluginCatalog.cs`, `PluginPackageInstaller.cs`, `Declarative/`, `Service/`, `Sandbox/`, `AiFeatures/`); the contracts every kind shares are in `src/MediaEngine.Plugins/`; the one event list is `src/MediaEngine.Application/Events/LibraryEvents.cs`; notifications are under `src/MediaEngine.Application/Notifications/`; backups and their destinations are under `src/MediaEngine.Application/Backups/`; the Local AI engine room is `src/MediaEngine.AI/EngineRoom/`.

## Practical Reading Notes

- Ignore `bin/`, `obj/`, `.data/`, and `logs/` when learning the architecture.
- Expect product branding (`Tuvima`) and code naming (`MediaEngine`) to coexist.
- The Engine is the operational center of the app.
- The Dashboard is mostly a client of the Engine, not the place where core business rules live.
- Tests are organized by layer, so they are often the fastest way to confirm intended behavior once you know which project you are in.

## Where the detailed rules live

- Keep Lens tied to the authorized edition and completed subtitle cues. A mention alone cannot identify a speaker. Show connections in Universe Explorer only from visible data. See [Lens and Companion](engineering/specs/universe-detail-and-phone-companion.md).

Detailed working rules moved out of this file on 2026-10-17 so there is one copy of each:

- Dashboard product-surface rules (Collections, TV, Libraries, Setup, editor model, Home, player): `.claude/rules/dashboard-surfaces*.md` (index in `dashboard-surfaces.md`)
- Dashboard code map, CSS ownership, icon rows, native controls and release styling: `src/MediaEngine.Web/CLAUDE.md`
- Access authority: `.claude/rules/security.md` and the security architecture page on docs.tuvima.com
- Shared AI storage and worktree retention: `.claude/rules/build-and-ai-runtime.md`
- Everything cross-cutting: root `CLAUDE.md`; specs and planning docs: `engineering/README.md`

Agents other than Claude Code should read those files directly; they are plain Markdown.
