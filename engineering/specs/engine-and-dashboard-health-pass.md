# Spec: Engine and Dashboard health pass

> **Status:** In progress · **Version:** 3 · **Last updated:** 2026-11-30 · **Related docs:** findings report "Architecture, UI components and stale code review" (https://claude.ai/artifact/JCxxtMXfi13U9WtGkCkdL1), "Engine service design review" (https://claude.ai/artifact/RsHQvC2qzcDvvm5mLpozfF), `engineering/architecture/overview.md`, `engineering/design/design-system.md`, `src/MediaEngine.Web/CLAUDE.md`, `.claude/rules/architecture-boundaries.md`, ADR 0014 (one scheduled list for every file write)

Locked by Shy on 2026-11-29, with the go-ahead to build all six waves as one run. Written from a read of main at save point `23b6bcd4`; nothing was run for the review, which is why wave 1 proves each finding with a failing test first.

**Version 2 (2026-11-29).** Shy answered the six open questions: 1A, 2B, 3B, 4A, 5A, 6A, and added: "for the larger and deeper effort, make sure to do checks and validations before finishing." Compared with version 1: all waves are now in one run; the Engine reorganising goes the deeper way (services move out of the shell module into the Application module), which adds a wave; every Engine action with no caller is removed, including those under the public app address; and a set of validation gates now decides when the work counts as finished. The plan grew from 21 packets in 5 waves to 30 packets in 6 waves.

**Version 3 (2026-11-30).** Shy approved three small additions from the Engine service design review (answer 1A): named homes for the loose service files and the new read blueprints, an automatic check on links between areas, and a measurement of the write queue. They are in section 10 (decisions D16 to D18; additions WP18a, WP21a, WP22a and WP28a). Nothing in versions 1 and 2 changes meaning: no packet is removed or reordered, waves 1 to 3 are untouched, and D9 (moves change nothing) still holds.

## 1. Goal

Library's Engine keeps its work safe across restarts and has a strong net of automatic checks, but three things have slipped: a few kinds of background work can get stuck or go unannounced until the app is restarted, about half of the Engine's code has piled up in one module, and a noticeable amount of code, five data tables and around forty Engine actions are no longer used by anything. The Dashboard's shared parts are disciplined, but the set has grown to 134, about a quarter of it left over from the old component library or duplicating another part, and most of it is not written down.

This pass fixes the stuck-work problems, removes what is unused, brings the shared parts down to a documented set, and reorganises the Engine so the shell module only receives requests and wires things together while the logic lives in its own module. Automatic "ratchet" checks stop the numbers growing back. Nobody using Library should see a screen change, except that stuck work now recovers by itself and three old-style screens are rebuilt from current parts.

Business goals served: **Reliability** (waves 1 and 4), **Maintenance** (waves 2 to 6), **Performance** (WP4, WP21), **Extensibility** (wave 5: logic that can be tested and reused without starting the whole Engine), **Privacy and security** (WP9 removes Engine actions nobody uses, which shrinks what can be attacked).

## 2. Scope

**In scope**

- Engine background work that can stall or go unannounced (five reliability fixes).
- Engine code, data tables, live messages, settings and tools that nothing uses.
- Every Engine action having a named caller, and removal of every action with none.
- The Dashboard's shared `App*` parts: a written catalog, removal of leftovers, merged near-copies, removed ignored options.
- Reorganising the Engine: one worker loop and retry rule, query text in the data store module, thinner connection points, smaller pipeline parts, and the shell module's services moved into the Application module.
- Validation gates and a final verification run before the work counts as finished.
- Updating the architecture overview and rules so they match the code.

**Out of scope**

- Any change to what a screen shows or does, beyond the three rebuilt screens looking the same on current parts.
- The Dashboard's playback controller (4,084 lines), its Engine client (849 routines used from 360 files) and its page coordinator (1,834 lines). Splitting them is its own spec with its own visual checks.
- The Dashboard reading Engine-internal blueprints directly (201 files). Noted in section 9.
- The global style sheet (`app.css`, 6,556 lines). Look v3 owns shared styling.
- The developer-only support code (16,938 lines, already left out of release builds). It stays in the shell.
- The phone and TV apps' own code, the public docs site platform and the Wikidata library.
- New features of any kind.

## 3. Decisions made

**Shy's decisions (2026-11-29)**

- **D1. All waves, one run (Q1 A).** The waves run in order, one after another, as one handoff run end to end.
- **D2. The deeper reorganising (Q2 B).** The shell module's services move into the Application module. The shell keeps only what is bound to receiving requests and live connections.
- **D3. Remove every Engine action with no caller (Q3 B).** This includes actions under the public app address (`/api/v1`) that no first-party app, plugin, cast receiver or tool calls. An outside app that needs one later asks for it back.
- **D4. Remove live messages with no listener or no sender (Q4 A).**
- **D5. One escape-hatch button (Q5 A).** The two bare buttons become one, and any look used three or more times becomes a named style.
- **D6. Rebuild the three old-style screens on current parts (Q6 A).**
- **D7. Checks and validations before finishing.** The larger and deeper effort (waves 4 and 5) is not finished until every validation gate in section 6 has passed and the final verification run (WP30) is reported. Passing tests alone is not "finished".

**Working rules for the build**

- **D8. Prove before fixing.** Every wave 1 packet starts by writing a test that fails on today's code. Four of the reliability findings were read in the code and not reproduced, so the test is the proof. If the test cannot be made to fail, the packet stops and reports.
- **D9. Moves change nothing.** Wave 4 and 5 packets move and split code. They do not change behavior, names on the wire, addresses, permissions, data structure or settings. A move change contains moves only; any edit to what the code does is a separate change.
- **D10. Ratchets, not targets.** Each reorganising packet adds an automatic check that records today's number and fails if it gets worse.
- **D11. Pre-release rules apply.** No compatibility layers, no forwarding names left behind after a move, no keeping of unused tables "in case" (CLAUDE.md Never 6).
- **D12. Fix the code, not the guardrail.** A guardrail is edited only to follow a file that moved or to drop a thing this spec deliberately removed. Every such edit is listed in the proposed change.
- **D13. Nothing on a removal list is deleted without a second check.** The appendix lists came from a word search. Each packet re-checks its own items (framework callers, plugins, addresses built at run time) and reports anything it kept and why.
- **D14. What the Application module may lean on (planner's technical choice, recorded in the new decision record).** Today it leans only on Domain and Contracts. After this pass it may also lean on the data store, providers, ingestion, intelligence, processors, AI, identity and plugin modules, because 223 of the 794 service files use the data store module directly and wrapping each in a new interface would add cost with no benefit to anyone using Library. It may never lean on web hosting. A guardrail enforces that.
- **D15. One area moves at a time.** While a move packet for an area is open, no other build thread changes that area. The coordinator sequences other builds around it. Each move packet lands as one or more small proposed changes, each a pure move that can be undone by itself.

## 4. UI behaviour

No screen gains or loses a feature. The observable differences are:

| # | Where | Today | After |
|---|---|---|---|
| U1 | Any background task shown on Activity (preview frames, bookmark frames, subtitles refresh, document reading, folder tidy, people enrichment) | If the worker dies mid-task, the task stays "working" until the Engine is restarted | The task is picked up again within a few minutes without a restart |
| U2 | A video or audio conversion in progress when the Engine restarts | Read as staying "running" forever; playback that needs it waits | The conversion restarts, or is marked failed with the normal retry |
| U3 | An item open on a second device or tab while someone saves a manual edit | Read as not refreshing reliably; outside apps and plugins are never told | The open page refreshes; webhooks and plugins receive the "metadata changed" notice |
| U4 | Ingestion with several Dashboard screens or apps connected | Each progress message waits for every connected screen in turn before the work continues | Work continues at once; screens still receive every message in order |
| U5 | Chronicle explorer, Provider tester, Enrichment tester | Built from old-style layout parts | Built from current parts; same content, same places, checked side by side (L3) |
| U6 | Buttons that used the bare escape hatch | 236 buttons, 145 hand-made looks | Same looks; one escape hatch, and looks used three or more times become named styles |
| U7 | Design proof page | Shows part of the shared set | Shows every shared part, each with a one-line "use this when" |

Everything else must look and behave exactly as before. Any visible difference outside this table is a defect.

## 5. Data / model changes

- **Dropped tables (WP6, WP10):** `alignment_jobs`, `audio_fingerprints`, `pending_person_signals`, `resolver_cache`, and `deferred_enrichment_queue`. None has a writer in use today. Dropped by new numbered upgrade steps in `src/MediaEngine.Storage/Schema/Upgrades/`; released steps are not edited. Builder to confirm whether dropping empty tables needs a storage epoch change (expected: no, because no kept data changes shape).
- **Backup list:** the dropped tables leave `BackupTableClassification`. The public Backup and restore page lists every backup-classified table and is checked by `PublicDocsDriftTests`, so the `tuvima-docs` change lands first.
- **Conversion jobs (WP2):** the job row gains what it needs to tell "still being worked on" from "abandoned" (an owner and a lease time, or reuse of the media-operations pattern); a new numbered upgrade step.
- **Wire shapes:** WP3 makes manual edits use the same "metadata changed" message shape as automatic ones; Contracts tests and fixtures are updated in the same change (`tools/Update-ContractFixtures.ps1`). WP7 removes wire types nothing sends or reads. Waves 4 and 5 change no wire shape.
- **Engine actions (WP9):** removed actions leave `reference/api-endpoints.md` in `tuvima-docs` in a companion change. Public app address actions that are removed are named in that change so the public reference stays honest.
- **Stored names (WP16, wave 5):** moving a blueprint changes its module name. Anything that writes a blueprint or module name into the data store, a settings file, a log filter or a plugin contract is found first and given a fixed text name, so no stored value changes when code moves.
- **Projects:** `MediaEngine.Application` gains references to the modules in D14. A new test project `tests/MediaEngine.Application.Tests` is added (one test project per source project).
- **Settings:** none added. WP8 removes one unused cache rule from start-up.
- **Tools and libraries:** two declared but unused libraries are removed (`Xabe.FFmpeg`, `LLamaSharp.Backend.Vulkan`). None is added.

## 6. Work packets

Waves run one after another. Within a wave, packets with no "depends on" link may run two at a time when they touch different files. This spec is one thread that chains its waves (`.claude/rules/end-to-end-runs.md`).

### Validation gates

These apply on top of each packet's own "done when". They are how D7 is met.

**Gate A, every proposed change in every wave**

1. CI-strength build is clean (0 errors, 0 warnings) and the affected test projects pass in the cloud session; the whole suite is green in CI.
2. Format check passes.
3. No test is skipped, disabled, weakened or deleted, except a test removed together with the unused code it covered in wave 2. The proposed change states the test count before and after.
4. Every guardrail edit is listed with its reason (D12).

**Gate B, every proposed change in waves 4 and 5 (added to Gate A)**

5. The five snapshots set up by WP16 are unchanged, or differ only in the one way that packet allows (stated in the packet): wire shapes, data structure, the Engine action list (verb, address, permission rule, rate limit), the app's ingredient list (what is registered, how long it lives, what implements it), and the background-service list in start order.
6. The start-up check that builds the whole ingredient list and constructs every service passes (`EngineCompositionValidationTests`, extended by WP16).
7. For a move: the diff shows files as moved, with changes limited to the module name line and the lines that import other modules. Any other changed line is listed and justified, or taken out into its own change.
8. An independent reviewer pass (the `reviewer` agent, fresh context) confirms items 5 to 7 by reading the diff, not the builder's summary.

**Gate C, end of every wave**

9. Reviewer pass against this spec; every must-fix is fixed before the next wave starts.
10. The removal ledger is up to date: each removed item, the second check that was done, and anything kept with the reason.
11. From wave 4 on: the cloud ingestion baseline on the generated sample library equals the one recorded by WP16.

**Gate D, before the spec may be called finished (WP30)**

12. The Local checks in section 7 are run on SHY-DESKTOP by a Claude session through Remote Control, on a fresh start with the real media folder, and compared with the baseline taken before wave 4.
13. A verification report lists every gate and every Local check with pass or fail, the evidence, and anything that could not be verified. A failed or unverified item keeps the spec at "In progress" and becomes a fix brief.

Status wording: "In progress" until Gate D passes; then "Built, awaiting your Local checks" only for checks that need a device the session cannot reach (TV, real phone); "Complete" when none remain.

### Wave 1: Reliability

### WP1 — Rescue stuck background tasks while the Engine is running

- **What it does:** Tasks in the shared media-operations list that were claimed by a worker which then died are only handed back at start-up. Add a periodic rescue (every few minutes) so they recover without a restart. Start with a test that claims a task, lets its lease lapse, and shows nothing picks it up today.
- **Files likely touched:** `src/MediaEngine.Api/Services/MediaOperationRecoveryHostedService.cs`, `src/MediaEngine.Storage/MediaOperationRepository.cs` (`ReclaimStuckAsync`, line 494), a developer-only hook under `src/MediaEngine.Api/DevSupport/` to abandon a claimed task (for L1), tests in `tests/MediaEngine.Api.Tests` and `tests/MediaEngine.Storage.Tests`.
- **Depends on:** nothing.
- **Size:** Standard
- **Done when:** the new test fails before and passes after; a task whose lease lapsed is reclaimed within one rescue interval while the Engine keeps running; a task still being worked on is never reclaimed; the interval is a named constant, not a new setting.

### WP2 — Conversions recover after a restart

- **What it does:** Claiming a conversion job marks it "running" with no owner or lease, and no start-up step was found that puts abandoned ones back. Give conversion jobs the same claim, lease and rescue behavior as other background tasks. Start with a test that claims a job, simulates a restart, and shows it is never offered again.
- **Files likely touched:** `src/MediaEngine.Storage/Playback/PlaybackStateRepository.cs` (`LeaseNextEncodeJobAsync`, lines 397 to 430), `src/MediaEngine.Api/Services/Playback/EncodeQueueService.cs`, a new numbered step in `src/MediaEngine.Storage/Schema/Upgrades/`, the schema snapshot, tests in `tests/MediaEngine.Storage.Tests` and `tests/MediaEngine.Api.Tests`.
- **Depends on:** nothing. Runs after WP1 only if it reuses WP1's rescue loop.
- **Size:** Standard
- **Done when:** the new test fails before and passes after (or the packet stops under D8 and reports the recovery step that was missed); a job abandoned by a restart is offered again or failed with the normal retry; a job being worked on is not offered twice; partial output from the abandoned attempt is cleaned up.

### WP3 — Manual edits are announced like automatic ones

- **What it does:** A manual save sends its own message type. The step that forwards changes to webhooks and plugins handles the automatic type only, so outside apps and plugins never hear about manual edits. The Dashboard also listens for the automatic type under the same message name while the manual type spells its fields differently, so it likely reads empty values. Use one message shape for both, and forward both.
- **Files likely touched:** `src/MediaEngine.Contracts/Realtime/EnrichmentEvents.cs`, `src/MediaEngine.Api/Services/Events/ApplicationEventProjectionPublisher.cs`, `src/MediaEngine.Api/Endpoints/ItemCanonicalEndpoints.cs` (lines 194, 912), `src/MediaEngine.Api/Endpoints/MetadataEndpoints.cs` (lines 182, 452), `src/MediaEngine.Web/Services/Integration/UIOrchestratorService.cs` (line 1515), Contracts tests and fixtures.
- **Depends on:** nothing.
- **Size:** Standard
- **Done when:** a test shows a manual save produces a webhook delivery and a plugin event; a Dashboard test shows the handler receives the item id and changed fields from a manual save; one message shape remains; wire fixtures are refreshed; native apps that listen for this message are checked and listed in the report.

### WP4 — Live updates stop holding up the work

- **What it does:** Sending a live update currently writes the lasting event record, records the activity run, then visits every connected screen one at a time, checking permission and sending, each with up to 10 seconds allowed, before the caller continues. Ingestion and saves therefore wait on the slowest screen. Hand the fan-out to a background sender with a bounded, ordered list per connection, check permission once per connection and topic rather than per message, and keep the lasting event record on the caller's path so nothing is lost.
- **Files likely touched:** `src/MediaEngine.Api/Services/SignalREventPublisher.cs` (lines 31 to 80), the audience and authorization helpers it uses, a new sender service registered in `src/MediaEngine.Api/DependencyInjection/`, tests in `tests/MediaEngine.Api.Tests`.
- **Depends on:** WP3 (same publisher path).
- **Size:** Complex
- **Done when:** a test with one deliberately slow connection shows the caller returns without waiting for it; messages to any one connection arrive in the order sent; a connection that loses permission stops receiving at the next message; when a connection's list is full the oldest progress messages are dropped and counted, never the lasting event record; publishing during shutdown neither hangs nor throws.

### WP5 — No silent switch-offs

- **What it does:** About 245 blueprints accept helpers as optional, and quietly do less when one is missing. The live-update sender is the sharpest case: with its permission checker missing it sends nothing at all, with no error. Make the helpers required for the live-update sender and the top pipeline parts, so a wiring mistake fails at start-up instead of silently in use, and add a ratchet so no new optional service helper appears.
- **Files likely touched:** `src/MediaEngine.Api/Services/SignalREventPublisher.cs`, `src/MediaEngine.Ingestion/IngestionEngine.cs` (constructor at line 177, 21 optional helpers), `RetailMatchWorker`, `WikidataBridgeWorker`, `RetailMatchWriter`, `AutoOrganizeService`, `LibraryReconciliationService`, their test set-ups, a new guardrail suite in `tests/MediaEngine.Api.Tests`.
- **Depends on:** WP4.
- **Size:** Standard
- **Done when:** the named blueprints have no optional service helpers; the Engine fails at start-up with a clear message if one is not registered; the new guardrail records today's count of optional service helpers and fails if it rises; all existing tests pass with explicit test doubles in place of "leave it empty".

### Wave 2: Stale Engine code

### WP6 — Remove services and tables nothing uses

- **What it does:** Ten services are registered at start-up but nothing ever asks for them, and four data tables have no writer in use. Remove the services, their registrations, their tests, and drop the tables. Remove two more parts that only tests use.
- **Files likely touched:** the items in appendix A1 and A2; their registrations in `src/MediaEngine.Api/DependencyInjection/`; `src/MediaEngine.Storage/Backup/BackupTableClassification.cs`; `src/MediaEngine.Storage/LibraryItemDeletionRepository.cs` and `src/MediaEngine.Api/Services/StorageMaintenanceService.cs` (which still clean these tables); a new numbered upgrade step; the schema snapshot; companion change in `tuvima-docs` (Backup and restore page, database schema reference).
- **Depends on:** nothing.
- **Size:** Standard
- **Done when:** each item is re-checked under D13 and either removed or reported as kept with the caller found; the four tables are gone from a fresh data store and from an upgraded one; backup, restore and item deletion tests pass; `PublicDocsDriftTests` passes against the updated docs.

### WP7 — Remove blueprints and routines nothing calls

- **What it does:** Delete the unused blueprints in appendix A3 and the routines in `appendix-a-uncalled-routines.tsv`, after the D13 re-check. Routines that only tests call (`appendix-b-routines-only-tests-call.tsv`) are reviewed: a routine kept alive only by its own test is removed with that test; a routine a test uses as set-up stays.
- **Files likely touched:** the files named in the two appendix lists (131 declaration sites with no caller; 232 that only tests call).
- **Depends on:** WP6 (removes several of the same files).
- **Size:** Mechanical
- **Done when:** every listed item is removed or reported as kept with the reason; the known framework-called items in appendix A4 are untouched; no test was deleted that covered behavior still in the app.

### WP8 — Messages, settings and tools nothing uses

- **What it does:** Remove the seven live messages nothing listens for, the two listeners nothing sends to, the message names never used, the notification id with no sender, the unused page-cache rule at start-up, the do-nothing "access changed" notifier, and the two unused libraries (D4).
- **Files likely touched:** the items in appendix A5; `src/MediaEngine.Api/Program.cs` (lines 128 and 652); `src/MediaEngine.Api/Security/RequestAuthorityServices.cs` (lines 71 to 80); `Directory.Packages.props` (lines 43 and 60); `AGENTS.md` (line 31); `src/MediaEngine.Web/Services/Integration/UIOrchestratorService.cs` (lines 1556, 1587).
- **Depends on:** WP3 (touches the same message list).
- **Size:** Mechanical
- **Done when:** each removed message is confirmed to have no listener in the Dashboard, the phone and TV apps, the plugin event list and the webhook event list; third-party notices and the tools rule no longer mention the removed libraries.

### WP9 — Every Engine action names its caller, and the rest go

- **What it does:** Of 1,115 Engine actions, 112 had no caller found by search and about 40 were confirmed by a second check (appendix A6). Build an inventory test that lists every action with who calls it: Dashboard, phone and TV apps, plugin, cast receiver, tool, or developer-only. Then remove every action with no caller, including those under the public app address (D3), and the services and data store routines that become unused once their action is gone.
- **Files likely touched:** a new inventory test and data file in `tests/MediaEngine.Api.Tests`; the connection-point files named in appendix A6 and `appendix-c-engine-action-candidates.tsv`; `tests/MediaEngine.Api.Tests/ClientApiV1GuardrailTests.cs` only if it names a removed address; companion change to `reference/api-endpoints.md` in `tuvima-docs`.
- **Depends on:** WP7.
- **Size:** Standard
- **Done when:** the inventory test fails when an action is added without a named caller; every candidate is removed or reported as kept with the caller found; sign-in, pairing and token actions the phone and TV apps use are untouched; the phone and TV apps' own test suites still pass; the plugin host description file (`docs/reference/plugin-host-v1.openapi.json`) and its test still agree; the public reference no longer lists removed actions.

### WP10 — Retire the deferred enrichment list

- **What it does:** The deferred enrichment list has a reader and a nightly sweep but nothing has added to it since an earlier redesign. Remove the list, its table and the reading half of the service, and keep the two things the service still does that matter: the nightly sweep and the retry of missing stills.
- **Files likely touched:** `src/MediaEngine.Providers/Services/DeferredEnrichmentService.cs` (489 lines), `src/MediaEngine.Storage/DeferredEnrichmentRepository.cs`, `src/MediaEngine.Domain/Contracts/IDeferredEnrichmentRepository.cs`, `src/MediaEngine.Domain/Models/DeferredEnrichmentRequest.cs`, the backup list, a numbered upgrade step, the public pipeline page in `tuvima-docs` if it describes the list.
- **Depends on:** WP6 (shares the upgrade step and backup list changes).
- **Size:** Standard
- **Done when:** the builder first confirms nothing adds to the list (including plugins and developer support); the sweep and stills retry still run on their schedule, shown by a test; the table is gone; the service is renamed for what it now does.

### Wave 3: Dashboard shared parts

### WP11 — A catalog of every shared part

- **What it does:** Only 38 of 134 shared parts are described anywhere. Add a catalog to the design system doc: one line per part saying what it is for and when to pick it over its neighbors, grouped by family (buttons, inputs, choices, notes and states, layout, lists and rows, dialogs and overlays, browser, timeline). Show every part on the design proof page. Add a guardrail that fails when a shared part is added without a catalog line.
- **Files likely touched:** `engineering/design/design-system.md`, `src/MediaEngine.Web/CLAUDE.md`, the design proof page (`src/MediaEngine.Web/Components/Pages/DesignSystemPreview.razor`), a new guardrail in `tests/MediaEngine.Web.Tests`.
- **Depends on:** nothing. Its catalog lines for parts retired by WP12 to WP15 are removed by those packets.
- **Size:** Standard
- **Done when:** every part in `src/MediaEngine.Web/Components/Shared` has a catalog line; the guardrail fails when one is missing or when a line names a part that no longer exists; the proof page shows each part in its main states.

### WP12 — Retire the old-library layout parts

- **What it does:** Sixteen parts are thin copies of the old component library's layout pieces (appendix B1). Most of their use sits in three screens. Rebuild those screens and the main layout on current parts, then delete the leftovers (D6).
- **Files likely touched:** `src/MediaEngine.Web/Components/Pages/ChronicleExplorer.razor`, `src/MediaEngine.Web/Components/Settings/ProviderTesterToolTab.razor`, `src/MediaEngine.Web/Components/Settings/EnrichmentTesterToolTab.razor`, `src/MediaEngine.Web/Components/Shared/MainLayout.razor`, the sixteen parts and their styles, the other call sites of `AppText` (123 uses in 21 files) and `AppPanel` (24 uses).
- **Depends on:** WP11.
- **Size:** Standard
- **Done when:** none of the sixteen parts exists; the three screens and the main layout match their before captures at 1024, 1280, 1440 and phone width (L3); Dashboard tests and the visual checks in `src/MediaEngine.Web/CLAUDE.md` pass; no raw page elements were introduced.

### WP13 — Remove options that do nothing

- **What it does:** About 25 options on shared parts are accepted and ignored, left from the old library (variant, margin, dense, elevation, rounded, color and similar), and are still set at about 111 places. Remove the options and every place that sets them. Give the five loosely typed "size" options a proper list of allowed sizes. Add a guardrail that fails when a shared part declares an option it never reads.
- **Files likely touched:** the parts in appendix B2 and their call sites across `src/MediaEngine.Web/Components`; a new guardrail in `tests/MediaEngine.Web.Tests`.
- **Depends on:** WP12 (so removed parts are not edited first).
- **Size:** Mechanical
- **Done when:** the guardrail produces the exact list first and it is empty at the end; no screen changes appearance (the options did nothing); the five size options accept only named sizes and every call site compiles.

### WP14 — Merge the near-copies

- **What it does:** Fold each duplicate into the part that already does the job (appendix B3): the bare button into the row button as the single escape hatch (D5), the number-only select into the select, the choice card into the choice tile, the quick filter toggle into the toggle chip, the search filter row into the filter row, the slider into the range slider, the page header into its one user, and rename the "collapsible row" that never collapses. Looks that the bare button carries three or more times become named styles.
- **Files likely touched:** `AppNativeButton` (236 uses), `AppRowButton`, `AppIntSelect`, `AppSelect`, `AppChoiceCard`, `AppChoiceTile`, `AppQuickFilterToggle`, `AppToggleChip`, `AppSearchFilterRow`, `AppFilterRow`, `AppSlider`, `AppRangeSlider`, `AppPageHeader`, `AppCollapsibleRow`, and their call sites.
- **Depends on:** WP13.
- **Size:** Standard
- **Done when:** each retired part is gone and its catalog line removed; every former call site looks the same at the four widths (L3); the escape hatch has one name; a look used three or more times is a named style and the count of distinct hand-made looks is recorded as a ratchet.

### WP15 — Parts that are never drawn or serve one screen

- **What it does:** Two feature parts are never drawn and exist only for a helper each (their helpers move to plain blueprints). Five shared parts serve a single screen and move beside it, and the step indicator shown only on the proof page is removed (appendix B4).
- **Files likely touched:** `src/MediaEngine.Web/Components/Settings/IngestionMediaCard.razor`, `src/MediaEngine.Web/Components/Settings/MediaToolsWaitingNotice.razor`, the parts in appendix B4 and their one caller each.
- **Depends on:** WP11.
- **Size:** Mechanical
- **Done when:** the two never-drawn parts are gone and their helpers still work from their new home; each moved part sits in its screen's folder; the shared folder holds only parts used from more than one feature or listed as primitives in the catalog.

### Wave 4: Engine reorganising in place (no behavior change)

### WP16 — Safety nets before any code moves

- **What it does:** Set up the comparisons Gate B relies on, and record the "before" for each. (a) A snapshot of the app's ingredient list: every registered service, how long it lives and what implements it. (b) A snapshot of every Engine action: verb, address, permission rule and rate limit, built on WP9's inventory. (c) A snapshot of the background services in start order. (d) Extend the existing start-up check so every registered service is actually constructed, not only the ones it asks for today. (e) A stored-names audit: find every place a blueprint or module name is written to the data store, a settings file, a log filter or a plugin contract, and give each a fixed text name. (f) Record the cloud ingestion baseline on the generated sample library and the timings of start-up and of the test suite. The existing wire and data structure snapshots are reused as they are.
- **Files likely touched:** new snapshot tests and fixtures in `tests/MediaEngine.Api.Tests`; `tests/MediaEngine.Api.Tests/EngineCompositionValidationTests.cs`; the places the audit finds (52 uses of a blueprint's own name were counted in the shell's services and the data store module; most are log lines and are harmless, each is classified); `tools/` for a script that refreshes the snapshots on purpose.
- **Depends on:** waves 1 to 3 (so the snapshots record the cleaned state).
- **Size:** Standard
- **Done when:** the three new snapshots exist and fail on an unplanned difference; the start-up check constructs every registered service; the audit report lists each stored name found and its fixed text name, or states none were found; the baseline and timings are saved where WP30 will read them.

### WP17 — One worker loop and one retry rule

- **What it does:** Eight background workers each hand-write the same loop over the shared task list (claim, work, renew, finish, wait), and file writes, webhooks and the plugin outbox each carry their own retry timing table. Provide one shared worker base and one retry policy, and move the workers onto them, the way the identity pipeline already does with its own base.
- **Files likely touched:** `ScrubPreviewOperationWorker`, `BookmarkFrameOperationWorker`, `TextTrackRefreshOperationWorker`, `DocumentTextReadOperationWorker`, `DocumentApplyRulesOperationWorker`, `DocumentOcrOperationWorker`, `FolderOrganiseJobWorker`, `PeopleEnrichmentHostedService`, `src/MediaEngine.Api/Services/FileWrites/FileWriteBackoff.cs`, `src/MediaEngine.Api/Services/Plugins/PluginOutboxWorker.cs`, the webhook delivery worker, a new base and policy.
- **Depends on:** WP1, WP2, WP16.
- **Size:** Complex
- **Done when:** the eight workers contain only their own work, not the loop; retry timings are identical to today's for each list, shown by tests written before the move; a guardrail fails when a new worker over the shared task list does not use the base. Allowed snapshot difference: the ingredient list gains the base's helpers.

### WP18 — Query text lives in the data store module

- **What it does:** 90 files in the Engine shell hold query text (about 2,340 lines, against 4,735 in the data store module). Move it into read blueprints in the data store module, group by group, starting with the largest (read services, details, display). Add a shrinking allow-list guardrail: the files allowed to hold query text are listed, and the list may only get shorter. It must reach zero for every area before that area moves in wave 5.
- **Files likely touched:** `src/MediaEngine.Api/Services/ReadServices/` (23 files), `Services/Details/Internals/` (20), `Services/Display/` (7), `Services/EditSession/` (5), `Services/View/` (4), `Services/Playback/` (4), others; new read blueprints in `src/MediaEngine.Storage/`; a new guardrail.
- **Depends on:** WP9, WP10, WP16.
- **Size:** Complex
- **Done when:** the allow-list is empty outside developer support; each moved query returns the same rows, shown by tests on a real temporary data store written before the move; no connection handling rule is broken (`IDatabaseConnection.Open()` stays start-up only); lands as one proposed change per group. Allowed snapshot difference: the ingredient list gains the new read blueprints.

### WP19 — Thin the largest connection points

- **What it does:** Five connection-point files hold between 2,000 and 3,300 lines each, with 550 private helper routines across the folder and 77 files reaching the data store directly. Move the logic of the five largest into services so the connection point only reads the request, calls one service and shapes the answer. Untangle the 44 service files that lean back on types declared inside connection-point files. Add a ratchet on file size and on direct data store use from connection points.
- **Files likely touched:** `src/MediaEngine.Api/Endpoints/MetadataEndpoints.cs` (3,279), `CollectionEndpoints.cs` (3,033), `ItemCanonicalEndpoints.cs` (2,442), `ViewEndpoints.cs` (2,117), `SettingsEndpoints.cs` (2,035); new services; the 44 service files; a new guardrail.
- **Depends on:** WP9, WP18.
- **Size:** Complex
- **Done when:** none of the five files exceeds 800 lines; no service file imports the connection-point module; the Engine action snapshot is unchanged; the ratchet records the new largest size and the count of connection points that touch the data store. Allowed snapshot difference: the ingredient list gains the new services.

### WP20 — Split the three largest pipeline parts

- **What it does:** The ingestion engine takes 55 helpers and spans 11 files and 6,025 lines; the retail matcher takes 38 and the Wikidata matcher 30. Split each into stage parts that own one step and take only what that step needs. Remove the ingestion "simulate" path if WP9 confirmed nothing calls it (902 lines).
- **Files likely touched:** `src/MediaEngine.Ingestion/IngestionEngine*.cs`, `src/MediaEngine.Providers/Workers/RetailMatchWorker*` and `Internals/`, `src/MediaEngine.Providers/Workers/WikidataBridgeWorker*` and `Internals/`, their registrations and tests; a new guardrail on constructor size.
- **Depends on:** WP5, WP9, WP16.
- **Size:** Complex
- **Done when:** no blueprint in the three takes more than 15 helpers; the ratchet records the largest constructor in the Engine and fails if it grows; the cloud ingestion baseline equals WP16's; each of the three lands as its own proposed change. Allowed snapshot difference: the ingredient list gains the stage parts.

### WP21 — Signals instead of fast timers

- **What it does:** Several workers wake on a short timer whether or not there is work: the outside-app event forwarder every 250 ms, file writes every 2 seconds, others every second. The forwarder also keeps its place in memory and starts from the newest event, so events recorded while the Engine was stopping are skipped. Wake workers on a signal when work arrives, keep a slow timer as a safety net, and store the forwarder's place so nothing is skipped.
- **Files likely touched:** `src/MediaEngine.Api/Services/Events/ApplicationEventDispatchWorker.cs` (line 17), `src/MediaEngine.Api/Services/FileWrites/FileWriteScheduler.cs`, the workers moved by WP17.
- **Depends on:** WP17.
- **Size:** Standard
- **Done when:** an idle Engine performs no data store reads from these workers between safety-net ticks, shown by a test; work added is picked up within one second; an event recorded just before a restart is forwarded after it. This packet changes behavior on purpose and is reviewed as such, not as a move.

### Wave 5: Move the logic into the Application module (no behavior change)

Facts the wave is planned on, as of `23b6bcd4`: the shell's services folder holds 794 files and 169,347 lines. 36 of those files use web hosting types. 223 use the data store module directly, 80 hold query text (gone after WP18), 44 lean on connection-point types (gone after WP19), 33 lean on the shell's security module. 539 test files import the shell's services by module name, and 51 test files name 105 service file paths as text. 53 engineering and rules documents name those paths.

**What stays in the shell:** connection points, live-connection hubs, request middleware, request-bound security, start-up wiring, developer support, and the web-bound service files (the 36, fewer after WP19), each behind an interface the Application module owns.

**Allowed snapshot difference for WP23 to WP28:** in the ingredient list and the background-service list, only the module part of a name changes. Nothing is added, removed, reordered or given a different lifetime.

### WP22 — Prepare the Application module

- **What it does:** Give the Application module the references in D14, create its test project, and add three guardrails: the Application module never uses web hosting; the shell's services folder may only shrink (a list of what is still there, which may only get shorter); the shell's security and request types are reached from the Application module only through interfaces it owns. Define those interfaces for the 33 files that lean on the shell's security module and for the web-bound files. Move one small area (activity, 4 files) end to end as the pattern, including its registration module and tests, and write the move recipe the next six packets follow.
- **Files likely touched:** `src/MediaEngine.Application/MediaEngine.Application.csproj`, new `tests/MediaEngine.Application.Tests/`, `MediaEngine.slnx`, CI test lanes, `src/MediaEngine.Api/Services/Activity/`, `src/MediaEngine.Api/DependencyInjection/`, `.claude/rules/architecture-boundaries.md` ("where new code goes" table), new guardrails.
- **Depends on:** WP16, WP18, WP19.
- **Size:** Complex
- **Done when:** the three guardrails exist and pass; the pilot area lives in the Application module with its tests in the new test project and Gate B passes for it; CI runs the new test project; the recipe is written into the spec's work notes; the rules table says new Engine services go in the Application module.

### WP23 — Move the read side

- **What it does:** Move the read services, display and details areas (141 files, about 45,900 lines today) into the Application module, following the recipe. Their tests that do not need a running Engine move to the Application test project.
- **Files likely touched:** `src/MediaEngine.Api/Services/ReadServices/`, `Services/Display/`, `Services/Details/`, their registration modules, tests and guardrail paths that name them.
- **Depends on:** WP22.
- **Size:** Complex
- **Done when:** the three folders are gone from the shell; Gate B passes for each proposed change; the shrinking list is shorter by these areas; one proposed change per area.

### WP24 — Move library, collections and files

- **What it does:** Move libraries, collections, local assets, View, Vault, extras, import, unmatched, faces and taste (180 files, about 39,100 lines) into the Application module.
- **Files likely touched:** the ten folders under `src/MediaEngine.Api/Services/`, their registration modules, tests and guardrail paths.
- **Depends on:** WP23.
- **Size:** Complex
- **Done when:** as WP23, for these areas. Access rules for private spaces and the Vault are unchanged, shown by the existing security suites passing without edits other than paths.

### WP25 — Move editing and matching

- **What it does:** Move the edit session, matching, batch edit, review, canonical, metadata, approvals and artwork areas (98 files, about 17,900 lines).
- **Files likely touched:** the eight folders, their registration modules, tests and guardrail paths.
- **Depends on:** WP24.
- **Size:** Complex
- **Done when:** as WP23, for these areas. The editor's save, Review changes, rematch and delete paths pass their existing tests unchanged.

### WP26 — Move playback and reading

- **What it does:** Move playback and reading (69 files, about 14,600 lines). Eight playback files use web hosting types; those stay in the shell behind interfaces or have the web-bound part split off.
- **Files likely touched:** `src/MediaEngine.Api/Services/Playback/`, `Services/Reading/`, their registration modules, tests and guardrail paths.
- **Depends on:** WP25.
- **Size:** Complex
- **Done when:** as WP23, for these areas. Streaming, conversion, resume and cast paths pass their existing tests unchanged.

### WP27 — Move plugins

- **What it does:** Move the plugin host services (99 files, about 17,500 lines). The plugin kit's public surface and the plugin host description file must not change.
- **Files likely touched:** `src/MediaEngine.Api/Services/Plugins/`, its registration modules, tests and guardrail paths.
- **Depends on:** WP26.
- **Size:** Complex
- **Done when:** as WP23, for this area. The plugin kit's public surface is identical before and after, shown by a fingerprint test; the bundled plugins load and run their tests; the plugin host description file test passes unchanged.

### WP28 — Move the platform services

- **What it does:** Move what remains (207 files, about 34,400 lines): the services at the folder's top level, tools, networking, backups, settings, notifications, file writes, Engine logs, local AI, events, webhooks, scheduled tasks and health checks. The live-update sender and other web-bound files stay in the shell behind their interfaces.
- **Files likely touched:** the remaining folders under `src/MediaEngine.Api/Services/`, their registration modules, tests and guardrail paths.
- **Depends on:** WP27.
- **Size:** Complex
- **Done when:** as WP23, for these areas. The shell's services folder holds only web-bound files, each listed with its reason; the shrinking list is final and becomes a fixed allow-list. Backup and restore, and start-up recovery of a pending restore, pass their existing tests unchanged.

### Wave 6: Close out and verify

### WP29 — Thin the start-up files and update the architecture record

- **What it does:** The Engine's start-up file is 708 lines against a rule that it stays thin (about 130 lines of rate limiting and the security registrations sit inline although a security module exists). The Dashboard's is 861. Move both into focused modules. Update the architecture overview so its numbers and module map are true, add a decision record on where Engine logic lives and what the Application module may lean on (D2, D14), refresh the developer code tour and every engineering and rules document that names a moved path.
- **Files likely touched:** `src/MediaEngine.Api/Program.cs`, `src/MediaEngine.Api/DependencyInjection/TuvimaSecurityServiceCollectionExtensions.cs` and a new rate-limiting module, `src/MediaEngine.Web/Program.cs`, `engineering/architecture/overview.md`, a new ADR `0016` in `engineering/architecture/decisions/`, `AGENTS.md`, `CLAUDE.md` (code map and conventions), `.claude/rules/`, `engineering/README.md`, the architecture pages in `tuvima-docs`.
- **Depends on:** WP28.
- **Size:** Standard
- **Done when:** the Engine start-up file is under 250 lines and a ratchet holds it there; the request pipeline's order is unchanged, shown by the existing start-up and security tests and the Engine action snapshot; the overview's numbers match a count made in the same change; no engineering or rules document names a path that no longer exists (a link check proves it).

### WP30 — Final verification run and report

- **What it does:** Run Gate D. A Claude session on SHY-DESKTOP through Remote Control pulls main, runs the CI-strength build and the whole test suite on Windows, claims the Engine slot, and runs every Local check in section 7 on a fresh start, comparing ingestion against the baseline taken before wave 4. It writes the verification report.
- **Files likely touched:** `engineering/validation/batch.md`, a report under `engineering/validation/`, fix briefs for anything that fails.
- **Depends on:** WP29.
- **Size:** Standard
- **Done when:** the report lists every gate and Local check with pass or fail and its evidence; ingestion results match the baseline (same counts of Works, Editions, Series, Universes, people, matches and Needs Review items per media type; any difference explained by a change outside this spec or treated as a defect); start-up time and full ingestion time are no more than 10% slower than the baseline; every failure has a fix brief and the spec stays "In progress" until those pass.

## 7. Local checks

Run by a Claude session on SHY-DESKTOP through Remote Control (WP30), on a fresh start. Only L6's TV and real-phone parts need Shy.

- **L0 (baseline, before wave 4 starts).** One full ingestion of the real media folder on the main save point just before WP16, with results and timings saved. This is an ingestion run under the one-Engine rule.
- **L1 (WP1).** On a small test library, start a document-reading task and use the developer-only hook to abandon it mid-task. Confirm it is picked up again and finishes within a few minutes, with no restart.
- **L2 (WP2).** Start playback that needs a conversion, restart the Engine mid-conversion, and confirm playback of the same title works afterwards without clearing anything.
- **L3 (WP12, WP14).** Side-by-side before and after of the Chronicle explorer, the Provider tester, the Enrichment tester, the main layout, and a sample of rows and tiles that used the bare button, at 1024, 1280, 1440 and phone width.
- **L4 (WP3, WP4).** With an item open in two browser windows, save a manual edit in one and confirm the other refreshes. Then run ingestion with three Dashboard tabs connected and confirm progress keeps moving and no tab freezes.
- **L5 (waves 4 and 5).** One full ingestion of the real media folder after WP29, compared with L0. Then restart the Engine in the middle of a second ingestion and confirm it resumes and settles to the same result.
- **L6 (WP9, wave 5).** A pass through what people do: browse each library type, open a details page, play a film, an episode, a song and an audiobook, read a book and a comic, resume, edit an item and save through Review changes, rematch an item, create a collection, move an item to the Vault and back, make a backup and restore it, load a plugin and see its event arrive, send a test webhook. On the phone app, TV app and cast (Shy, or the emulators where they exist): sign in, browse, play, resume, download.
- **L7 (WP6, WP10).** Start the app on the existing data store after the upgrade steps and confirm it opens with nothing missing, then back up and restore.

## 8. Risks and open questions

**Risks**

- **Collisions with open builds.** Waves 4 and 5 move code that ingestion, editor and people builds also touch, and wave 5 changes the module name imported by 539 test files. Mitigation: D15 (one area at a time, small pure-move changes, coordinator sequences other builds), and moves use the code history's "move" so other work can follow a file to its new home.
- **A move that quietly changes behavior.** Mitigation: Gate B, especially the ingredient-list and action snapshots and the reviewer reading the diff.
- **A stored name changing when code moves.** Mitigation: the stored-names audit in WP16 before anything moves.
- **Removing something a search could not see.** Mitigation: D13, the inventory test in WP9, L6.
- **Removing a public app action someone outside already uses.** Accepted under D3; pre-release, no outside app is known. The removed list is published in the docs change.
- **A reliability finding that is not real.** Mitigation: D8.
- **Guardrails weakened along the way.** 141 suites exist and many name files by path. Mitigation: D12 and Gate A item 4.
- **Size of the effort.** Wave 5 alone moves about 169,000 lines. It uses a large share of the plan's usage limits and takes many proposed changes. Mitigation: it is last, each change stands alone, and stopping between areas leaves the app working.

**Open questions**

None. Q1 to Q6 were answered on 2026-11-29 (D1 to D6).

## 9. Gaps and drift

- `engineering/architecture/overview.md` says about 50 background services and about 50 guardrail suites; the code has 88 and 141. It says the start-up file is thin and connection points stay thin; neither holds today. WP19 and WP29 correct the code; WP29 corrects the document.
- `.claude/rules/architecture-boundaries.md` sends new Engine services to the shell. WP22 changes that line.
- `AGENTS.md` line 31 lists `Xabe.FFmpeg` as in use; no project references it. Its licence, as far as the reviewer recalls, is non-commercial, which would not fit AGPLv3; `Directory.Packages.props` describes it as MIT. Not checked against the licence text. Removing it (WP8) settles it.
- `src/MediaEngine.Web/CLAUDE.md` and the design system doc name 38 of the 134 shared parts.
- The Dashboard reads Engine-internal blueprints directly in 201 files. `src/MediaEngine.Contracts/` is meant to be the only shared surface. Not addressed here; worth its own spec.
- Several in-memory lists lose their contents on restart (notifications: 256 entries, oldest dropped; artwork renditions; metadata harvest: 500). The notifications one is user-visible. Not addressed here; noted for the notifications work.
- The Universe graph answer is kept in memory with no expiry and one clearing call. Whether edits elsewhere leave it stale was not tested. Suggested as a small bug issue rather than a packet.

## 10. Version 3 additions

Approved by Shy on 2026-11-30. Each addition attaches to a packet that had not started when it was approved. Sections 1 to 9 are unchanged.

**Decisions**

- **D16. No loose service files in the Application module.** Every service file that moves in wave 5 lands in a named area. The 74 files at the top level of the shell's services folder are not moved as one "platform" pile, and the read blueprints WP18 creates are filed under the same area names. Reason: after the move any area can still reach any other, so a named home is the only thing that says what a file belongs to. Naming it during the move costs nothing; naming it later means moving it twice. (Maintenance)
- **D17. Links between areas may only go down.** When an area moves, the number of its files that reach into each other area is recorded, and an automatic check fails if a number rises or a new pair of areas appears. Reason: this is the D10 ratchet for the one thing wave 5 does not measure. It removes no link and changes no behavior. (Maintenance)
- **D18. The write queue is measured before anyone changes it.** The data store records how long each save waited for its turn, how long it held the turn, and which caller it was. Reason: the review read two ways of writing and no priority between a person's save and background work, but measured nothing. A later spec decides on these numbers. This is measurement only: no save is reordered, delayed or refused. (Reliability, Performance)

**Additions to packets**

### WP18a — Read blueprints filed by area (adds to WP18)

- **What it does:** Each new read blueprint WP18 creates in the data store module goes into a folder named for the area it serves, using the same area names as the services (Details, Display, Playback and so on). Existing data store files are not moved; the module's 211 root files stay where they are.
- **Files likely touched:** new folders under `src/MediaEngine.Storage/` (to be confirmed by the builder), the files WP18 creates.
- **Depends on:** part of WP18.
- **Size:** Mechanical
- **Done when:** no read blueprint created by WP18 sits in the root of the data store module, and the WP18 work note lists the folders used.

### WP21a — Measure the write queue (new packet in wave 4)

- **What it does:** For every write that goes through the data store's write queue, record how long it waited, how long it held the queue and the caller's name (the queue already captures the name). Publish the two timings as measurements, and write a summary to the Engine log at a steady interval whenever writes happened: per caller, the count, the typical and longest wait, and the typical and longest hold. The order in which writes run does not change.
- **Files likely touched:** `src/MediaEngine.Storage/DatabaseConnection.cs` (`AcquireWriteLockAsync`, `ReleaseWriteLock`, `ExecuteWriteAsync`), a meter in `src/MediaEngine.Storage/` (the data store module cannot use the shell's `PerformanceMetrics`), a small summary writer (builder chooses whether it is a background service), tests in `tests/MediaEngine.Storage.Tests`, and WP30's report.
- **Depends on:** WP16. May run beside WP17, WP19 and WP20 (different files).
- **Size:** Standard
- **Done when:** a test shows that a write queued behind another records a wait at least as long as the first one's hold, under the right caller names; the summary appears in the Engine log after an ingestion of the generated sample library; WP30's verification report includes the table from the L5 run (the ten callers that held the queue longest in total, the longest single wait, and how many waits passed one second). Allowed snapshot difference: the ingredient list gains the summary writer, and the background-service list gains it if it is one. This packet is reviewed as an addition with no behavior change, not as a move.

### WP22a — Links between areas only go down (adds to WP22)

- **What it does:** A fourth guardrail beside WP22's three. For every area folder in the Application module it counts the files that import another area of the Application module, and stores the count for each ordered pair of areas in a baseline file. It fails when a count rises or a pair appears that is not in the baseline. A count that goes down updates the baseline in the same change. Areas still in the shell are not counted, so the baseline grows as WP22 to WP28 each move an area.
- **Files likely touched:** a new guardrail and its baseline in `tests/MediaEngine.Application.Tests/` (for example `AreaLinkRatchetTests.cs`, `area-links-baseline.json`); WP23 to WP28 each update the baseline for the areas they move.
- **Depends on:** WP22.
- **Size:** Standard
- **Done when:** the check fails on a trial change that adds one new import from one area to another; after WP28 the baseline lists every area; WP29's architecture overview quotes the final number of linked pairs. For comparison only, the review counted in the shell at save point `eb12486d`: 38 areas, 14 pairs that lean on each other in both directions, and the heaviest one-way links Details to Display (20 files), Details to read services (17), Details to Playback (17) and read services to Display (15). The builder's count at the time of each move is the baseline, not these.

### WP28a — Named homes for the loose service files (adds to WP28)

- **What it does:** The 74 files at the top level of `src/MediaEngine.Api/Services/` each move to a named area instead of a general pile. Where the area already moved in an earlier packet, the loose file joins it in WP28. The table below is a suggestion; the builder confirms each file by what it does and records the final home of all 74 in the work notes. Web-bound files (for example `LiveUpdateSender`) stay in the shell as WP28 already says.
- **Files likely touched:** the 74 files, their registration modules, tests and guardrail paths.
- **Depends on:** part of WP28.
- **Size:** Mechanical (inside WP28)
- **Done when:** no service file in the Application module sits outside a named area, and the work note lists each of the 74 with its home. Gate B for these files: the allowed difference is the module and area parts of the name, plus import lines a file needs because it no longer shares the old top-level module name with its callers. Nothing else changes.

| Suggested area | Loose files that belong there |
|---|---|
| Pipeline (new) | `PipelineStageHostedService`, `RetailMatchHostedService`, `WikidataBridgeHostedService`, `QuickHydrationHostedService`, `HydrationStartupSweepService`, `InitialSweepCommandService` and its interface, `IngestionQueueProgressService` and its interface, `LibraryReconciliationService`, `WorkReadinessService`, `EnrichmentPipelineExecutionGate`, `LeasedBatchRunner`, `ConfiguredIdentityBypassLibraries` and its interface, `RejectedFileCleanupService`, `RetagSweepWorker` |
| Enrichment (new) | `UniverseEnrichmentService`, `EnrichmentRefreshScheduleService`, `EnrichmentRefreshScheduleWorker`, `MusicBrainzEnrichmentHostedService`, `MusicAlbumManifestHostedService`, `PeopleEnrichmentHostedService`, `MissingUniverseSweepService`, `DescriptionIntelligenceRunner`, `SeriesAlignmentRunner`, `VibeBatchRunner`, `CollectionBackfillService`, `SubtitleIndexHostedService`, `TextTrackRefreshOperationWorker`, `TextTrackExportService`, `AiFeatureFingerprint`, `EpisodeFrameSource` |
| Artwork (exists) | `ArtworkAssetService`, `ArtworkWritebackService`, `ArtworkRenditionRepairStartupService` |
| Provider status (new) | `ProviderCredentialService`, `ProviderHealthMonitorService`, `ProviderStartupCheckService`, `ProviderActivityBroadcastService`, `IntegrationHealthService` |
| Upkeep (new) | `StorageMaintenanceService`, `StorageMaintenanceHostedService`, `MediaOperationRecoveryHostedService`, `FolderHealthService`, `SystemResourcesService`, `AssetExportService` |
| Library activity (new) | `ActivityRunRecorder`, `ActivityRunSweeper`, `ActivityPruningService`, `ActivityRetentionPruner` |
| Setup (new) | `SetupPreflightService`, `SetupSessionService`, `FirstRunSetupState`, `StartupReadinessService`, `StartupInitializationHostedServices`, `ContainerEnvironment` |
| Local AI (exists) | `AiConfigurationService`, `ModelAutoDownloadService`, `HardwareBenchmarkBackgroundService` |
| Backups (exists) | `DatabaseBackupService`, `BackupManifestWriter`, `ZipArchiveJson` |
| Import (exists) | `ImportUploadSweepHostedService` |
| Scheduled tasks (exists) | `CronScheduler` |
| Events (exists) | `SignalREventPublisher` |
| Notifications (exists) | `ProfileNoticeService`, `AccountNoticeService` |
| Security (exists) | `ApplicationAdministrationService`, `DataProtectionSecretStore` |
| Builder to place | `InteractiveRequestTracker`, `PerformanceMetrics`, `LibraryVersion`, and any file not named above |

**Local checks**

- **L5 gains one item.** The write-queue summary from the L5 ingestion run is saved with that run's results, so the later spec has a real-media number to start from.

**Risks**

- **Measurement cost.** Two time readings per write. If WP30's comparison shows ingestion slower than the 10% allowance and the cause is the measurement, the summary interval is lengthened; the timings stay.
- **A named home chosen badly.** A file placed in the wrong area costs one more move later. The link check (WP22a) makes a bad placement visible, because the file's links then cross an area line.

## Appendix: exact lists

Data files in `engineering/specs/engine-and-dashboard-health-pass-lists/`: `appendix-a-uncalled-routines.tsv`, `appendix-b-routines-only-tests-call.tsv`, `appendix-c-engine-action-candidates.tsv`, `appendix-d-shared-parts-usage.tsv`. They move with this spec when it is archived.

### A1. Services registered but never asked for (WP6)

| Service | Where | Lines |
|---|---|---|
| `LocalMatchService` / `ILocalMatchService` | `src/MediaEngine.Providers/Services` | 128 |
| `QidLabelResolver` / `IQidLabelResolver` | `src/MediaEngine.Providers/Services` | 59 |
| `IdentityDecisionService` | `src/MediaEngine.Intelligence/Services` | 266 |
| `ReviewQueueRouter` / `IReviewQueueRouter` | `src/MediaEngine.Api/Services` | 121 |
| `OrphanImageReferenceReadService` | `src/MediaEngine.Api/Services/ReadServices` | 74 |
| `AudioPreprocessor` | `src/MediaEngine.AI/Whisper` | 71 |
| `AlignmentJobRepository` | `src/MediaEngine.Storage` | 171 |
| `AudioFingerprintRepository` | `src/MediaEngine.Storage` | 80 |
| `PendingPersonSignalRepository` | `src/MediaEngine.Storage` | 192 |
| `ResolverCacheRepository` | `src/MediaEngine.Storage` | 99 |

Used only by tests: `MusicEditionReleaseEvidenceRepository`, `BoundedChannelExecutor<T>`.

Note on `LocalMatchService`: this is the "do I already own this?" check. The ingestion review of 2026-11-27 flagged it as unused and suggested a future spec might switch it on. No spec in `engineering/specs/` names it today. Before removal, confirm that is still true; if a Locked spec plans to use it, it stays and is reported.

### A2. Tables with no writer in use (WP6, WP10)

`alignment_jobs`, `audio_fingerprints`, `pending_person_signals`, `resolver_cache` (WP6); `deferred_enrichment_queue` (WP10).

### A3. Blueprints nothing refers to (WP7)

- Engine shell: `ReviewResolveRequest`, `ViewerAccessStages`, `AssetPaletteRow`, `MusicSystemViewGroupRow`, `SequencePlacementItems`, `UnavailableFaceEngine`, `SqliteBackupTarget`, `LegacyCollectionContractMapper`.
- Contracts: `AuthorizationAuditEntryResponse`, `BootstrapAdministratorRequest`, `CompletePasskeyElevationRequest`, `ElevateAdministratorRequest`, `AdministratorElevationResponse`, `ViewSharedTransferRequest`, `ReaderManifestDto`, `CreateAlignmentRequestDto`, `AiReadyEvent`.
- Domain: `CollectionResolutionNames`, `CollectionScopeNames`, `CollectionUniverseStatusNames`, `ReviewCategory`, `WorkIdentityMatchLevel`, `IPrivateResourceAuthorizationService`, `VaultSectionOnlineLookupOff`, `AssetClassification`, `HydrationStage`, `AlignmentSegment`, `ExtractedPersonSignal`, `ProviderCatalogueEntry`, `RetailMatchResult`, `ResolveCandidate`.
- Ingestion: `FolderHint`, `IngestionState`, `NullEventPublisher`.
- Intelligence: `IdNormalization`.
- Providers: `RelationshipDiscoveredEvent`, `UniverseGraphUpdatedEvent`, `ExternalLookupGuardJobs`, `PinnedMatchGuardJobs`, `Stage2PollMetrics`.
- Storage: `ParentRow`, `FixedSecretsRootKey`, `ViewKindSql`.

### A4. On the routine list but must stay (WP7)

`AccountPasskeyStore` members (called by the sign-in framework), `IntercomAuthFilter` members (called by the live-connection framework), and record declarations the search counted as routines (`ExtractedPersonSignal`, `AlignmentSegment` and the Contracts records, which are handled as blueprints in A3).

### A5. Messages and settings (WP8)

- Sent, nothing listens: `IngestionStarted`, `IngestionHashed`, `IngestionFailed`, `FictionalEntityEnriched`, `ProviderStatusChanged`, `ProviderRecoveryFlush`, `InitialSweepStarted`.
- Listened for, nothing sends: `HydrationStageCompleted`, `WatchFolderActive`.
- Names never used: `CapabilityStateChanged`, `WritebackConfigChanged`. Notification id with no sender: `IngestionCompleted`.
- Unused start-up rule: the "display-read" page-cache rule (no action opts in, nothing clears it).
- Does nothing: `IAuthorizationInvalidationService`.
- Libraries declared, referenced by no project: `Xabe.FFmpeg`, `LLamaSharp.Backend.Vulkan`.

### A6. Engine actions with no caller found by two checks (WP9)

Checked against the Dashboard, the phone and TV apps, the tools folder and the plugin kit. Each is re-checked before removal.

| Action | File |
|---|---|
| `GET /metadata/wikidata-test` | `MetadataEndpoints.cs:1584` |
| `GET, POST detect, PUT, DELETE /playback/{assetId}/segments…` (4) | `PlaybackSegmentEndpoints.cs:17–72` |
| `GET /system/watcher-status` | `SystemEndpoints.cs:112` |
| `POST /maintenance/sweep-orphan-assets` | `SystemEndpoints.cs:129` |
| `GET /timeline/{entityId}`, `…/pipeline`, `…/event/{eventId}/changes` (3) | `TimelineEndpoints.cs:29–59` |
| `GET, PUT /settings/ui/global` (2) | `UISettingsEndpoints.cs:60, 73` |
| `GET, PUT /settings/ui/device/{deviceClass}` (2) | `UISettingsEndpoints.cs:90, 116` |
| `PUT /view/items/{id}/captured-at` | `ViewEndpoints.cs:707` |
| `PUT /view/galleries/{id}/items/{itemId}/position` | `ViewEndpoints.cs:1576` |
| `POST /settings/tools/{id}/run-installer` | `ToolRequirementsEndpoints.cs:95` |
| `GET …/metadata/{entityId}/canon-discrepancies` | `CanonEndpoints.cs:21` |
| `GET, PUT or POST, DELETE /admin/provider-configs/…` (3) | `AdminEndpoints.cs:14–17` |
| `POST /settings/libraries/{libraryId}/reorganization/plan`, `…/execute` (2) | `LibraryReorganizationEndpoints.cs:16, 40` |
| `GET /plugins/people-actions` | `PluginEndpoints.cs:236` |
| `GET /collections/{collectionId}/series-manifest` | `CollectionEndpoints.cs:108` |
| `GET /collections/resolve/by-name` | `CollectionEndpoints.cs:2021` |
| `GET /collections/by-location/{location}` | `CollectionEndpoints.cs:2069` |
| `GET /assets/{assetId}/renditions` | `MetadataEndpoints.AssetRenditions.cs:14` |
| `GET /library/unmatched/counts` | `UnmatchedEndpoints.cs:26` |
| The ingestion "simulate" action | `IngestionEndpoints.cs:213` |
| `GET /entity-editor/universes/{qid}/relationships`, `…/entities/{id}/relationships`, `…/entities/{id}/appearances` (3) | `SharedEntityEditorEndpoints.cs:44, 55, 56` (the Dashboard builds these addresses in pieces, so check with care) |

Public app address candidates, removed under D3 if the second check confirms no caller: `GET /api/v1/analytics/playback`, `GET /api/v1/playback/sessions`, `GET /api/v1/playback/history`, and any other `/api/v1` row in the data file that the inventory finds no caller for. Several `/api/v1` rows in the data file do have callers in the phone and TV apps (devices, downloads, progress, shelves, player queue) and stay.

Known false alarms in the 112-row data file: the other `/entity-editor/*` rows, `grid-preferences`, `imports/uploads`, the TVDB preview image address (handed out by the Engine itself), `/plugin-services/*` (called by plugins), `/debug/lookup` (developer-only), `/cast/v1/*` (called by the cast receiver).

### B1. Old-library layout parts (WP12)

`AppStack` (15 uses), `AppGrid` (7), `AppItem` (15), `AppContainer` (3), `AppSpacer` (2), `AppDivider` (2), `AppList` (3), `AppListItem` (3), `AppLayout` (1), `AppMainContent` (1), `AppAppBar` (1), `AppDrawer` (3), `AppDrawerHeader` (1), `AppThemeProvider` (4), `AppText` (123, in 21 files), `AppPanel` (24).

### B2. Options accepted and ignored (WP13)

Names: Variant, Margin, Dense, Elevation, Rounded, Color, SliderColor, ApplyEffectsToContainer, KeepPanelsAlive, Underline, Arrow, Fixed, ChartType, RowKind, Label, Title. Most-set: `AppSelect` Variant (32 places), `AppTextField` Variant (18), `AppSelect` Dense (11), `AppCheckbox` Dense (8), `AppSwitchRow` Color (6). About 25 options and 111 places in total; WP13's guardrail produces the exact list before anything is removed.

Loosely typed size options: `AppButton`, `AppIconButton`, `AppChip`, `AppCopyButton`, `AppAvatar`.

### B3. Near-copies (WP14)

| Retire | Into | Uses today |
|---|---|---|
| `AppNativeButton` | `AppRowButton` (the one escape hatch) | 236 and 32 |
| `AppIntSelect` | `AppSelect` | 2 |
| `AppChoiceCard` | `AppChoiceTile` | 1 |
| `AppQuickFilterToggle` | `AppToggleChip` | 2 screens |
| `AppSearchFilterRow` | `AppFilterRow` | 2 |
| `AppSlider` | `AppRangeSlider` | 3 |
| `AppPageHeader` | its one user | 1 |
| `AppCollapsibleRow` | renamed (it never collapses) | 3 |

Families looked at and left alone because each member has a distinct job: dialog frame and dialog shell, text field and bare input, select and bare select, page state and its empty, error and loading parts, the four note parts.

### B4. Never drawn, or one screen only (WP15)

- Never drawn (feature parts, outside the shared set): `IngestionMediaCard` (keep `DisplayTitleFor` and `MediaIcon` as plain helpers), `MediaToolsWaitingNotice` (keep its constant).
- Shared but used by one screen, move beside it: `AppChart`, `AppLetterStrip`, `AppStateCard`, `AppMetricCard`, `AppTickMenu`.
- Shown only on the proof page, remove: `AppStepIndicator`.
- Used once directly but opened through a service elsewhere, stay shared: `AppConfirmDialog`, `AppMessageBox`. Browser rows (`AppBrowserItemRow`, `AppBrowserRowDetail`) stay with the browser family.

### C1. The shell's services folder by area, as of `23b6bcd4` (wave 5)

| Packet | Areas | Files | Lines | Files using web hosting types |
|---|---|---|---|---|
| WP23 | ReadServices, Display, Details | 141 | 45,897 | 4 |
| WP24 | Libraries, Collections, LocalAssets, View, Vault, Extras, Import, Unmatched, Faces, Taste | 180 | 39,077 | 2 |
| WP25 | EditSession, Matching, BatchEdit, Review, Canonical, Metadata, Approvals, Artwork | 98 | 17,888 | 11 |
| WP26 | Playback, Reading | 69 | 14,583 | 10 |
| WP27 | Plugins | 99 | 17,512 | 0 |
| WP28 | Top-level services, Tools, Networking, Backups, Settings, Notifications, FileWrites, EngineLogs, LocalAi, Activity (pilot in WP22), Events, Webhooks, ScheduledTasks, HealthChecks, Security | 207 | 34,390 | 9 |
| Total | | 794 | 169,347 | 36 |

Sizes will differ by the time wave 5 starts: WP18 takes query text out, WP19 brings connection-point logic in, and wave 2 removes unused code.

## Work notes (builders append; the Locked body above is not edited)

- **WP11 (2026-11-30):** the real count of shared parts is 159, not 134 (the 134 was counted without the Providers, Shell and Tools subfolders and the non-App parts). WP12 to WP15 targets are re-based on 159. The catalog adds two families to the spec's list: Icons and pictures, and Playback. `AppQuickFilterToggle` lives in `Components/Browse`, not Shared, so the catalog guardrail does not cover it; WP14 folds it into the toggle chip anyway. `MainLayout` is in `src/MediaEngine.Web/Shared/` and `AppPageHeader` in `Shared/Shell/`. 16 parts are only named (not drawn) on the proof page: the hosts, theme provider, folder picker and dialogs that need the Engine.
- **WP12 (2026-11-30):** AppDrawer kept; Chronicle entity panel and Users panel still open it; deleting it needs those panels to become Windows (visible change, needs Shy).
- **WP15 (2026-11-30):** also deleted `IngestionFacetIndicators` (outside the packet list): only the deleted `IngestionMediaCard` drew it, and a guardrail required deleting or allowlisting it. Each moved part had exactly one caller (checked twice, D13): AppChart (SequencePlacementPanel), AppLetterStrip (SongTable), AppStateCard (LocalAiSettingsTab), AppMetricCard (EncodeSettingsTab), AppTickMenu (PluginSettingsTab). `WaitingAvailability` is kept as B4 says, though only its own test uses it now. AppLetterStrip now uses AppNativeButton and its four style rules live in `wwwroot/app.css`.
- **WP13 (2026-11-30):** the new guardrail (`SharedPartOptionsGuardrailTests`) found 40 unread options set at 288 places, not the 25 and 111 in B2; 167 of the places are the old generic-type marker `T`. It scans `Components/Shared` (with Providers, Shell and Tools) and the five parts WP15 moved out (`AppChart`, `AppLetterStrip`, `AppStateCard`, `AppMetricCard`, `AppTickMenu`), has no allowlist, ignores comments and plain string text, and counts a pass-on to another part only when that part reads it. Removed, with set sites: `AppArtworkProgress.Label` 1; `AppAutocomplete` ChildContent, Dense, Margin, Underline, Variant 0; `AppAvatar.Title` 0; `AppCheckbox.Dense` 8; `AppChip.T` 31; `AppChart.ChartType` 1 (and the `AppChartType` list); `AppCollapsibleRow.RowKind` 4 (and `DetailPrimaryModule`'s private `RowKind`); `AppDrawer.Elevation` 1; `AppExpansionPanels.Elevation` 5; `AppIntSelect` Dense, Margin, Variant 2 each; `AppNumericField` Margin 2, T 9, Variant 2; `AppProgressBar.Rounded` 3; `AppSelect` Dense 11, Margin 3, T 72, Variant 32; `AppSwitchRow` Color 6, T 6; `AppTabs` ApplyEffectsToContainer 1, Color 0, Elevation 4, SliderColor 1; `AppTextField` Dense 0, Margin 4, T 49, Variant 18; `AppTooltip.Arrow` 0; `AppTypedSelect` Dense, Margin, Variant 2 each; `PlaybackSheetRow.Title` 0; `ServerFolderPicker.FolderName` 2. The unused `AppMargin` list went with them. Kept because the part reads them (D13): `KeepPanelsAlive` (read by `AppTabPanel`), `AppTabs` Rounded, `AppExpansionPanels` Dense, `AppChip` Variant and Color, `AppDrawer` Label and Variant; `Fixed` matches no option. The size option of `AppButton`, `AppIconButton`, `AppChip`, `AppCopyButton` and `AppAvatar` is now `AppControlSize` (Compact, Normal, Large) instead of an object that took enum names as text; 31 call sites moved from `AppSize` and nothing changes on screen. Two tests changed with the removals: the `ChartType` assertion in `UnifiedDetailComponentTests` was dropped, and `TheFolderNameFollowsTheNewFolderEvenWhenTheHostPassesAnOldName` (it only pinned the dead `FolderName`) was deleted; the loose size tests now cover the three named sizes. No existing guardrail or allowlist was edited.
- **WP14 (2026-11-30):** six of the eight folds done, each its own commit; two left unfolded because folding would change what the screen shows. **Done.** (1) `AppCollapsibleRow` renamed `AppSectionRow` (3 call sites plus the proof page; the classes `app-collapsible-row*` became `app-section-row*`). (2) `AppPageHeader` folded into `SidebarPageHeader`, its one user (the markup and rules now live there; the proof page entry and catalog line are gone; the sidebar's own header rules (`.sidebar-page-header` base and its 980px stacking rule, `h1`, `p`) never matched anything before, so they were dropped rather than switched on, and so was the unused Compact form). (3) `AppSearchFilterRow` folded into `AppFilterRow` (2 call sites plus the proof page): passing `SearchChanged` draws the search box first and Clear filters last, and the search state adds `app-filter-row--search`. (4) The bare button folded into the row button, **one name: `AppRowButton`**, with a `Bare` switch that drops the shared reset (D5). The 237 former bare buttons (the spec said 236) keep their own class as the whole look, so their DOM is unchanged; the 36 existing row buttons (the spec said 32) are untouched. `AppNativeButton` is gone. The reset was not made the default for the former bare buttons because a reset class on 237 differently styled buttons could change display, padding, cursor, the disabled fade or the focus ring, and a build cannot show that; dropping `Bare` button by button is an L3 follow-up. (5) `AppSlider` folded into `AppRangeSlider` (3 call sites plus the proof page): a Label, HelpText or ShowBounds makes it the labelled field with the same classes. (6) `AppIntSelect` replaced by `AppTypedSelect` with `TValue="int"` (the exact-same-look route, not `AppSelect`, which holds text and adds a field wrapper): the 2 Settings call sites (Home slides, Listening seconds) pass the classes AppIntSelect added (`app-control app-select app-control--compact` plus their own class, and popover class `app-select__popover`), so the DOM is identical; its proof page entry duplicated the existing typed select entry and was removed, with the catalog line. **Ratchets.** The native control ratchet keeps its ceiling of **276** and now counts `<AppNativeInput`, `<AppNativeSelect` and `<AppRowButton Bare` (237 + 39), so it did not go down. New: `DistinctHandMadeBareButtonLooksOnlyGoDown`, ceiling **184** distinct looks (a look is the Class text plus any inline style; the spec's 145 was counted another way), `TheBareButtonTagsAreAllRead` (keeps the scanner honest), and `ALookUsedThreeTimesIsANamedClassNotRepeatedInlineStyling`. **Named styles:** every look used three or more times is already one named class, so nothing new was needed: `view-selection-toolbar__action` (9, one component), `view-face-tile` (4), `psp__row` (4), `merge-folder__option` (3), `lact-group__toggle` (3), `playback-item-menu__row` (3), `song-selection-bar__action` (3), the class built by `ButtonClass` in the playback icon button family (4), and 10 buttons with no class at all. No look repeated three times is inline styling. **Left, needs a product decision from Shy: fold would change look.** `AppChoiceCard` into `AppChoiceTile` (1 call site, the collection editor's cards, plus the proof page): the card stacks its icon above left-aligned text with a 150 px minimum height and a corner badge; the tile centres the icon and text and has no badge. `AppQuickFilterToggle` into `AppToggleChip` (2 screens, 7 buttons: Media browse 3, Listen 4): the quick filter is a switch-style toggle with a sliding indicator, the chip is a pill with a tinted fill. **Guardrail and fixture edits (to follow moved or removed files, none weakened):** `AlignmentGuardrailTests` (two style sheet names follow), `FilterRowGuardrailTests` (the retired tag leaves its pattern), `scoped-css-reach-baseline.json` (the `app-search-filter-row__search` entry moves to `AppFilterRow.razor`, the `app-page-header__title` entry moves to `SidebarPageHeader.razor`, its `sidebar-page-header` entry went because that class is now on a plain element), `style-ownership-baseline.json` (the two `AppPageHeader.razor.css` entries removed; reason texts say AppRowButton), `responsive-breakpoint-allowlist.txt` (the 700px entry moves to `SidebarPageHeader.razor.css`), the `ListenContextSidebar`, `PlayerGuardrail`, `TooltipGuardrail`, `Wave5Accessibility`, `DashboardReliability`, `UnifiedDetail` and `ViewEditor` tests (the part name in their source reads). **L3:** Settings Home (Slides) and Listening (seconds) selects, the Settings page header (any Settings page, at phone width: the header's gap stays 12 px), the Settings Plugins and Integrations lists (search row), a book's reading settings (text size and line spacing sliders), a plugin number setting with bounds, the details-page rows of a movie, a TV show and an album, and a sample of bare buttons (profile picker, browse layout toggles, Listen rail, player menus, reader panels, Chronicle explorer, main layout) at 1024, 1280, 1440 and phone width.
- **Wave 3 ledger (Gate C, 2026-11-30):** WP12 deleted 15 parts (AppStack, AppGrid, AppItem, AppContainer, AppSpacer, AppDivider, AppList, AppListItem, AppLayout, AppMainContent, AppAppBar, AppDrawerHeader, AppThemeProvider, AppText, AppPanel), the enums AppTypo, AppAlignItems, AppJustify and AppAlign, and style rules for them; second check (D13) grepped src, tests, config, clients, docs and engineering/design. Scoped rules that never matched before the rebuild (Chronicle empty/panel/full-panel/controls/qid/title, FamilyTree gen-label, Users overline) were removed so nothing newly appears. WP15 deleted IngestionMediaCard, MediaToolsWaitingNotice, AppStepIndicator and IngestionFacetIndicators (second check: no part drew any of them; only tests did) and the strings Common_ToolsAndRequirements, IngestionFacetIndicators_EnrichmentStatus and MediaToolsWaitingNotice_SomeFilesAreWaitingFor from SharedStrings.resx.
- **Wave 3 test exception (Gate A item 3):** about 29 test cases were deleted because the code they covered is gone: IngestionMediaCardTests, IngestionWaitingForToolsTests, 5 card-render cases in ReadinessWaitingTextTests (now tested on the text helper), the AppPanel primitive and stale-allowlist tests, the FolderName test and the ChartType assertion. Nothing was weakened.
- **WP15 shared-folder condition (Gate C):** parts that still sit in Shared but are used by one screen (RecycleBinEntry, MediaViewerFaceBox, GroupHeroCovers, TuvimaArtworkStack, MediaRateControl, SidebarPageHeader, PlaybackContextRow, AppOfficialPill, AppTimelineSlot, AppDefinitionList) were not on appendix B4, which was counted against the old total; they are kept because moving them is outside the packet and each is listed in the catalog. A later cleanup may move them beside their screens.

- **WP16 (2026-11-30):** safety nets are in place. Two reports sit in `engineering/validation/baselines/`: `health-pass-WP16-stored-names-audit.md` and `health-pass-WP16-cloud-baseline.md`. The cloud baseline is a timing and health reference only; Gate C item 11 and WP30 compare against the desktop L0 baseline with the same ingestion baseline tool. It cannot cover Movies, TV or Comics (no provider keys in the cloud), and its 72 MB recording is not committed (public repository). Besides the three requested snapshots, WP16 added `engine-log-areas` and `engine-plugin-contract` snapshots (`tests/MediaEngine.Api.Tests/Fixtures/`), refreshed by `tools/Update-EngineSnapshots.ps1`.
- **WP21a (2026-11-30):** the write queue is measured; no write is reordered, delayed or refused. `DatabaseConnection.AcquireWriteLockAsync` times the wait and `ReleaseWriteLock` times the hold, then records both after the turn is handed on, under the caller name the queue already captured (`FileName.Member`). New in `src/MediaEngine.Storage/`: `WriteQueueMeasurements` (meter `Tuvima.Library.Storage`, histograms `tuvima.database.write.wait` and `tuvima.database.write.hold` in ms, tag `caller`; per-caller totals for the summary) and `WriteQueueSummaryWriter`. The writer is run by `WriteQueueSummaryService` (a background service in `src/MediaEngine.Api/Services/EngineLogs/`, because the data store module has no hosting reference), every 5 minutes and once more at shutdown, registered beside `LogFileRetentionService` in `AddTuvimaHostedServices`. It logs nothing in a window with no writes. "Typical" is the average. Log format, one Information entry under logger `MediaEngine.Storage.WriteQueue`: a header line `Write queue, last 5 min: <N> writes from <M> callers; longest wait <x> ms; waits over 1 s: <k>; longest hold <y> ms`, then one line per caller, longest total hold first: `<Caller>: <n> writes, wait avg <a> ms max <b> ms, hold avg <c> ms max <d> ms, total hold <e> ms`. The header and the per-caller total hold give the L5 table WP30 needs (ten longest total holds, longest single wait, waits over one second); the L5 run itself is not done here. Tests: 8 new in `tests/MediaEngine.Storage.Tests/WriteQueueMeasurementTests.cs` (a write queued behind another records a wait within 50 ms of the first one's hold or longer, under its own caller name; failed writes still record a hold; a write cancelled in the queue records nothing; the meter publishes both timings with the caller tag; the summary resets per window; the writer logs nothing when idle; exact log lines). Storage project 2282 passed; Api snapshot, guardrail, composition and lifecycle tests 212 passed. No test was removed or weakened; no guardrail edited. Snapshots refreshed (copied `.received` over `.approved`): `engine-ingredient-list` gains `Singleton Microsoft.Extensions.Hosting.IHostedService -> MediaEngine.Api.Services.EngineLogs.WriteQueueSummaryService` (1104 to 1105 registrations); `engine-background-services` gains `017  ...WriteQueueSummaryService` (89 to 90) and every later service moves down one number. The log-areas snapshot is unchanged because the service names its logger by text, not by type. The shutdown summary reads "since the last summary" instead of "last 5 min", and a failed summary is logged as a warning and never stops the host. **Local check (not done in the cloud):** the done-when item "the summary appears in the Engine log after an ingestion of the generated sample library" needs an Engine run, so it is a Local check, listed in `engineering/validation/batch.md`.
- **WP18 group 1 (2026-11-30):** the query text of `Services/ReadServices` now lives in Storage and the shells are thin. **Moved:** the 27 files of the folder's 57 that held query text (the packet counted 23) into 28 files in `src/MediaEngine.Storage/ReadServices/`; `CollectionAssetAllowList` was one of the 27 and moved whole with `git mv`, and `DataRecordReader` is the one extra file (a small shared row reader). **Allow-list:** 82 waiting plus 10 developer-support files (92) before, 55 plus 11 (66) after. The review found `DevSupport/MediaOperationDevEndpoints.cs` also holds query text (an `UPDATE` ... `SET` split over two lines that the first, line-by-line scan missed), so it is now a named developer-support exception and the permanent exceptions number 11, not 10. `QueryTextAllowListGuardrailTests` fails for an unlisted file holding query text, for a listed file that holds none, for any growth of the waiting list (ceiling 55, itself pinned to never rise above 55), and for any permanent exception outside `DevSupport`; a further test pins that `ReadServices` holds none. It now matches the whole file with comments removed, and its scanner is tested with made-up violators (keywords split over lines, comment-only text, ordinary words). **Folders (WP18a):** one area folder, `src/MediaEngine.Storage/ReadServices/`, namespace `MediaEngine.Storage.ReadServices`; the row types the shells used moved with their SQL as public types. Blueprints are either static classes taking the shell's own connection (the shell keeps its unit of work: the Library work feed, Library overview and Library curation reads, the music-album reads and the people search take the caller's connection so each request uses one connection, as before the move) or `XRepository(IDatabaseConnection)` instances created inside the shell, so no ingredient-list entry, shell constructor or test construction changed. Repository methods run Dapper synchronously (the Storage execution-model guardrail forbids the async Dapper calls) and the public ones that open their own connection return `Task.FromResult` so the shells still await them. `HierarchyAlignmentRepository` and `PersonEditorDataRepository` also hold write statements (`UPDATE`, `INSERT`) although they sit in the read-services folder; they were moved as they were and are left there on purpose (moving them changes paths that several guardrails read), to be placed in the Storage root when their group is reviewed. **Tests:** 7 new in `MediaEngine.Api.Tests` at first (5 guardrail, 2 characterization), then in review: a synthetic-violator test for the caller-scoped credit reader, a pinned ceiling test, scanner tests with made-up violators, and a direct before/after test of `PersonPreferredHeadshots` on a real temp SQLite store. The characterization tests (Journey order and display facts, owned-children order, match state and file size, preferred headshots) pass on the code as it was before the move (the Journey and owned-children ones were run on it) and after it. Full runs after the move: Api.Tests 8548 passed, 13 skipped; Storage.Tests 2283 passed; Performance.Tests 38 passed, 4 skipped; Web.Tests 10856 passed; after the review fixes Api.Tests 8670 passed, 13 skipped, Storage.Tests 2283 and Performance.Tests 38 passed (Web.Tests untouched). *Later (2026-12-01):* the PR review of group 3 found that these blueprints ignore a token that is already cancelled; every public method here that takes a token now checks it first (see the cancellation sweep in the group 3 note). The ingredient-list snapshot did not change (no `.approved.txt` refresh). **Guardrail and test edits, all to follow moved SQL (D12):** `ViewerAccessGuardrailTests` (reviewed-reader keys re-keyed to the repositories; the credit reader `PersonLinkReadRepository` is reviewed as "caller-scoped", which now has evidence: every file that names it must be reviewed as taking the viewer's catalogue, and the repository's name is a credit-read token so an unreviewed caller fails), `WorkReadinessGuardrailTests` in Storage.Tests (nine allow-list keys renamed to the repository names and the scan extended to `Storage/ReadServices`), `CreditReadGuardrailTests` and `PeopleReadGuardrailTests` in Performance.Tests (read the moved files; the credit slice now ends at the end of the one method it covers), and source-reading assertions in `ArtworkLibraryReadServiceTests`, `CollectionEndpointRouteTests`, `DetailComposerServiceTests`, `LibraryEndpointRouteTests`, `MetadataEndpointRouteTests`, `PersonAndWorkEndpointRouteTests`, `Phase5EditorEndpointRouteTests` and `ProfileEndpointRouteTests` (they now read the repository file, and follow renamed or now-synchronous methods). No assertion was loosened. **Found on the way:** Dapper binds anonymous-object parameters by name but not a PascalCase record, so the owned-children query passes an anonymous object with the original lower-case names. **Remaining groups, largest first (55 files):** Details 16, Services top level 10, Display 7, EditSession 5, Security 4, Playback 4, View 4, Matching 3, Reading 2.

- **WP17 (2026-11-30):** one worker base and one retry rule. **Counts:** the eight workers lost 383 lines and gained 233 (net -150) and the new base (`MediaOperationWorker`, 140 lines) and retry rule (`RetrySchedule`, 37 lines) hold what they shared; each worker now keeps only its own work (what to claim, how to treat each outcome) and its own numbers. File writes (`FileWriteBackoff`), webhooks (`ApplicationWebhookDispatcher.RetryDelay`), the plugin outbox (`PluginOutboxWorker.PauseAfter`) and the lyrics source-unreachable list in `TextTrackRefreshOperationWorker` all read their waits through `RetrySchedule`; every number is unchanged. Not moved onto the base (not workers over the shared task list): the webhook delivery worker, the plugin outbox worker and the identity pipeline stages (which keep `PipelineStageHostedService`). **Proof before the move:** 94 pin tests were written and run green on the unchanged code (commit before the move): 48 loop tests for the eight workers (claim owner text, kinds, batch size and claim length; renewals of the rest of a batch; each finish and retry wait; give-up counts), 4 long-wait tests (30 s after an error for the scrub and bookmark workers, 15 s idle for scrub, 10 s for the people worker), 25 retry-timing rows and 2 behaviour tests for the webhook and plugin lists (`RetryTimingPinTests`, `ApplicationWebhookDeliveryTests`, `PluginOutboxTests`); 28 more tests are the new guardrail (`MediaOperationWorkerGuardrailTests`: the eight derive from the base; no file outside the base and the data store claims from the shared task list; any `OperationClaim` built with a batch above one, written with named or positional arguments or target-typed, must keep its batch alive through the base's `WorkBatchAsync` or `ClaimAndWorkBatchAsync`, shown on synthetic violators and checked against the four real batch workers). The pin tests run unchanged after the move apart from the edits listed here. Api tests before 8,554, after 8,661 (107 added, none removed; 13 skipped as before). **Pin-test edits after the move (symbol changes only, no assertion weakened):** `QueueWorkerPinTests.cs` text-track retry assertions rewritten against `RetrySchedule` (`UnreachableRetry.Repeating(1..3)` and `After(3)` null instead of indexing `UnreachableRetryDelays`), the two people-worker constructor calls take the task list as their first argument, and `DocumentWorkerPinTests.cs` usings were reordered by the format check. **Guardrail edits (D12): one.** `LeasedBatchRunnerTests.EveryWorkerThatClaimsMoreThanOneTaskAtOnce_KeepsTheRestOfItsBatchAlive` read `TextTrackRefreshOperationWorker.cs` for the batch runner; the claim moved to the base, so it now reads `MediaOperationWorker.cs`. Its first half now finds nothing by construction; the rule is enforced again by the new guardrail's batch test, which reads every `OperationClaim` construction. **Test deletions:** none. **Snapshots:** the ingredient list, action, background-service start-order, log-area and plugin-contract snapshots are unchanged (no `.received` file; nothing new is registered, because the base and the retry rule are plain code, not services). One constructor change: `PeopleEnrichmentHostedService` now takes `IMediaOperationRepository` directly (it is a singleton; the worker used to ask a scope for the same one), so the dependency list of the people worker gains one entry. Stored names kept: lease owner texts (`<machine>:scrub-previews`, `:bookmark-frames`, `:text-tracks`, `:document-text`, `:document-rules`, `:document-ocr`, `:folder-jobs`, `PeopleEnrichmentHostedService`). **Open follow-up:** `PeopleEnrichmentHostedService` claims 3 tasks at once and does not keep the rest of its batch alive (existing behavior, kept unchanged by WP17 under D9). It is the one named exception in the batch guardrail (reason "existing behavior, kept unchanged by WP17; follow-up"); a test fails when the entry goes stale, so fixing the worker removes the exception. **Removal ledger:** `TextTrackRefreshOperationWorker.UnreachableRetryDelays` (replaced by `UnreachableRetry`), the eight hand-written loops, the scrub and bookmark workers' own give-up routines (now one `FailOrGiveUpAsync`), the people worker's unused scope per poll; nothing kept back. No bug found; every wait was kept as it was.

- **WP21 (2026-11-30):** workers wake on a signal when work arrives, with a slow safety timer behind it; the event forwarder keeps its place in the data store. **New:** `WorkSignal` in `src/MediaEngine.Storage/` (raise a kind of work, raise everything, `WakeAt(kind, time)` for a scheduled retry of that kind only, `Watch(kinds).WaitAsync(safetyTimer)`). A worker takes its watch before it looks, so work that arrives during the pass ends the next wait at once. Who announces: `MediaOperationRepository` (a task added: by its type; a retry set aside: wakes at its due time; requeued, resumed, interrupted or reclaimed: everyone), and a small `PostCommitWakes` note that `DatabaseConnection.ExecuteWriteAsync` publishes only after the write commits (never on a rolled-back write), used by the event insert and by a file move being asked for (`UpsertAsset` with `requestMove`), so events and moves recorded inside other repositories' writes announce too. A queued write or filing announces nothing (review: an ingestion queues several rows per file, which would have cost more reads than the old 2 s timer); it waits for the scheduled run. **Old timer to new safety timer:** event forwarder 250 ms to 30 s; file write scheduler 2 s to 10 s (it also wakes at the next scheduled run's time, at a failed move's retry time, on a move being asked for, and on Write now); text read, apply rules, text-track refresh, bookmark frame workers 2 s, 2 s, 1 s, 3 s to 30 s; scrub previews 15 s to 30 s; contributor lookup 10 s to 30 s; text recognition 5 s to 30 s (`IdleDelay` is now its safety timer); folder jobs 1 s to the time left until their 30 s reconcile. Unchanged: every wait a pass asks for on purpose (busy, tool missing, unavailable, 30 s scrub busy wait), every failure wait, every retry number and lease owner text. A pass with nothing to do returns `MediaOperationWorker.UntilWork`. **Stored place:** `storage_metadata` key `application_event_forwarded_sequence` (no new table or column, so no data structure or Backup and restore change: `storage_metadata` and `application_events` are both Transient); saved after a page is handed on at most every 5 s (`SaveEvery`) and once more at stop, so a busy list does not cost a write per event; a clean stop loses nothing, and a crash can hand on up to a few seconds of events a second time; the first ever start, or a stored place beyond the newest event (event list emptied), begins at the newest event as before. `IApplicationEventRepository` gained `GetForwardedSequenceAsync` and `SaveForwardedSequenceAsync`. **Constructors:** `MediaOperationWorker`, `ApplicationEventDispatchWorker`, `FileWriteScheduler` and `MediaOperationRepository` take a `WorkSignal` (required: an optional one was refused by `OptionalServiceHelperGuardrailTests`); `DatabaseConnection.Signals` is set at start-up in `Program.cs`. **Snapshots:** the ingredient list gains `Singleton MediaEngine.Storage.WorkSignal -> MediaEngine.Storage.WorkSignal` (1105 to 1106); the action, background-service, log-area and plugin-contract snapshots are unchanged (`.received` over `.approved` for the first only). **Tests:** Api 8,661 to 8,680 (19 added: event forwarder 8 (the two added in review: place saved at most every few seconds and at stop; wakes promptly on a recorded event with a 30 s timer; wakes on the safety timer with no signal; idle reads nothing between ticks; an event recorded while stopped is handed on after a restart, on a real temporary data store, and fails against the old behavior; first start; stale place), base worker 7 (`MediaOperationWorkerSignalTests`), file write scheduler 3, text-track worker 1), none removed, 13 skipped as before; Storage 19 added (`WorkSignalTests`: the signal, a retry wakes only its own kind, the announcers, commit-only announcing, a queued write does not wake the scheduler, the stored place), project 2,302 passed. **Pin tests rewritten on purpose** (they pinned the old idle timers; the claim, lease and retry assertions are untouched): the bookmark and scrub "looks again in N seconds" tests now assert `UntilWork`; text read, apply rules, text-track, folder-job and contributor-lookup loop tests, and the scrub idle-wait test, now assert that an idle loop does not look again until a task of its kind is announced and that a task of another kind does not wake it (`WorkerPin.AssertWaitsForWorkAsync`); the OCR default timing test asserts 30 s; the contributor retry test announces the retry coming due (the test edits the data store by hand). `FileWriteSchedulerTests` use a 2 s step where they used `TickInterval`, which is gone. **Guardrail edits (D12): none.** `VaultEventPublisherInventoryTests` failed once because a comment of mine named the event table; the comment was changed, not the list. **Not changed, for a later packet or Shy:** `PluginEventDispatcher` (its own `EventPollInterval`), the webhook delivery loop (5 s) and the other 1 to 5 s service timers were outside the packet; a part-way file move's retry time and reclaimed work are kept in the data store without an announcement, so they are looked at within the safety timer (10 s for files, 30 s for tasks); `ContributorEditionRepair` (developer tool) builds its own `WorkSignal`, so it announces to nobody. No bug found; no Local check needed.

- **WP20 part 1 (2026-12-01):** the ingestion engine is split; the two matchers (parts 2 and 3) are not started. **Pins first (D8):** five tests in `DurablePipelineTests.EnginePins.cs` pin what the engine does through its public surface (the order and wording of the steps announced for an ingested book, its log rows, activity lines and operation history, a file gone before its turn, a step that throws, and pause then resume of the watcher); they passed three times on the unsplit engine and pass unchanged after the split. **Counts:** the engine file went from 55 helpers and 11 files (5,869 lines) to 14 helpers and one file (`IngestionEngine.cs`, 372 lines) plus 34 files of parts in `src/MediaEngine.Ingestion/Pipeline/` (`Parts/` 24 files, `Stages/` 10 files); the seven steps are `SettleDetectStage`, `HashDedupeStage`, `ProcessStage`, `ScoreIdentifyStage`, `OrganizeStage`, `WriteBackStage`, `IdentityJobStage` (bundled as `IngestionStages`), with `CoverSelectionStep` and `AssetRegistrationStep` taken out of the score step. The largest constructor in the new parts is 14 (the engine, `FolderScanner`, `ExistingAssetRefresher`, `ExistingFileReorganizer`) and a test holds every non-static type in `Pipeline` to 15; the engine's steps run in the same order through the same `DelegateIngestionStage` list. A pure move: bodies were copied as written, only field accesses were re-pointed at the part that now owns them; shared state lives in `IngestionIntakeState`, `IngestionLifetime` and `IngestionVaultGuard`. **Ratchet:** `ConstructorSizeRatchetGuardrailTests` (Api tests) records the largest constructor in the Engine (37, the retail matcher), fails if any blueprint grows past it, holds the ingestion engine at its 14, every part of it at 15 or fewer, and holds the two matchers at their current 37 and 30 until parts 2 and 3 lower them. **Guardrail edits (D12, each only follows a moved file or member; no assertion weakened):** the tests that read engine source by file name now read the new files (`IngestionPipelineCharacterizationTests`, `IngestionEngineReliabilityGuardrailTests`, `IngestionLifecycleGuardrailTests`, `WritebackConfigStateTests`, `ImportFolderFilingTests`, `FileWriteQueueGuardrailTests`, `VaultLogLineFilterTests`; the three that scan "all engine files" now scan the whole `Pipeline` folder too, so coverage grew), four search strings changed from `private` to `internal` where a routine now crosses a part boundary (`PollWatchDirectoryAsync`, `FlushFswBufferAsync`, `HandleImportDuplicateAsync`, `RunOrganizeStageAsync`), the tests that reached into the engine with reflection reach the part that owns the routine now (`ScanFileRules`, `LockProbeRetries`, `WriteBackStage`, `IngestionFileMaintenance`, `IngestionLifetime`), and the count of places that take the scoring settings from the injected value is 3 where it was 4 (the removed dry run was the fourth), and `VaultEventPublisherInventoryTests` lists `IngestionOperations.cs` where it listed `IngestionEngine.cs` (the file that now publishes the events, same reason). `IngestionEngineFactory` builds the parts the way the Engine does and exposes them to the tests that drive one part. **Snapshots:** the ingredient list gained 31 lines (1,106 to 1,137 registrations: `ConcurrencyGuard`, `IngestionStages` and 29 parts), nothing else changed there; background-service, log-area, action and plugin snapshots are unchanged; refreshed by copying `.received` over `.approved`. **Tests:** Ingestion 790 to 794 (five pins added, the one dry-run test removed), Api 8,680 to 8,685 plus the per-part theory cases (the ratchet); no other test removed or weakened. **Found:** two parameters the old engine took but never used (the identity service and the media type advisor) are not taken by any part, and `ResolveArtworkOwnerEntityIdAsync` was unused and moved with the write-back step. **Removed (D13, second check made: no caller outside tests; WP9 had already removed the Engine action):** the dry-run path, `IIngestionEngine.DryRunAsync`, the `PendingOperation` type and `IngestionDryRun` (the old Simulation file, moved in this part and deleted in the follow-up). **Tests removed (gate A):** 1, `VideosPipelineTests.ADryRun_NeverListsOrReadsAVaultFile_ButListsTheSameFileInAnOrdinaryLibrary`, which only exercised it; the three test stand-ins that implemented `DryRunAsync` lost that line, and the Vault handler recording proxy lost its dead `DryRunAsync` branch (its watch-folder test is unchanged). Ingestion tests 795 to 794 (790 + 5 pins - 1), the ingredient list 1,106 to 1,137 registrations. The cloud ingestion baseline was not run (needs the Engine and real media): it belongs to the Local checks. **Remains:** part 2 (retail matcher, 37 helpers) and part 3 (Wikidata matcher, 30 helpers).

- **WP18 group 2 (2026-12-01):** the query text of the Details group now lives in Storage and the shells are thin. **Moved:** the 16 files of the group (`ContributorReadiness`, `DetailProjectionReader` and the 14 `DetailCompositionOrchestrator` partials that held query text), 53 Dapper statements, into 6 new blueprint files in `src/MediaEngine.Storage/Details/` (`DetailCollectionReadRepository`, `DetailContributorReadRepository`, `DetailEpisodeBatchReadRepository`, `DetailMediaGroupReadRepository`, `DetailSequenceReadRepository`, `DetailWorkReadRepository`) and 15 private row types that moved with their SQL as public types. **Allow-list:** waiting 55 before and 39 after, developer support 11 unchanged (66 before, 50 after); the 16 Details entries are gone and `WaitingToMoveCeiling` is 39 (group 1's 55 stays as the pinned record). **Folders:** the area's own Storage folder, `src/MediaEngine.Storage/Details/` (namespace `MediaEngine.Storage.Details`), as D16 and WP18a ask (group 1 used `ReadServices` because that folder was its area); later groups use their own areas' folders (Display, Playback, EditSession and so on). The blueprints are static classes that take the shell's own connection and open none (a new guardrail test enforces that); the shells keep their `CreateConnection()` calls, so each request uses the same number of connections as before: 40 `CreateConnection` sites in the 16 shells before and after, per file identical. No ingredient-list entry, constructor or test construction changed; the ingredient-list snapshot is unchanged. **Tests:** 2 new guardrail tests in `QueryTextAllowListGuardrailTests` (the Details files hold no query text; the Detail blueprints take the caller's connection and never open one) and 3 new characterization tests in `DetailReadBlueprintCharacterizationTests` for the three blueprints no existing test reached (more albums by the same artist, the fallback manifest rows for a parent container, the older series member list). They were written first, pass on the code before the move (run in a clean checkout of main) and pass unchanged after it. Which of the 53 blueprints existing tests reach was measured by a temporary hit log on every blueprint (not committed): 50 were reached, the other 3 are those above. Full runs after the move: Api.Tests 8691 passed, 13 skipped (before the 3 new tests were added; they pass alone), Storage.Tests 2302 passed, Performance.Tests 38 passed, 4 skipped (Web.Tests untouched). *Later (2026-12-01):* the Details blueprints got the same token check as group 1 and 3 (see the cancellation sweep in the group 3 note). **Guardrail and test edits, all to follow moved SQL (D12), none loosened:** `ViewerAccessGuardrailTests` (two reviewed-reader keys re-keyed to `Storage/Details/DetailCollectionReadRepository.cs` and `DetailContributorReadRepository.cs`), `WorkReadinessGuardrailTests` in Storage.Tests (the readiness scan also covers `Storage/Details`), `DetailComposerServiceTests` (the source reader also reads `Storage/Details/Detail*ReadRepository.cs`; three assertions follow the moved text and still pin the call sites: the shell passes `profileId ?? DefaultOwnerUserId` to `QueryCollectionWorkRows`, the episode artwork flag is passed after `placementSeriesQid` and used as `@useEpisodeArtwork`, the sequence rows are read by `QuerySequenceRowsAsync`) and `EpisodeBatchLoadingTests` (finds `SequenceRow` in `MediaEngine.Storage.Details` instead of as a nested type). **Remaining groups, largest first (39 files):** Services top level 10, Display 7, EditSession 5, Security 4, Playback 4, View 4, Matching 3, Reading 2.

- **WP18 group 3 (2026-12-01):** the query text of the Display group now lives in Storage and the shells are thin. **Moved:** the 7 files of the group (`ContributorShelfReadService`, `DisplayFavoriteProjectionReader`, `DisplayFormatReader`, `DisplayJourneyProjectionReader`, `DisplayVisibleWorkReader`, `DisplayWorkProjectionReader`, `RecentCatalogueReadService`), 12 query blueprints (the work and journey statements are built on each call, as before), into 7 blueprint files in `src/MediaEngine.Storage/Display/` (`ContributorShelfReadRepository`, `DisplayFavoriteReadRepository`, `DisplayFormatReadRepository`, `DisplayJourneyReadRepository`, `DisplayVisibleWorkReadRepository`, `DisplayWorkProjectionReadRepository`, `RecentCatalogueReadRepository`); the row types the shells used and the `IDisplayArtworkRow` interface they share (`DisplayWorkRow`, `DisplayJourneyRow`, `DisplayFormatRow`, `RecentCandidate`, `RecentAdditionRow`, `DisplayVisibleWorkRow`, `ContributorCreditRow`) moved with their SQL as public types (`DisplayProjectionRows.cs` in the same folder). `ContentRatingSql` (the rating expression the visible-work and journey reads use) moved from `Security/ContentLimitPolicy.cs` to `src/MediaEngine.Storage/ContentRatingSql.cs` unchanged, because Storage cannot reach into the shell; that took the eighth file, `ContentLimitPolicy`, off the list. **Allow-list:** waiting 39 before and 31 after, developer support 11 unchanged (50 before, 42 after); the 7 Display entries and the `ContentLimitPolicy` entry are gone and `WaitingToMoveCeiling` is 31 (group 1's 55 and group 2's 39 stay as the pinned record). **Folder:** the area's own Storage folder, `src/MediaEngine.Storage/Display/` (namespace `MediaEngine.Storage.Display`). The blueprints are static classes that take the shell's own connection and open none (a new guardrail test enforces that); the shells keep their `CreateConnection()` calls, so each request uses the same number of connections as before: 9 sites in the 7 shells before and after, per file identical (`DisplayWorkProjectionReader` 3, the other six 1 each). No ingredient-list entry, constructor or test construction changed; the ingredient-list snapshot is unchanged. **Tests:** 2 new guardrail tests in `QueryTextAllowListGuardrailTests` (the Display files hold no query text; the Display blueprints take the caller's connection and never open one) and a synthetic-violator test in `ViewerAccessGuardrailTests` for the contributor credit reader. No new characterization tests were needed: a temporary hit log on every blueprint (not committed) showed that the existing tests reach all 12 (Display read, grid, recent, journey, contributor shelf, favourites and visible-work tests, which also compare the two works reads row for row), and they pass unchanged on the code as it was before the move and after it. **Guardrail and test edits, all to follow moved SQL (D12), none loosened:** `ViewerAccessGuardrailTests` (the credit reader `ContributorShelfReadRepository` is reviewed as "caller-scoped" with evidence: every file that names it must be reviewed as scoped by the viewer's authorized works list; the check now takes the required mechanism per reader, and `PersonLinkReadRepository` still requires the viewer's catalogue), `WorkReadinessGuardrailTests` in Storage.Tests (the readiness scan also covers `Storage/Display`), `DisplayReadGuardrailTests` in Performance.Tests (its `BuildSql` lookup follows the moved blueprint), `DisplayContractTests` (its source readers follow the moved text; the call-site arguments stay pinned by reading the shells), and import- or namespace-only edits in the other 40 of the 45 changed test files (three Performance.Tests files among them). **Remaining groups, largest first (31 files):** Services top level 10, EditSession 5, Playback 4, View 4, Security 3, Matching 3, Reading 2. Full runs: Api.Tests 8697 passed, 13 skipped (one timing test, `SupportedFileCounterTests.Count_RunningOutOfTimeAnswersUnavailable`, failed once under load and passes alone); Storage.Tests 2302 passed; Performance.Tests 38 passed, 4 skipped. **Cancellation sweep (PR review, 2026-12-01), covers groups 1 to 3:** the blueprints run Dapper synchronously, which ignores the token inside a `CommandDefinition`, so a request cancelled before a read began still ran it (the old async code threw). Every public blueprint method that takes a `CancellationToken` in `Storage/Display`, `Storage/Details` and `Storage/ReadServices` now calls `ThrowIfCancellationRequested()` first (138 of the 147 methods changed: Display 10, Details 50, ReadServices 78; the 19 expression-bodied ones became block bodies; 9 already did it). New in `BlueprintCancellationGuardrailTests`: a guardrail that fails when a public method in those three folders takes a token and never calls `ThrowIfCancellationRequested` (with a synthetic-violator test), and six tests that a pre-cancelled token throws without the read touching the connection (a hand-written connection spy counts every use). Two comment nits fixed: the `BuildSql` pointer in `DisplayVisibleWorkReadRepository` and the old type name in the benchmark's `DisplayWorkEfRow`; the benchmark projects also follow the moved row type and `BuildSql` (CI builds them outside the solution).

- **WP20 part 2 (2026-12-01):** the retail matcher is split; part 3 (the Wikidata matcher, 30 helpers) is not started. **Pins first (D8):** eleven tests in `RetailMatchWorkerPinTests` pin what the matcher does through its public surface on a real temp data store (a book accepted, left ambiguous and not found; no provider enabled; a provider that is down; a step that throws outside the provider loop; a TV episode accepted and a TV file naming two episodes; a TV file with only TMDB enabled; a music track; the lease count) with the order of the job's states, the level and exact wording of what it logs and what it writes (candidates, claims, bridge ids, identity provider, timeline); they passed three times on the single-file matcher, were saved as their own commit, and pass unchanged after the split. **Counts:** the retail matcher went from 37 helpers and 7 files (4,125 lines) to a 10-helper facade (`RetailMatchWorker.cs`, 240 lines, public surface still `PollAsync`) plus 17 files in `src/MediaEngine.Providers/Workers/Retail/` (3,785 lines): 15 parts (`RetailExecutionSettings`, `RetailFileHints`, `RetailClaimWriter`, `RetailPeopleEnrichment`, `TvEpisodeRangeLinker`, `MovieAsTvSuggester`, `OwnedBookFallbackLinker`, `MusicAlbumManifestWriter`, `RetailProviderAttempts`, `RetailOutcomeWriter`, `RetailJobProcessor`, `RetailJobRunner`, `RetailMusicTrackApplier`, `RetailMusicBatch`, `RetailTvBatch`) and two static rule files (`RetailCandidateRules`, `RetailAttemptRules`, the pure functions the old partial files held). The largest constructor in the new parts is 12 (`RetailMusicTrackApplier`); the 730-line `ProcessJobAsync` is now three steps (`RetailJobProcessor` sets up and links, `RetailProviderAttempts` runs the provider loop, `RetailOutcomeWriter` settles the job), cut at the seams where the old method already changed phase, with the loop and the settling copied as written; every part logs through `ILogger<RetailMatchWorker>`, so log names and the log-area snapshot are unchanged. The one block moved out of the loop (the claim and bridge-id write under the shared-parent lock) is `RetailClaimWriter.PersistAttemptClaimsAsync`; the lock, the write order and the sequential bridge-id accumulation still happen inside the lock. `RetailMatchWorker.ProcessJobAsync` stays as one internal line for the synchronous identity pipeline. **Ratchet:** `ConstructorSizeRatchetGuardrailTests` now holds the retail matcher at 10, holds every part in `Providers.Workers.Retail` to 15 or fewer (15 new theory cases), and records the largest constructor in the Engine as 30 (the Wikidata matcher, until part 3). **Guardrail edits (D12, each only follows a moved file or a thing this part removed; no assertion weakened):** `ProviderAdapterDecompositionGuardrailTests` no longer lists the retail matcher in the `Internals` file-size theory (its parts are not in `Internals` any more) and gains `RetailMatcherParts_RemainReviewable`, the same 1,500-line and two-file rules read from the `Retail` folder; `DetailComposerServiceTests.ReadProviderWorkerSource` reads the `Retail` folder for the retail matcher (one source-text check, `arrayRepo: _arrayRepo`, now found in `RetailClaimWriter`); `RetailProviderDecompositionTests`, `BookSearchCleaningTests`, `IsbnRejectedFallbackTests` and `DoubtfulMusicAnswerTests` call the static rules at their new home (`RetailAttemptRules`, `RetailCandidateRules`); `PipelineWorkerFactory.RetailMatch` builds the parts the way the Engine does. **Snapshots:** the ingredient list gained 15 lines (1,137 to 1,152 registrations, the 15 parts), nothing else changed; refreshed by copying `.received` over `.approved`; the background-service, log-area, action and plugin snapshots are unchanged. **Tests:** Providers 1,583 to 1,590 (11 pins added, 4 removed with the dead code below; 30 skipped as before), Ingestion 794 (unchanged), Api 8,766 (the ratchet's 15 new cases); the whole Providers, Ingestion and Api projects pass with the CI filter. **Found and removed (D13, second check made: no caller anywhere in the code, only tests):** the old grouped TMDB TV path. `ApplyTvEpisodeAsync` had no caller (the group step only calls the single-job path since WP9 removed `ProcessTvGroupAsync`), and with it went 19 routines only it reached (`BuildTvShowClaims`, `BuildTvEpisodeClaims`, `BuildTmdbSeasonManifestClaims`, `ParseEpisodeCredits`, the cast, crew and guest-star claim builders, the TMDB still download and its file helpers); about 840 lines. **Tests removed (gate A, each exercised only that code):** `TvEpisodeCrewCreditTests.EpisodeCrew_PersonListedForTwoJobsOfOneRole_IsOneCredit`, `SequenceManifestProjectionTests.TmdbSeasonManifest_PreservesExactEpisodeMetadataAndCountKind`, `SequenceManifestProjectionTests.TmdbEpisodeClaims_ProjectExactAirDateAndEpisodeIdentity`, `RetailProviderDecompositionTests.RetailMatchWorker_GroupedTvPathMapsAggregateCastAndEpisodeCrew`; and one assertion (`Assert.Empty(assets.Assets)`, "no still downloaded") in `WorkerPipelineTests.RetailMatchWorker_TvWithOnlyTmdbStaysQueuedWithoutLegacyFallback`, because the repository it watched is no longer given to the matcher (the test's other assertions stand). The matcher no longer takes nine helpers it never used or used only on that path (entity assets, image cache, asset paths, asset export, episode credits, image download coordinator, TMDB retail client, HTTP client factory, TVDB client). **Follow-ups:** `TmdbRetailClient.FetchEpisodeCreditsAsync` and `ITvEpisodeCreditRepository.ReplaceAsync` now have no production caller (left alone: outside this move, for the wave 2 owners to review). The cloud ingestion baseline was not run (needs the Engine and real media): it belongs to the Local checks. **Remains:** part 3 (Wikidata matcher, 30 helpers).

- **WP20 part 3 (2026-12-01):** the Wikidata matcher is split; WP20 is now complete (ingestion engine, retail matcher, Wikidata matcher). **Pins first (D8):** twelve tests in `WikidataBridgeWorkerPinTests` pin what the matcher does through its surface on a real temp data store (no adapter; an owned-book hand-off with the order of the operation's steps, the capability row, the candidate, the timeline and the log wording; a sibling variant; no match with and without the "bridge failed" review item; a batch whose context load fails and is reset for a retry; a finishing step that throws and is retried without stopping the batch; the single-job path; the manual property fetch with its 14 structured-discovery rows; the editor preview; an empty poll; a library that never looks things up); they passed three times on the single-file matcher, were saved as their own commit, and pass unchanged after the split. **Counts:** the matcher went from 30 helpers and 8 files (3,201 lines: a 188-line facade and seven partial files in `Workers/Internals/`) to a 5-helper facade (`WikidataBridgeWorker.cs`, 99 lines, public surface still `PollAsync`) plus 21 files in `src/MediaEngine.Providers/Workers/WikidataBridge/` (3,622 lines): 17 parts (`BridgeResolutionSettings`, `BridgeOperationRecorder`, `BridgeStructuredDiscovery`, `BridgeClaimWriter`, `BridgeWorkRouter`, `BridgeIdentityDecisions`, `BridgeFallbackResolvers`, `BridgeRetainedIdentity`, `BridgeQidFollowUp`, `BridgeJobFinalizer`, `BridgeContextLoader`, `BridgeBatchResolver`, `BridgeBatchFinisher`, `BridgeBatchPoller`, `BridgeSingleJobResolver`, `BridgeManualPropertyFetch`, `BridgeMatchPreview`), the per-job working state (`BridgeJobContext`, the old private nested class, now shared) and three static rule files (`BridgeLookupHints`, `BridgeResolutionRules`, `BridgeJobRules`, the pure functions the partial files held). The largest constructor in the new parts is 14 (`BridgeJobFinalizer`, `BridgeSingleJobResolver`; `BridgeJobContext`, a data holder, takes 15); the 314-line `FinaliseJobAsync` stays one method in `BridgeJobFinalizer` with the two long tails (music, and the full property fetch with the Series manifest, collections, organizing and cover art) handed to `BridgeQidFollowUp`, and the 418-line `PollCoreAsync` is now `BridgeBatchPoller` (lease and reset), `BridgeContextLoader` (phases 2 and 3), `BridgeBatchResolver` (phases 4 and 5) and `BridgeBatchFinisher` (phase 6 and the stall watchdog), each cut at the phase comments and copied as written. The one block moved out of the finishing method is the claim write (`BridgeClaimWriter.PersistAndScoreWithLineageAsync`, the same `ScoringHelper` call with the same arguments); every part logs through `ILogger<WikidataBridgeWorker>`, so log names and the log-area snapshot are unchanged. Two single lines are new: `BridgeQidFollowUp` starts with `ArgumentNullException.ThrowIfNull(ctx.ResolvedQid)` so the compiler knows the Wikidata ID the finalizer already checked (it never fires). **Ratchet:** `ConstructorSizeRatchetGuardrailTests` now holds the Wikidata matcher at 5, holds every part in `Providers.Workers.WikidataBridge` to 15 or fewer (18 new theory cases), and records the largest constructor in the Engine as 21 (`RetailMatchWriter` and `AutoOrganizeService`; it was 30, the Wikidata matcher). **Guardrail edits (D12, each only follows a moved file or member; no assertion weakened):** `ProviderAdapterDecompositionGuardrailTests` no longer lists the Wikidata matcher in the `Internals` file-size theory (its parts are not in `Internals` any more, and the folder is gone) and gains `WikidataMatcherParts_RemainReviewable`, the same 1,500-line and two-file rules read from the `WikidataBridge` folder; `DetailComposerServiceTests.ReadProviderWorkerSource`, `CollectionAssignmentServiceTests.ReadWorkerSource` and `WikidataBridgeWorkerProgressTests` read the new folder (the two source-order checks in the last name the file that holds the text, `BridgeJobFinalizer.cs` and `BridgeQidFollowUp.cs`, and two search strings follow the moved text: `await _operations.MarkBridgeSucceededAsync(` and the post-pipeline call one indent level in); `RequiredHelperStartupTests` expects the missing work-identity helper to be named by `BridgeQidFollowUp`, the part that takes it; `EngineCompositionValidationTests` reads the outside-lookup guard from `BridgeBatchPoller`, the part that holds it; `ShouldResetBatchAfterFailure`, `RunWithStallWatchdogAsync`, `BuildLookupHints`, `BuildBridgeYearHint`, `ReadAuthorFromArraysAsync`, `CollectScopedBridgeIdsForResolution`, `MergeCanonicalBridgeIdsForResolution` and `ResolveQidResolutionMethod` are called at their new home in `WikidataBridgeWorkerProgressTests`, `WikidataBridgeStallWatchdogTests`, `WorkerPipelineTests` and `BridgeAuthorFromListTests`; `PipelineWorkerFactory.WikidataBridge` builds the parts the way the Engine does. **Snapshots:** the ingredient list gained 17 lines (1,152 to 1,169 registrations, the 17 parts), nothing else changed; refreshed by copying `.received` over `.approved`; the background-service, log-area, action and plugin snapshots are unchanged. **Tests:** Providers 1,590 to 1,602 (12 pins added, none removed; 30 skipped as before), Ingestion 794 (unchanged), Api 8,766 to 8,784 (the ratchet's 18 new cases); the whole Providers, Ingestion and Api projects pass with the CI filter (`LeasedBatchRunnerTests.RunAsync_KeepsASingleLongTask_WhileTheRescueRuns` failed once under the full-project load and passes alone, twice; it does not touch this code). **Removed (D13, second check made: no caller anywhere in `src`, `tests` or the configuration):** `TitleAlreadyIncludesSeries`, a private helper in the old job-resolution file that nothing called (and with it the file's only use of `RetailTextSimilarity`); no test exercised it, so no test was removed. **Follow-ups:** the single-job path (`BridgeSingleJobResolver.ProcessJobAsync`), the batch path (`BridgeContextLoader`, `BridgeBatchResolver`) and the editor preview (`BridgeMatchPreview`) each build a job's bridge IDs, hints and working state with near-identical code; they were moved as written, and sharing one routine would be a behavior-bearing change for a wave 2 owner to review. The cloud ingestion baseline was not run (needs the Engine and real media): it belongs to the Local checks. **Remains:** nothing in WP20.

- **WP18 group 4 (2026-12-01):** the query text of the EditSession group now lives in Storage and the shells are thin. **Moved:** the 5 files of the group (`EditorFolderTreeService`, `EditorHeaderReadService`, `EditorProviderMatchReader`, `EditorSeriesGuard`, `EditorSeriesReadService`), 17 query blueprints, into 4 blueprint files in `src/MediaEngine.Storage/EditSession/` (namespace `MediaEngine.Storage.EditSession`): `EditorFolderTreeReadRepository` (1), `EditorHeaderReadRepository` (11: work kind, title, ordinals, representative files, lengths, progress, stored values, tree paths and the three cover reads), `EditorProviderMatchReadRepository` (2) and `EditorSeriesReadRepository` (3). The row types the shells used (`EditorMediaFileRow`, `EditorCoverRow`, `EditorFirstFileRow`, `EditorKeyValueRow`, `EditorWorkKindRow`) moved with their SQL as public types. The blueprints are static classes that take the shell's own connection and open none (a new guardrail test enforces that). **None of the 17 takes a token:** the shells never passed one to Dapper here (their reads were already synchronous with no `CommandDefinition`), so no cancellation behavior changed and the cancellation guardrail has nothing to add; the guardrail's folder list now includes `EditSession` so a future blueprint there with a token is checked. **Allow-list:** waiting 31 before and 26 after, developer support 11 unchanged (42 before, 37 after); the 5 EditSession entries are gone and `WaitingToMoveCeiling` is 26 (the earlier ceilings stay as the pinned record, now with `CeilingAfterGroup3`). **Connection counts:** `CreateConnection` sites per shell before and after, identical: folder tree 1, header 6, provider match reader 0 (it takes its caller's connection), series guard 1, series read 2. No ingredient-list entry, constructor or test construction changed. **Tests:** 2 new guardrail tests in `QueryTextAllowListGuardrailTests` (the EditSession files hold no query text; the blueprints take the caller's connection and never open one) and 13 in `EditSessionBlueprintPinTests`: two read the header blueprints on a real temp data store (kind, title, ordinal, file, length, progress, stored values and tree path) and 11 pin the arguments each shell hands a moved read by reading the shell source. No new characterization tests were needed for the old behavior: a temporary hit log on every blueprint (not committed) showed that the existing tests (`EditorHeaderReadServiceTests`, `EditorHeaderMatchLinksTests`, `EditorFolderTreeServiceTests`, `EditorSeriesReadServiceTests`, `SeriesEditSessionTests` and the endpoint tests) reach all 17 over a full Api run, and they pass unchanged on the code before the move and after it. The least covered read is the progress read (one hit), which the new real-data-store test now pins directly. **Guardrail edits, none loosened:** only the allow-list (5 entries removed, ceiling lowered) and the cancellation guardrail's folder list (one folder added). `WorkReadinessGuardrailTests` was not extended to `Storage/EditSession`: the editor shells were never in its scan (their reads are by id or inside an already-readied family, none carries a readiness comment), so adding the folder would be a new rule, not a follow-the-move edit; listed as a follow-up. **Benchmarks:** `benchmarks/MediaEngine.Storage.Benchmarks` and `tools/MediaEngine.PerformanceProbe` build with `--warnaserror`. **Remaining groups, largest first (26 files):** Services top level 10, Playback 4, View 4, Security 3, Matching 3, Reading 2.

## Plain English summary

This plan does five things in order, as one run. First it fixes five ways background work can get stuck, go unannounced or slow everything down, each proven with a failing test before it is touched. Second it removes Engine code, tables, messages and actions that nothing uses, after a second check of each. Third it brings the Dashboard's shared parts from 134 down to about 105, all written down, with the old-library leftovers gone. Fourth it reorganises the Engine in place and then moves its logic out of the crowded shell into its own module, about 169,000 lines in 794 files, one area at a time. Fifth it proves nothing changed: every move is compared against snapshots of what the Engine exposes and wires together, an independent reviewer reads each one, and at the end the whole app is run on the real media folder and compared with a run taken before the moves began. No screen gains or loses a feature. The work is not called finished until that final check passes.

Version 3 adds three small things to the moves already planned: every moved service file gets a named home instead of a general pile, an automatic check keeps the links between areas from growing, and the Engine starts recording how long saves wait for their turn so later work is decided on real numbers. None of them changes what the app does.
