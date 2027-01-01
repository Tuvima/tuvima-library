# CLAUDE.md — Tuvima Library

Loaded into every Claude session and every helper agent, so it holds only what every task needs. Detail lives in `.claude/rules/` (loaded automatically; most are scoped to the folders they govern) and in the docs listed under "Where things live". Do not add dated rule dumps here.

[Universe pages](engineering/specs/universe-entry-points.md#42-a-universe-with-only-one-series) use authorized catalog evidence. Keep book appearances on the individual title. Respect manual matches, rejected IDs and edition boundaries when combining files. A series that names itself needs an independent visible work link before its Universe page opens.

[Private Worlds](engineering/specs/world-builder-m8b.md) use the active human administrator’s profile and one authorized source file. Keep manual changes out of shared catalog edits, automated enrichment and Companion answers. Preserve source checks on both save and read, including undo. Derive choices from the shared type and relation rules. Filter by current source and progress before resolving identities, illustrations, paths and Collections discovery. [Personal drafts](engineering/specs/world-draft-review.md) require explicit opt-in, synthetic grants and simulated delivery. Never register a live drafting provider. Only a reviewed connection may enter private history.

Reading & Listening Sync uses verified local passages in EPUB Contents and audiobook Chapters. Preserve profile access to both files, file-relative times, explicit confirmation and independent progress. Server administrators control speech and scheduling in AI → Models and hardware. Keep the server-wide cache clear action behind pause, idle and confirmation. See [local alignment](engineering/specs/reading-listening-alignment.md#engineering-handoff).

## Project

Settings separates the active profile, the sign-in account and managed household members. Server Activity is administrator-only. Its Now and Library jobs tabs keep the existing General URLs. History and Usage read local playback intervals with a 30-day default. Keep personal history independent of diagnostic retention.

In View, camera backup has a separate pairing grant and a confirmed owner revision independent of the browsing profile. Keep upload checks on the Engine. Reuse the View filer for both Dashboard and phone transfers. Device originals stay on the phone. See [View transfer verification](engineering/reports/view-transfer-verification.md).

**Tuvima Library** (company: **Tuvima**) is a local-first media library for people who own their media. Its guiding word is **Presentation**: it doesn't create a library, it presents one — stories already on disk, fragmented across formats and folders, are found, identified, enriched with a Priority Cascade, connected across formats, and surfaced as something coherent and beautiful. The Engine, Dashboard, catalog and optional AI run on the user's machine with no Tuvima-hosted account; separately approved AI tasks can use a private model server or a cloud API with an explicit payer and spending limits. Companion credit lookups remain local. Per-profile Companion preferences and shared spending grants do not authorize plugin work or live question dispatch. Cloud holds use the serialized request and bounded output. An overrun pauses the payer and requires full-context holds. Configured providers, downloads and the Places map can make external requests (`docs/explanation/privacy-local-first.md`). Library types: Books (EPUB/PDF + audiobooks), TV, Movies, Music, Comics, Personal/Custom, and Photos (a separate View index that never enters the Work/Edition graph). Code namespaces use `MediaEngine.*` deliberately.

| User-facing | Internal | Example |
|---|---|---|
| Library | Library | Everything you own |
| Universe | ParentCollection | Dune, Marvel |
| Series | Collection | Dune Novels |
| Work | Work | Dune Part One |
| Edition | Edition | 4K HDR Blu-ray Remux |
| Media Asset | MediaAsset | the .mkv file |
| Needs Review | review_queue | items the Engine isn't sure about |

Anything the user sees uses the user-facing name; surfaces name and route by group type (a TV show is a show, a book sequence is a series). Full rules: `docs/product/presentation-rules.md`.

The [immersive Photos timeline](engineering/specs/view-section.md#immersive-photos-timeline) maps Small, Medium (default) and Large to the existing Compact, Comfortable and Relaxed preferences. Keep density changes anchored, preserve profile boundaries and keep the date scrubber off Recently added.

## Stack

.NET 10 (`global.json`), C# with nullable and warnings-as-errors everywhere, SQLite + Dapper (no Entity Framework), Blazor Server with first-party `App*` components (no MudBlazor), SignalR, xUnit with hand-written spies (no mocking library). Two apps: the **Engine** (`src/MediaEngine.Api`, HTTP + SignalR) and the **Dashboard** (`src/MediaEngine.Web`). Native clients (Android, Apple, Roku, TV web) live in `clients/`, outside the solution. Dependencies: `Directory.Packages.props`. Code map: `engineering/architecture/overview.md`.

Pipeline: Settle → Lock → Fingerprint → Scan → Identify → retail match → Wikidata bridge → Quick Hydration → enrichment → organise/write-back. Jobs are durable `identity_jobs` rows; claims are append-only.

## Commands (run from repo root)

```bash
dotnet restore MediaEngine.slnx
dotnet build MediaEngine.slnx --no-restore
dotnet test MediaEngine.slnx --no-build
```

| Task | Command |
|---|---|
| CI-strength build | `dotnet build MediaEngine.slnx --no-restore --warnaserror` |
| One test project | `dotnet test tests/MediaEngine.Storage.Tests/MediaEngine.Storage.Tests.csproj` |
| Filtered tests | `dotnet test tests/<Project>.Tests --filter "FullyQualifiedName~Name"` |
| Cloud quick check | while building, test only the affected project (`dotnet test tests/<Project>.Tests --no-build`); at the end run the CI-strength build and the test projects your change touches. The proposed change's CI runs every test in parallel and is the required check, so do not repeat the whole suite locally |
| CI test filter | `dotnet test MediaEngine.slnx --no-build --filter "Category!=LiveProvider"` |
| [Live provider reporting](CONTRIBUTING.md#live-provider-checks) | `node --test tests/build/provider-report.test.mjs` uses offline examples and PowerShell 7. Keep per-lookup failures visible and omit credentials and payloads. |
| Series title and cover layout | Follow [Series browser checks](scripts/visual-qa/series/README.md) to repeat the Web job's Chrome checks against fresh Razor fixtures. |
| Format check | `dotnet format MediaEngine.slnx --verify-no-changes --no-restore` |
| Docker smoke test | `bash tests/container/smoke.sh IMAGE PLATFORM` (see [platforms and startup limits](tests/container/README.md)) |
| Node tests | `node --test tests/build/*.test.mjs tests/MediaEngine.Web.Tests/JavaScript/*.test.mjs` |
| Run Engine, then Dashboard | `dotnet run --project src/MediaEngine.Api` (http://localhost:61495), `dotnet run --project src/MediaEngine.Web` (http://localhost:5016) |
| Docs site | built from the `tuvima-docs` repository (`npm ci`, `npm run build` in its `site/`, Node 24) |
| Wire snapshot refresh | `pwsh -File tools/Update-ContractFixtures.ps1` |
| Engine snapshot refresh | `pwsh -File tools/Update-EngineSnapshots.ps1` |
| Clean outputs | `pwsh -File tools/Clean-RepoOutputs.ps1` (after stopping Engine/Dashboard) |
| Release your own build locks | `dotnet build-server shutdown`; stop this checkout's Engine/Dashboard/test processes with `pwsh -File tools/Stop-WorktreeDotnet.ps1` (never kill every `dotnet` process: other sessions may be running) |

Only one Engine may run on the machine at a time, across all sessions: claim the slot first, hold it at most 60 minutes per turn, keep UI checks (small test library, no full ingestion) separate from ingestion runs, and release it as soon as you are done (`.claude/rules/one-engine-at-a-time.md`). Stop running Engine/Dashboard before building. Aim for **0 errors, 0 warnings, all tests passing**. Dashboard changes also need the visual checks in `src/MediaEngine.Web/CLAUDE.md`; a passing build is not visual proof.

## Conventions actually used

- One test project per source project; real temp SQLite; ~50 guardrail suites (`*GuardrailTests.cs`) encode architecture rules — fix the code, not the guardrail.
- Engine services register through focused `AddTuvima*` modules in `src/MediaEngine.Api/DependencyInjection/`; `Program.cs` stays thin (a ratchet holds the Engine's under 250 lines and the Dashboard's under 70; ADR 0017).
- Data access: repositories in `Storage/` with the `Repository` suffix; short-lived `IDatabaseConnection.CreateConnection()` per unit of work.
- `src/MediaEngine.Contracts/` alone owns Engine↔Dashboard wire types.
- Dashboard: start-up registrations live in `src/MediaEngine.Web/Startup/`; feature-sliced folders, scoped state services (`*State`, `*StateContainer`), shared `App*` primitives, component-scoped CSS.
- Behaviour that looks configurable lives in `config/*.json` (providers in `config/providers/`, secrets in gitignored `config/secrets/`) — check there before changing C#.
- Long-running work runs in hosted background services with durable job rows.
- Test names read as behaviour sentences (`Pending…_DoesNot…`); `.editorconfig`: CRLF, 4 spaces, system usings first.

## Never

1. Recreate the old all-in-one management workflow (routes, types, navigation labels, docs presenting it as current, or correction workbenches). A single item's fixes (an item, person, Series, curated collection or Universe) happen in the **universal editor** on its own page: Edit in the "..." menu opens the pop-over editor at once over the page (specs `universal-editor-v4`, `universal-editor-v5-header-navigation-and-supporting-files`): navigation lives in the header, only when the item has a family (a home button, a Season or Section dropdown, an item dropdown that also lists the supporting files, and a folder button at the end; a Universe's dropdowns are its kinds), tabs for Details, Artwork, Match, History and, for films, Versions (the header is the same on every tab and a small badge left of its close button ("Retail" and "Canonical", each a green check when matched and a red X when not, hidden for items that never use a retail provider) is the only match signal, and the links to the provider and Wikidata pages live on the Match tab; the Match tab shows Media providers and Wikidata as tabs at the top of its body; plus Preview on a supporting file and Bookmarks for administrators; Details and History on a Series; a Universe and its things get Details, Pictures, Match and History), never a Contents or Files tab, Quick Facts beside the form, fields from a provider or the file locked by default (Unlock, then Revert), and a fixed footer with Delete, Discard and Save changes and the "File write-back off" line. A Series is editable only for its own artwork, tags and sort title (Details, Artwork and History tabs, no Match; everything from Wikidata or its members stays locked: spec `universal-editor-v8-badge-artwork-collections` D5); a Universe takes overrides only. There is no sticky editing bar, no per-field pencils, no edit-mode toggle, no on-page live preview, no drawer and no undo journal; the page behind the window does not change while editing. Nothing about the item's data is saved until Save changes, which shows **Review changes** first (exceptions: an administrator can link an unmatched person with Save person match after a verified preview, leaving their biography unchanged, Delete asks once and happens at once, and artwork applies the moment it is chosen, with no Undo and no Review lines; after Save the item shows the app's normal Updating state, with no "Saved" box); a file the Engine could not place is sorted from the supporting-files browser's Folders view ("What is this file?": an episode, an Extra of a kind and place, another title, or ignored); provider facts stay read-only; a saved match moves and renames the file by itself in a Managed folder (with an amber warning) and never in a Read-only folder (spec `universal-editor-v4-1-details-page` D6); a deep link never opens the editor. Ticked rows in lists use the same window and Review ("Edit N items"); a show's episode and Series rows carry no tick boxes (spec `details-page-bottom` D9); choosing several episodes to edit happens inside the editor, from the Season dropdown's Select episodes entry (spec `details-page-bottom` D9); Needs Review, Recently Added and browse lists open the item's own page in the editor. The Chronicle explorer edits the Universe and its characters, places and organisations in the same way, on its own page; the old modal `MediaEditorLauncherService` is gone. The collection editor stays only for creating collections and playlists and managing items and rules; exceptions go to **Needs Review** (Settings → Recently Added). **Editing works on desktop, tablet and phone:** `EditorDeviceRule.CanEditItems` (any form factor except TV; unknown means no) gates every Dashboard launcher and edit handler, not just the buttons, and the Engine's permission check decides who may edit. On a phone the editor is a full-screen sheet (spec `universal-editor-v6-match-and-aligned-rows` section 4a): one-line header with a navigation sheet, Delete in the header's "..." menu, Review changes as a full-screen step. Settings and Vault tools that are desktop-only keep `EditorDeviceRule.CanEdit`. In the editor: Details stays lean (metadata, local fields and sorting; no Options tab), structural parent moves live in Match, and a retail rematch synchronously replaces provider artwork and refreshes the hero before background Wikidata alignment. Settings is configuration and operational state, never a correction workspace.
2. Put SQL in Razor components, or let UI consume storage models.
3. Keep a second JSON DTO in the Dashboard or change wire names/shapes without updating Contracts tests and fixtures.
4. Write a silent `catch { }`.
5. Call `IDatabaseConnection.Open()` outside startup/schema/integrity code.
6. Add backwards-compatibility shims or data-store migrations for pre-release data — resets are acceptable.
7. Restore role-based guest keys, automatic compatibility conversion of old identity state, localhost administration, seed-owner fallback, private-space reassignment, or role checks done by URL flag. Original source media stay protected, with one named exception (Vault sections D30): after a Move to Vault from a Read-only folder, an unlocked administrator may separately choose to remove the originals, and each is deleted only after its copy's hash is re-verified.
8. Copy native AI runtimes or model weights into build outputs or the repo.
9. Add a tool/library without a license check (AGPLv3-compatible only).
10. Rewrite the body of a Locked spec, or go beyond a spec's scope without asking.
11. `git add -A`, merge work Shy hasn't approved (see Agent workflow step 9), or commit `*.db`, `bin/`, `obj/`, `.vs/`, `.idea/`, `tuvima_master.json`, `appsettings.*.json` with real keys, `.codex/`, `site/`, or QA screenshots (those stay in ignored `.tmp/`).
12. Present guesses as facts — name the options and ask Shy.

Watch Together chat follows [the self-hosted contract, sections 0a and 14](engineering/contracts/self-hosted-apps-contract.md). The server owner moderates. Keep personal mute and block, owner removal and undo, and playback position updates. Never offer chat reporting or retain messages after a session. All clients use the Engine's first-use notice.

Keep the Recycle bin page unavailable until a current, non-restricted profile is confirmed. Invitation acceptance stays in the browser. Never put an invitation code in an app URI or store link. Opening, moving or retrying the built-in HTTPS router mapping requires a secured administrator, a certificate source and no known shared public address. Use simulated networking for automated checks.

Keep the Remote access password check separate from authorization. Household Tuvima ID links can satisfy member readiness only while sign-in is available. Administrators still need their own local credential. Preserve HTTP 429 and Retry-After on throttled device polls and return the OAuth slow_down interval without changing the rate limits.

## Where things live

- Keep Lens tied to the authorized edition and completed subtitle cues. A mention alone cannot identify a speaker. Show connections in Universe Explorer only from visible data. See [Lens and Companion](engineering/specs/universe-detail-and-phone-companion.md).

| Need | Read |
|---|---|
| Index of every doc and its status | `engineering/README.md` |
| Product overview and UX principles | `engineering/product/overview.md` |
| How the app is built, key patterns | `engineering/architecture/overview.md`; decisions in `engineering/architecture/decisions/` |
| Design system (colours, type, spacing, breakpoints) | `engineering/design/design-system.md` |
| Specs (source of truth for feature work) | `engineering/specs/` (template: `_template.md`) |
| Per-surface product behaviour | `docs/product/presentation-rules.md` |
| Subsystem deep dives | `docs/architecture/architecture-summary.md` → `docs/architecture/*.md` |
| Dashboard code map and UI rules | `src/MediaEngine.Web/CLAUDE.md` |
| Developer code tour | `AGENTS.md` (large — search it) |
| Detailed rules | `.claude/rules/` — `product-owner`, `model-routing`, `data-store`, `architecture-boundaries`, `security`, `build-and-ai-runtime`, `docs`, `dependencies`, `dashboard-surfaces`, `end-to-end-runs`, `one-engine-at-a-time`, `cloud-first` |
| Public docs site | https://docs.tuvima.com/ (source: the `tuvima-docs` repository, `content/products/library/`) |

## Agent workflow

1. **Specs are the source of truth.** Feature work starts from a spec in `engineering/specs/`. Only `Status: Locked` specs are built; Draft specs are for discussion. If there is no spec, plan first (`.claude/rules/product-owner.md`) and wait for "go ahead".
2. **Mark the start.** When work begins, set the spec's Status to `In progress` and update `engineering/README.md`.
3. **Plan waves.** Group the spec's numbered work packets into waves by their "depends on" lines. Run each wave in parallel, **at most 2 packets at once**, each in its own worktree.
4. **Route by size.** `Mechanical` packets → `mechanic` agent (Haiku). `Standard`/`Complex` packets → `builder` agent (Sonnet). Use `scout` to fill missing facts before briefing; never make a builder explore.
5. **After each wave:** merge the packets' work, run `dotnet build MediaEngine.slnx --no-restore` (the build-check hook also runs automatically when a turn ends with code changes), run the `reviewer` agent against the spec, and fix every must-fix before the next wave.
6. **Stop and ask Shy** when a spec is unclear, contradicts the code, or the work would go outside the spec's scope. Helpers stop and report; they never decide.
7. **Finish.** Run restore, the CI-strength build and the test projects the work touched (CI runs every test on the proposed change: `.claude/rules/cloud-first.md`), update docs per `.claude/rules/docs.md`, set the spec's Status to `Built`, move it to `engineering/specs/archive/`, update the index, and give Shy a Plain English Summary.
8. **Save points.** On a feature branch: `git add <specific files>`, commit with a short summary ending in `Co-Authored-By: Claude <model> <noreply@anthropic.com>`, push the branch. Turn on Auto-fix for every proposed change as soon as it is opened.
9. **Merge without asking again.** Shy's approval of the work (a Locked spec, a "go ahead" on a plan, or a direct request) is the yes to merge it. When that work is finished, the CI-strength build (`dotnet build MediaEngine.slnx --no-restore --warnaserror`) and the affected test projects pass, CI is green (its `Build & Test` check runs every test), and the independent review the rules require has passed, merge it yourself: add the `ready-to-merge` label while checks are still running on a `claude/` branch, otherwise `gh pr merge N --merge --delete-branch`. Main requires the CI `Build & Test` check to pass, so the label waits for it; never merge past a red check with `--admin`, fix it instead. This includes security, privacy and access changes that were part of the approved work. Ask Shy first only for changes Shy never approved: new scope, a decision the spec didn't make, or a security/access fix found along the way. Never leave approved work waiting for a second yes.
10. **Close out with an explicit status.** A session ends in exactly one of two states, named in the first sentence of its final `wrap_up` recap (that sentence becomes the sidebar status), so Shy knows whether to follow up or archive:
    - **Complete:** start the recap with "Complete: nothing left to do." Use it only when the work is merged (or the question is fully answered), the session's worktrees and branches are cleaned up, and nothing remains: no follow-up, open finding, unverified piece, spec gap, or anything Shy owes. Send a recap only (no question), then `mark_completed` with `self`. Never archive yourself; Shy archives Complete sessions.
    - **Waiting on Shy:** start the recap with "Waiting on you:" and say what is left. Use it whenever anything remains, even when the main work merged: a follow-up it turned up, a proposed follow-up card not yet started, a decision, something not verified, or something Shy owes. End with one question and a recommendation in the next-step box, with `blocked: true`. List every follow-up and propose each as a card.
    - **Cloud builds:** work is built in the cloud and validated locally as one batch (`.claude/rules/cloud-first.md`). A spec with open Local checks ends "Built, awaiting your Local checks" (Waiting state), appends them to `engineering/validation/batch.md`, and includes the Local test pack in its final summary.
    - Finding more work means Waiting, not Complete. Example: a library-list speed fix that merged but found Home is also slow stays Waiting on you until Shy starts, schedules or drops the Home fix. Never end on "waiting for approval" for work Shy already approved (step 9). Linked sessions use the same two states in their final report; a coordinator is Complete only when every linked session is Complete.
11. **Run handoffs end to end.** A handoff file, or approved work with several waves or threads, is run to completion by the session that receives it: it coordinates, starts each next wave or thread itself (linked sessions, at most three at once) and comes back to Shy only for real decisions and the final close-out (`.claude/rules/end-to-end-runs.md`).

Escalate to a higher model only per `.claude/rules/model-routing.md`.

## Contacts

Product Owner: **Shy** · Code history: [github.com/Tuvima/tuvima-library](https://github.com/Tuvima/tuvima-library) · License: AGPLv3 · Brand assets: `assets/images/tuvima-logo.svg`, `tuvima-logo-dark.svg`, `tuvima-icon.svg`
