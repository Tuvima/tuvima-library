# How Tuvima is built

> **Status:** Current · **Last updated:** 2026-10-17 · **Related docs:** [Product overview](../product/overview.md) · [Decisions](decisions/README.md) · [Architecture summary (public, deeper)](../../docs/architecture/architecture-summary.md) · [Technical overview (public)](../../docs/architecture/technical-overview.md)

Part 1 is plain language for planning. Part 2 lists the code patterns and paths that work packets refer to.

## Part 1 — In plain language

Tuvima is two programs that run on the person's computer or server:

- **The Engine** does the work in the background. It watches the media folders, reads each file, works out what it is, fetches artwork and details from metadata providers (and Wikidata, the shared knowledge base that connects works across formats), organises files if the person allows it, and remembers everything in a single local data store. It also streams media to players and native apps.
- **The Dashboard** is the website people use in their browser. It asks the Engine for what to show and sends back what people do (play, rate, edit). Native apps (Android, Apple, Roku, TV web) talk to the same Engine.

**How a file becomes a title on screen:** the Engine waits for a new file to finish copying, fingerprints it, reads what's inside (title, author, embedded art), guesses what it is, looks for a match in a retail provider (for example TMDB for films), confirms it against Wikidata, quickly fills in the basics so it can appear, then enriches it in the background (people, characters, universes, more artwork) and finally organises the file. Every step is a durable job, so a restart picks up where it left off. If the Engine isn't confident, the item goes to **Needs Review** instead of being guessed.

**How Tuvima decides which fact wins:** every source's claim is kept. A **Priority Cascade** picks what to show: the person's own locked edits first, then each field's preferred provider, then Wikidata, then the most confident claim.

**Where things are kept:** one SQLite data store per installation (the catalogue, profiles, progress), plus managed artwork and caches in the library's `.data` folder. Configuration is a set of JSON files in `config/` (providers, scoring thresholds, libraries), so a lot of behaviour changes without code changes. Secrets are kept separately and never committed.

**Who can do what:** accounts sign in and hold permissions; profiles hold the personal experience. Administrators need an active admin grant. Apps get their own revocable permissions.

**Optional local AI** (language and speech models) runs on the same machine when the hardware and model files are available.

## Part 2 — Key patterns (for work packets)

### Projects (`MediaEngine.slnx`, all `net10.0`)

| Project | Role |
|---|---|
| `Domain` | Core concepts (Work, Edition, MediaAsset, Collection, Profile), rules, enums, ports. No outside libraries. |
| `Contracts` | Every type sent between Engine and Dashboard (ADR 0004). |
| `Application` | Read-model DTOs and query interfaces. |
| `Storage` | Dapper repositories, `Schema/Upgrades/` (numbered data store upgrade steps), `Schema/schema.snapshot.sql` (generated), `ReferenceDataTopUp`, `DatabaseConnection`, config loading (ADR 0001, 0003). |
| `Intelligence` | Priority Cascade, identity strategies, collection/universe resolution, fuzzy matching. |
| `Processors` | Embedded-metadata readers (EPUB, audio, video, comic, PDF). |
| `Providers` | Config-driven provider adapters and enrichment workers. |
| `Ingestion` | Folder watchers, hashing, dedup, organisation, the tag writers (only the scheduled file-write run calls them, ADR 0014). |
| `AI` | Local LLM/Whisper lifecycle. |
| `Identity` | Accounts, profiles, authentication. |
| `Admin` | Host-side admin console (password reset, recovery). |
| `Plugins` + `Plugin.*` | Plugin contracts and in-process plugins (segment detection, Fandom lore). |
| `Api` | The Engine: composition root, endpoints, SignalR hubs, the scheduled file-write run (`Services/FileWrites/`, View writer in `MediaEngine.Application/LocalAssets/FileWrites/`) and helper tools (`Services/Tools/`; the ExifTool runner is in `MediaEngine.Application/Tools/ExifTool/`). |
| `Web` | The Dashboard (Blazor Server). Code map: `src/MediaEngine.Web/CLAUDE.md`. |

Tests: one `tests/MediaEngine.<X>.Tests` project per source project, plus `Performance.Tests`. Native clients: `clients/` (outside the solution).

### Patterns

- **Data access:** SQLite + Dapper, no Entity Framework. Repositories (`*Repository`) open a short-lived connection with `IDatabaseConnection.CreateConnection()` per unit of work. Structure changes are numbered upgrade steps in `Schema/Upgrades/` (each runs once at startup and is recorded in `data_store_upgrades`); pre-release breaking changes reset the data store. Main tables: `works`, `editions`, `media_assets`, `collections` (with `parent_collection_id` for universes), `metadata_claims`, `canonical_values` / `canonical_value_arrays`, `identity_jobs`, `review_queue`, `persons`, profile/account tables.
- **Engine composition:** `Api/Program.cs` is thin; services register in focused `AddTuvima*` modules under `Api/DependencyInjection/`. Endpoints stay thin and delegate to services and repositories.
- **Background services:** ~50 hosted services (`IHostedService`/`BackgroundService`), mostly in `Api/Services/` — e.g. `IngestionEngine`, `PipelineStageHostedService`, `NightlyEnrichmentSweepService`, `MetadataHarvestingService`, `EncodeQueueService`, `StorageMaintenanceHostedService`, `ProviderHealthMonitorService`. Work is recorded as durable job rows so restarts recover.
- **Real-time:** two SignalR hubs (`Api/Realtime/Intercom.cs`, `ApplicationEventsHub.cs`) push progress and changes to the Dashboard and apps.
- **Dashboard state:** scoped state services registered in `Web/Program.cs` (for example `UniverseStateContainer`, `IngestionLiveDashboardState`, `ShellActivityState`, `ListenPageState`, `PlaybackStateMachine`, `EngineApiFailureState`). All Engine calls go through the typed `EngineApiClient`.
- **UI components:** first-party `App*` components (no MudBlazor; ADR 0002), feature-sliced folders, component-scoped CSS, design tokens in `wwwroot/tuvima.tokens.css`.
- **Editing:** the universal editor (spec `universal-editor`). A single item, or several ticked rows, is edited in the pop-over editor opened from its own page (spec `universal-editor-v3`): `EditingModeContext` (permission and section state only; no page edit mode, bar or pencils), the window (Details, Artwork, Match, History), staged changes in `PendingEditList` (`EditSessionFlow` for one item or for ticked rows; both live in the one scoped `EditorHost`) and `ReviewChangesView` over `IReviewSource`, saved through the Engine's one `EditSessionService` action. Whether the files are updated is the library's `Save changes into the files` setting (`FileWriteSettingResolver`), shown read-only in Review changes, with a per-save override only when the library allows it. Needs Review (Fix), Recently Added, library lists, a library's Identify, a song's Edit and the player's lyrics button reach the same editor through `ListEditLauncher`: it reads the Engine's own per-item Edit answer, binds the list and opens the pop-over over it (`RowEditEntry` ticks a row and opens the bulk panel); the list subscribes to `EditorHost.Closed` to refresh. Lists that tick rows draw `BulkListEntry` and `BulkSelectionBar`, which share the host's one `BulkEditSelection`. The Chronicle explorer edits the Universe and its characters, places and organisations in the same editor (`FictionalEntityEditSubject`); the old modal `MediaEditorLauncherService` is gone. Item editing works on desktop, tablet and phone through `EditorDeviceRule.CanEditItems` (a TV or an unknown device is refused); Settings configuration and the Vault tools stay desktop-only through `EditorDeviceRule.CanEdit`. Since editor v7 the header is the same on every tab, artwork applies at once through the same edit-session permission check as Save (no Undo; `ArtworkCanonicalSync` keeps the cover the pages read in step), and Save shows no box: the item shows its normal Updating state.
- **Helper tools:** one catalogue, `IToolRequirementsService` (`Api/Services/Tools/`), checks FFmpeg, Tesseract, ExifTool, the image engine, the local AI engine and models at start-up, on **Check again** and when stale; it feeds setup, Settings → Tools and requirements (`/settings/tools`), the health checks and the start-up log, and notifies `IMediaToolStatusListener`s. Files that need a missing FFmpeg are held in `media_inspection_holds` and resumed by `PendingMediaInspectionResumer`. `ToolInstallerService` fetches pinned, SHA-256-checked builds from `config/tool_downloads.json` on request, and `ToolAutoInstaller` starts the download of a missing Required tool (FFmpeg), and of ExifTool (Optional, `auto_install`), by itself at first-run setup and Engine start-up (ADR 0010 amendment 2026-10-21). `IExifToolRunner` (`Api/Services/Tools/ExifTool/`) is the only code that starts ExifTool: one long-lived `-stay_open` process per batch of View-file writes.
- **Settings:** one menu tree (`SettingsNav.MenuGroups`, built by `SettingsMenuBuilder`; groups Personal, Server, Manage, Developer) and one page frame (`Components/Settings/Frame/SettingsPageFrame`). Server-administrator attention (Needs Review, missing tools, Local AI off) comes from one scoped `SettingsAttentionState` that feeds the banner, the menu shading and page notices; banner dismissals are remembered per profile (`profile_notice_dismissals`). Who may see other people's activity, taste and devices is decided in the Engine by `IPersonalScopeAuthorizer` and the device/session services, and viewing others is written to `authorization_audit_events`.
- **Personal activity:** `personal_activity` keeps its own snapshot of each watched, listened, read or My-list item (title, episode, year, a small cover in `personal_activity_artwork`), so history survives deleting the item; it is never pruned automatically and only a PIN-unlocked server administrator can delete it.
- **Subtitle text index:** `SubtitleIndexHostedService` (`Api/Services/`) runs `SubtitleIndexer` (`Providers/Services/`) in the background, off the ingestion path: stored `text_tracks` (any source) and embedded text streams become time-stamped lines (`SubtitleLineParser`), and `SubtitleNameMatcher` tags windows where Universe entities are named; storage is `SubtitleIndexRepository` (tables `subtitle_*`, `media_asset_chapters`; upgrade step 0024). Data only, no AI.
- **Configuration:** `config/*.json` loaded by `ConfigurationDirectoryLoader`; provider behaviour is JSON-driven in `config/providers/`; secrets in gitignored `config/secrets/`.
- **Guardrail tests:** ~50 `*GuardrailTests.cs` suites enforce architecture boundaries, data-store usage, route authorization, wire contracts, UI composition, CSS ownership and breakpoints.

### Build and run

See root `CLAUDE.md` → Commands. CI (`.github/workflows/ci.yml`) adds warnings-as-errors, a format check, coverage and a Release CSS check.
