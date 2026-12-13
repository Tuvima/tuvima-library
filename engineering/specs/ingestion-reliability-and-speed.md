# Ingestion reliability and speed across Tuvima Library and Tuvima.Wikidata

**Implementation in progress · v3 · 2026-12-12** · Code reviewed at Tuvima Library `6d279882e` and Tuvima.Wikidata `140968a` (3.13.0) · [Safe intake and recovery](archive/safe-intake-and-recovery.md) · [Ingestion and readiness](archive/ingestion-and-readiness.md)

## 1. Goal

A person should be able to copy a folder into Tuvima, walk away and find the right titles in their library, even if the Engine restarts. **Protect existing records and make interrupted work recoverable first.** Then shorten the wait from a finished copy to the moment the person can open the title.

Tuvima Library manages files, saves progress and decides when a title is ready. Tuvima.Wikidata looks up identifiers, people, editions and series. The priority where they meet is keeping a temporary lookup failure distinct from a completed search that found nothing.

Version 3 adds [implementation model and effort choices](#implementation-model-and-effort) for all seven phases. These settings apply to coding work only. The product experience, local AI settings and acceptance criteria stay the same.

### Product walkthrough

The numbers below are proposed acceptance targets. The work packages in section 6 explain how to deliver and test each change.

| Change | What happens for the person | How to tell it worked | Work packages |
|---|---|---|---|
| 1. Move a title while Tuvima is stopped | Move an edited book between watched folders and restart. Tuvima looks for the book before clearing the old listing. If a drive is offline or access is denied, it keeps the record while it waits. | The book appears once in its new location with its corrections, cover and reading position. Reconnecting a drive restores access without rebuilding the library. Read-only folders stay untouched. | WP2 |
| 2. Replace a file or copy the same folder twice | Replace a recording in place. If Tuvima briefly cannot read it, Tuvima keeps the previous details and Tuvima tries again. Two overlapping scans or simultaneous copies cannot create competing updates. | Once readable, the new details appear once, without a manual refresh. Unchanged files generate no new additions. Duplicate handling follows the selected folder policy. | WP3, WP4 |
| 3. Restart during an import | Stop the Engine while files are arriving or while a lookup is running. On restart, unfinished work resumes. A temporary outage stays visible as a wait. | No title disappears, repeats or requires a fresh scan. Due work is eligible on the first recovery pass. A scheduled provider wait still runs to its proper time. | WP3, WP5 |
| 4. Copy one book while a long transfer continues | A finished book starts processing even as more music arrives. A large video that is still being copied waits. | On a local disk under light load, 95 of 100 completed small files start processing within five seconds. The book can appear before the music finishes. No partial video appears or gets marked corrupt during the copy tests. | WP6 |
| 5. Add a large folder or check an existing library | Tuvima starts adding titles while it continues looking through the folder. A problem in one subfolder leaves the rest accessible. Scan now remains the only manual scan action. | On the large test library, the first eligible title appears before the scan finishes. A second unchanged scan adds nothing. The inaccessible folder is checked again after access returns. | WP2, WP6, WP7 |
| 6. Add mixed media while a source is slow | A music lookup can wait without holding up a book or movie that uses another source. Items appear as soon as they meet the existing Ready rules. | Books and movies keep arriving during a simulated music outage. Music catches up automatically. Operations accounts for all required work, including work left after the first titles appear. | WP5, WP5A, WP8, WP8A |
| 7. Wikidata goes offline during a lookup | Add a film with a confirmed retail match. If Wikidata asks Tuvima to wait, the match is kept. Restarting preserves the wait. A completed search that finds nothing still allows the usual local or retail shelf placement. | A temporary outage alone creates no Needs Review item or final no-match. When service returns, the missing details arrive once. A film that meets the existing Ready rules stays available. | WP5, WP5A, WP8A |
| 8. Add several editions and related people | Add a book and its audiobook, two works by people with the same name, and part of an ordered series. Tuvima reuses shared information while checking each credit and edition separately. | Both formats retain the right details. Namesakes stay separate, series order and missing entries survive a restart, and an incomplete lookup cannot invent a total or erase a verified list. | WP5B, WP8A, WP9 |

**What stays the same.** People browse in Read, Watch and Listen. Administrators use Operations for progress and provider waits, and Needs Review for decisions a person must make. The same rules apply on phones and desktops. No new control, import mode or visible batch is needed.

## 2. Scope and evidence

The Library review covers watched catalogue folders, Import filing, direct intake where it shares the pipeline, startup, Scan now, background checks, file processing, identity, organisation, artwork and publication. Private View indexing, AI model tuning, provider selection and Dashboard redesign are outside scope. Keep Vault isolation and test shared components for regressions. No library reset.

The Wikidata review covers the core package's identifier and title matching, entity retrieval, people, series, shared HTTP handling and caching, plus the Engine's use of those results. Include package compatibility for the ASP.NET Core companion. Standalone reconciliation endpoints, unrelated graph features and changes to external Wikimedia services are outside scope.

### What the review found

The Engine recovers interrupted Import moves, reconciles the library, starts watching and scans existing files. Live changes and periodic checks feed the same file processor. It checks access, fingerprints and deduplicates, reads metadata, scores the match, organises, writes permitted changes and queues identity work where applicable. Matching, Wikidata and enrichment continue separately. The Ready check decides when an eligible work may appear.

**The most important finding across the two repositories** is that the package can report a failed search, but the Engine can treat it like an ordinary missing match. Another delay comes from waiting for a whole group of lookups before passing on individual successes. The review also found several protections already in place, including shared requests, saved answers and limits on traffic. Preserve those and measure where time is still lost.

The [November 30 desktop baseline](../validation/baselines/health-pass-L0-baseline.md) recorded these milestones on an **earlier build**, with live providers and concurrent View indexing.

| Milestone | Elapsed | What it tells us |
|---|---:|---|
| All 442 catalogue files registered | 1 min 15 s | File intake finished relatively early. |
| First time no identity job was waiting | 15 min 46 s | Later processing took substantially longer. Individual titles can appear earlier. |
| Last change with no open work | 70 min 49 s | The report mentions one long-running task and late follow-up work. Trace both before assigning a cause. |
| Harness declared the run settled | 75 min 34 s | This includes time spent confirming that results stopped changing. |

The run recorded 375 MusicBrainz warnings and 17 final retry errors. That makes provider waits worth isolating. It does not establish what caused the long tail. The run did not report time to first usable title. The [cloud replay](../validation/baselines/health-pass-WP16-cloud-baseline.md) missed 232 requests and cannot establish equivalent output.

This is a code and evidence review. No fresh benchmark or fault injection was run. Section 6 separates concrete code paths from performance hypotheses. Reproduce the risks against the current build before changing them.

## 3. Proposed decisions and success measures

- **D1. Reliability is a release condition.** Every supplied file must have an explained outcome. Verify individual identities, histories, saved edits, relationships, artwork and file contents. Equal totals alone can hide a lost title and an extra copy.
- **D2. Measure the wait people experience.** Time from a completed copy to first processing and to the saved Ready mark. For a folder already on disk, start the clock at scan request or Engine activation. Check actual visibility on a sample. Report first, median, 95th percentile and last eligible title, by media type.
- **D3. Measure full completion separately.** Track registration, first empty identity queue, last required operation and final settlement. Report every outstanding wait, failure, review and exclusion separately. Keep the same expected titles across comparisons so a missing or slower title cannot improve the result.
- **D4. Set provisional speed goals.** Against a fresh same-machine baseline, aim for 25% lower 95th-percentile time to Ready on the mixed replay, 50% less time to first Ready on the large scan, and 30% less time for unchanged rescans. Keep the five-second small-file goal in change 4. Require no more than 10% regression in any lane, required completion time, total settlement, peak memory or Dashboard response time under comparable load. Confirm variability in WP1 before setting release thresholds.
- **D5. Compare the two components separately and together.** For a fixed set of titles, compare lookup time, actual outside requests, bytes transferred and correct matches before and after each change. Require zero temporary failures recorded as definitive misses. Propose a 20% reduction in 95th-percentile Wikidata lookup time on a mixed slow-and-fast test, with no increase in requests on the healthy run. Report its effect on time to Ready separately.

## 4. What people see in Operations

Keep the existing group view, Ready history and provider waits. An empty scan adds nothing to history. A group stays active across a restart while required work remains. If one file is damaged, explain that file's outcome and continue with its neighbours. Preserve the current rules for unmatched items, permission boundaries and already visible titles during refresh. Never count an unavailable source as an empty library. For a temporary Wikidata failure, use the existing provider wait with its next attempt when known. A genuine missing match follows the existing retail or review decision. Keep optional enrichment separate from required work.

## 5. Data and compatibility

Reuse existing file operations, identity jobs, the Import journal, the hash cache and stored Ready times. Add only the recovery information missing from those records. Keep file paths, provider payloads and private titles out of performance measurements. Any new stored fields need an additive, backwards-compatible upgrade with tests against an existing library.

Keep the lookup outcome, safe failure category and next eligible retry time with the affected work where needed. Existing no-match records alone cannot prove a previous outage. Only retry historic cases with corroborating evidence or an explicit rematch. Preserve manual decisions.

## 6. Technical work packages

**Sequence.** WP1 measures both repositories. WP2–WP5 protect Library state. Start WP5A with a failing cross-repository test in WP1, then integrate with WP5 recovery. WP5B protects shared data. WP6–WP8 improve the Engine. Prioritise WP8A alongside those changes when traces show Wikidata waits. WP9 validates the package pair in the Engine. Each change must be independently reviewable and reversible.

### Implementation model and effort

Use the first two columns to find each phase and its work packages. The model and reasoning effort apply to the implementation and its focused tests. Package dependencies still determine when work can start. Run WP5A's initial reproduction under WP1, then use the WP5A setting for the fix.

| Phase | Work package | Model | Effort | Reason for the choice |
|---|---|---|---|---|
| 1. Establish the baseline | WP1 · Measurements and replay | `gpt-6.2-sol` | `medium` | Extend the existing harness and check timing and file accounting across both builds. |
| 2. Protect existing records | WP2 · Moves and cleanup | `gpt-6.3-astra` | `medium` | Trace every path that can remove a record or file when discovery is incomplete. |
| 2. Protect existing records | WP3 · Intake and refresh | `gpt-6.3-astra` | `medium` | Check recovery at each handoff between file changes, database writes and job creation. |
| 3. Make recovery reliable | WP4 · Duplicate handling | `gpt-6.2-sol` | `medium` | A controlled three-caller test can isolate lock ownership and cancellation. |
| 3. Make recovery reliable | WP5 · Job leases and restarts | `gpt-6.3-astra` | `high` | Reason through late writers, expired leases and crash recovery across workers. |
| 3. Make recovery reliable | WP5A · Wikidata failure handling | `gpt-6.3-astra` | `high` | Follow partial results, retry deadlines and cancellation through both repositories to durable state. |
| 3. Make recovery reliable | WP5B · Cache and identity accuracy | `gpt-6.2-sol` | `medium` | Test expiry, namesakes and incomplete series independently with deterministic fixtures. |
| 4. Start stable files promptly | WP6 · Watcher and polling | `gpt-6.2-sol` | `medium` | Use controlled timing tests to check active copies, missed events and recovery. |
| 5. Stream large scans | WP7 · Bounded discovery | `gpt-6.2-sol` | `medium` | Compare small changes to paging and queue limits against WP1 measurements. |
| 6. Reduce lookup delays | WP8 · Engine scheduling | `gpt-6.2-sol` | `medium` | Let the measured bottleneck select one experiment at a time. |
| 6. Reduce lookup delays | WP8A · Wikidata concurrency | `gpt-6.3-astra` | `medium` | Coordinate ordering, shared requests and partial completion across package and Engine. |
| 7. Verify and release | WP9 · Compatibility, regression and rollback | `gpt-6.2-sol` | `low` | Run scripted comparisons and report differences. Route failures back to the owning package before release. |

**Keep implementation fast and token use proportionate.**

- Start with the relevant package, its linked code, the acceptance test and the last measured result. Reuse setup and fixtures across adjacent packages. Keep WP5 and WP5A together while tracing retry ownership. Avoid reloading both repositories on every change.
- Run builds, comparisons and repeated test cases with scripts. Retain full logs under ignored `.tmp/` and pass on only changed metrics, failing assertions, relevant stack frames and evidence paths. Run focused tests during implementation and keep the complete WP9 checks.
- If a focused reproduction and one attempted fix leave a race, data-loss risk or conflicting cross-repository outcome unresolved, use `gpt-6.3-astra` at `high` for that issue only. If already at `high`, isolate the failing sequence before spending more tokens. Resume the table setting once the regression test passes.
- At each phase boundary record the actual model, effort, elapsed time, available token counts, reruns and test result. Compare total time and tokens through a passing result, including rework. These assignments are starting choices. No measured model speedup or token saving is assumed.

### Ownership and current configuration

| Owner | Responsibility |
|---|---|
| Tuvima Library | File intake, durable jobs and leases, retry dates across restarts, provider policy, candidate acceptance, saved metadata, shelf assignment, Ready and Operations. WP2–WP8 without a letter belong here. |
| Tuvima.Wikidata | External lookup and scoring, response validation, typed results, cancellation, short HTTP retries, host limits, shared entity fetches and diagnostics. Keep the core independent of Engine storage and scheduling. |
| Joint | WP1, WP5A, WP5B, WP8A and WP9 specify what crosses the package boundary and how to test it. Wikidata links below point to the inspected revision. |

At review, [central package versions](../../Directory.Packages.props) pinned both packages at 3.13.0, matching the reviewed [core](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Tuvima.Wikidata.csproj#L11) and [ASP.NET Core](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata.AspNetCore/Tuvima.Wikidata.AspNetCore.csproj#L11) projects. The implementation now pins both packages at 3.14.0. The Engine build uses the binaries from the public NuGet feed.

[Engine registration](../../src/MediaEngine.Api/DependencyInjection/TuvimaProviderServiceCollectionExtensions.cs#L296) builds one reconciler with a named HTTP client and disables the standard app resilience handler. It supplies a 24-hour response cache, 400 ms entity collection window and maximum batch size of 50. Wikidata and Wikipedia allow three concurrent requests and three starts per second per host, Commons two of each. The [package defaults](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/WikidataReconcilerOptions.cs#L36) include a 30-second attempt timeout and three retries. Keep these as the control. Do not add a second transport retry handler or raise host limits.

### WP1 — Establish a trustworthy baseline

**All changes · Joint · First**

Extend [the isolated runner](../../tools/Run-IngestionBaseline.ps1), [export](../../src/MediaEngine.Api/DevSupport/BaselineExport.cs) and [settle checks](../../src/MediaEngine.Api/DevSupport/BaselineWait.cs). Keep its per-input accounting. Add a timed live-drop mode and record first transitions from the Engine, including `works.ready_at`. The existing export measures registration to identification. The [comparer](../../src/MediaEngine.Api/DevSupport/BaselineCompare.cs) reports timing differences without failing on them, so add a separate speed check.

- Record scan start, first enqueue, file stability, first worker start, registration, queue wait and execution by stage, provider waits, placement, artwork, Ready and final required work. For the last open operation capture kind, age, owning worker, retry due time and last progress. Use existing SQLite write wait/hold measurements plus bytes read, cache hits, provider calls, memory and Dashboard latency.
- Use isolated temporary stores and immutable inputs. Pin build, settings, provider answers, hardware, cache state and competing View/AI load. Include 100 separate small arrivals, a mixed catalogue with comics, a large scan of at least 10,000 eligible paths, a warm rescan, and a throttled provider. Keep real transfers separate from generated fixtures.
- **Joint instrumentation.** Use [WikidataDiagnostics.GetSnapshot](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/WikidataDiagnostics.cs#L69) deltas for requests per host and endpoint, cache hits, coalesced calls, batch sizes, throttling, retries and failures. Separate Engine queue time, package batch wait, host wait, network attempts, backoff, scoring and final persistence. The [HTTP timer](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Internal/ResilientHttpClient.cs#L204) starts before the limiter, so do not add throttled time twice. Use opaque job correlation keys and count a shared request once. Report shared counters at run level under concurrency. Omit raw URLs, failure text and search terms.

Reuse [recorded entity regrouping](../../src/MediaEngine.Api/DevSupport/ProviderAnswerStore.cs#L296) for equivalent request shapes. Add deterministic fake HTTP sequences for failures and latency, since ordinary replay cannot establish real network performance. Cover cold caches, warm caches and restart with the same database. Measure first and last resolution in a group, per-title and per-100-job request counts and the time from each successful answer to its durable update.

**Pass** when two unchanged replays of the same recording agree per item with zero missing answers. Compare at least three paired runs per scenario, alternating builds. Publish medians, ranges and per-type sample sizes. Use live runs to validate actual provider delays. Report inconclusive differences if noise exceeds the gain.

### WP2 — Preserve moved titles before cleanup

**Changes 1, 5 · Complex · After WP1**

[IngestionEngine.cs](../../src/MediaEngine.Ingestion/IngestionEngine.cs#L120) reconciles before discovery. [LibraryReconciliationService.cs](../../src/MediaEngine.Application/Pipeline/LibraryReconciliationService.cs#L196) can remove claims, canonical values, the asset and nearby `library.xml` files before [DuplicateFileHandler.cs](../../src/MediaEngine.Ingestion/Pipeline/Parts/DuplicateFileHandler.cs#L57) can follow a move. [AssetMissingFileGuard.cs](../../src/MediaEngine.Ingestion/Services/AssetMissingFileGuard.cs#L45) checks source availability, but a reachable root does not prove access to every child.

Split detection from removal. Recover Import filings first. Retain suspect records while matching arrivals across applicable roots. Require successful enumeration **and resolution of potential move candidates**, including queued work, before destructive cleanup. Recheck the original, move journal, source policy and asset version immediately before acting. Defer on access errors, incomplete scans or ambiguous matches. Require explicit mutation permission and ownership for sidecar and directory cleanup. Apply the same safeguards to scheduled and manual reconciliation. Keep genuinely deleted items eligible for eventual cleanup.

**Pass** a full stop → move → start test with real temporary SQLite and folders, preserving the asset ID, edits, progress, history and library association. Include denied subfolders, disconnected shares, interrupted moves, missing originals, an actual deletion and a read-only source containing sidecars. Extend [move intake](../../tests/MediaEngine.Ingestion.Tests/MovedFileIntakeTests.cs) and [reconciliation](../../tests/MediaEngine.Api.Tests/LibraryReconciliationMoveTests.cs) together.

### WP3 — Make intake and refresh recoverable

**Changes 2, 3 · Complex · After WP1**

[ExistingAssetRefresher.cs](../../src/MediaEngine.Ingestion/Pipeline/Parts/ExistingAssetRefresher.cs#L67) returns false on corruption or an exception. In [HashDedupeStage.cs](../../src/MediaEngine.Ingestion/Pipeline/Stages/HashDedupeStage.cs#L136), a changed file with an existing job can still reach success. [IntakeDecider.cs](../../src/MediaEngine.Ingestion/Services/IntakeDecider.cs#L89) then skips that version. [IngestionOperations.cs](../../src/MediaEngine.Ingestion/Pipeline/Parts/IngestionOperations.cs#L75) also returns null both on a tracking failure and for deliberately private work.

- Distinguish success, retryable failure, confirmed bad input and conflicting hashes. Keep the prior good metadata until replacement claims, hash and required identity handoff are committed or durably recoverable. Avoid file moves on failed refresh. Reconsider previously misreported versions through a targeted consistency check.
- Distinguish private bypass from failed persistence. On failure, defer mutations and retry. Keep best-effort notifications separate. Ensure a retry due on an already tracked file can run even when size and time are unchanged. Preserve the existing missing-job repair.
- [Watcher flush](../../src/MediaEngine.Ingestion/Pipeline/Parts/IngestionEventIntake.cs#L135) clears the snapshot before processing it. Return unhandled paths for retry on error, including their in-memory fingerprints. On shutdown stop producers, finish or checkpoint accepted work, drain consumers in order and resume remaining work after restart.

**Pass** injected failures before and after each handoff, including a temporary database error, corrupt replacement, crash after registration and shutdown with a full queue. Each version has one effective outcome. No false success, duplicate job, lost direct intake or exposed Vault row.

### WP4 — Serialise duplicate handling safely

**Change 2 · Standard · After WP1**

[HashDedupeStage.cs](../../src/MediaEngine.Ingestion/Pipeline/Stages/HashDedupeStage.cs#L104) saves the semaphore before waiting. [Pipeline cleanup](../../src/MediaEngine.Ingestion/Pipeline/Parts/IngestionCandidatePipeline.cs#L153) releases and [removes it](../../src/MediaEngine.Ingestion/ConcurrencyGuard.cs#L87) even if another waiter still references it. A cancelled waiter can release a lock it never acquired. A third caller can obtain a different lock for the same hash.

Use a disposable keyed lease returned only after acquisition. Count owners and waiters atomically through cancellation and eviction. Remove per-candidate dictionary sweeps for these leases. Keep database uniqueness and full-byte verification before any duplicate deletion. Keep quick fingerprints for ordinary discovery.

**Pass** a controlled three-caller race with a cancelled waiter and concurrent cleanup, then a duplicate storm. Assert one active critical section per hash, one logical registration, correct copy policy, no leaked keys and parallel progress for different hashes.

### WP5 — Resume identity work without waiting out old leases

**Changes 3, 6 · Complex · After WP1**

[BridgeBatchPoller.cs](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeBatchPoller.cs#L49) reserves work for up to 60 minutes before it enters the searching state. [Startup recovery](../../src/MediaEngine.Storage/IdentityJobRepository.cs#L712) resets four intermediate states. A crash between reservation and transition can leave an earlier state reserved until expiry. [Periodic recovery](../../src/MediaEngine.Storage/IdentityJobRepository.cs#L680) can fail stale work after five total attempts even though [normal retry policy](../../src/MediaEngine.Providers/Workers/IdentityJobRetryPolicy.cs) distinguishes transient and permanent outcomes. These are possible failure paths, not an attribution of the historical 75-minute run.

Give each reservation a unique owner generation. Recover abandoned reservations in both pre-transition and intermediate states, retain review intent and future retry dates, and reject late writes from a superseded worker. Renew valid long work. Retry a failed startup sweep. Reuse existing outcome-based retry limits, preserving bounded handling for consistently bad inputs. Avoid spending the permanent-failure allowance on an outage.

**Pass** crash tests before and after each transition, including leased and unleased work, a slow live worker, a late result, a pending review and repeated temporary failures. On restart, eligible jobs return on the first pass without waiting for the old lease. Revise the current [attempt-limit test](../../tests/MediaEngine.Storage.Tests/RepositoryTests.cs#L1709) to distinguish true exhaustion from interruption.

### WP5A — Preserve lookup outcomes from HTTP to the saved job

**Changes 3, 6, 7 · Joint · Complex · Reproduce in WP1, integrate with WP5**

**Two places lose the reason for failure.** In [BridgeResolutionService](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Services/BridgeResolutionService.cs#L536), a provider exception during title fallback becomes a diagnostic and an empty list. Without an earlier identifier error, the package can return `NotFound`. Even when the package returns [status and failure kind](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/BridgeResolutionResult.cs), the [Library adapter](../../src/MediaEngine.Providers/Adapters/Internals/ReconciliationAdapter.BridgeResolution.cs#L448) omits both from unresolved results. It also catches a stream failure and can return an empty dictionary. The [batch resolver](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeBatchResolver.cs#L60) skips unresolved results. Without another accepted match the [finalizer](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeJobFinalizer.cs#L200) can persist `QidNoMatch`.

| Outcome | Tuvima.Wikidata | Tuvima Library |
|---|---|---|
| Successful match | Return candidate, scope, evidence and correlation key. | Apply existing acceptance and rejection rules. Commit once for the current lease. |
| Definitive miss | Return no-match only after permitted searches complete. | Keep retail identity and finalise local or provider shelves. Never require a Wikidata identifier for Ready. |
| Throttling, timeout, temporary provider error | Retain the failure category and retry time, including title-only fallback and shared entity fetches. | Persist the next due time, release capacity and retry only affected work. Avoid weaker rematches during outages. |
| Ambiguity, invalid request, malformed response or rejection | Distinguish uncertain candidates, invalid inputs and provider errors. | Use the existing review rule for identity uncertainty. Bound retries for malformed data. Record permanent configuration errors for administrators. |
| Cancellation, missing response key or interrupted stream | Propagate cancellation and preserve completed keyed results. | Resume unfinished work under WP5. Keep intentional lookup skips distinct. Never infer a negative answer from an absent result. |

**Retry ownership.** The [HTTP client](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Internal/ResilientHttpClient.cs#L427) honours `Retry-After` during retries, but the [exception](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/WikidataProviderException.cs) and bridge result do not expose that deadline. Add optional retry metadata without breaking existing callers. Bound short retries within one elapsed budget including limiter waits. Return a long wait to the Engine for durable scheduling. Respect the host cooldown across concurrent calls and restart. [PersonReconciliationService](../../src/MediaEngine.Providers/Services/PersonReconciliationService.cs#L415) can repeat the whole search three times on any non-cancellation exception, on top of package retries. Remove overlapping retries once the durable caller handles typed failures. Preserve standalone package behaviour by default.

**Pass** identical outcomes through [single](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeSingleJobResolver.cs#L198) and batch paths. Script a match, a true miss, a 429 with both forms of retry time, 503, delayed body, invalid JSON, title-only outage and cancellation in mixed groups. Verify no premature retry, no false no-match or review, no duplicate writes and no repeated successful siblings. Stop after saving a wait and restart. A result arriving after the [finalisation watchdog](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeBatchFinisher.cs#L179) expires cannot overwrite its replacement.

### WP5B — Keep cached answers and relationships accurate

**Changes 7, 8 · Joint · Complex · After WP1 and the WP5A outcome contract**

- **Expiry.** [DurableWikidataResponseCache](../../src/MediaEngine.Providers/Services/DurableWikidataResponseCache.cs#L67) gives a database hit a fresh hour in memory. The [store](../../src/MediaEngine.Storage/ProviderResponseCacheRepository.cs#L35) checks expiry but returns no remaining lifetime. Carry the expiry through memory promotion and test the [entity cache](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Internal/EntityMemory.cs) too. Use a fake clock near expiry. A valid negative answer can expire normally. A transport failure must never become a cached miss.
- **People.** [PersonsService](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Services/PersonsService.cs#L98) can rank namesakes using the work title. The Engine's [six-hour person memo](../../src/MediaEngine.Providers/Services/PersonReconciliationService.cs#L105) keys some decisions by name, role and language. Test different title hints in both orders. Share raw candidates where safe, then evaluate work-specific evidence for each credit. Preserve pseudonyms, contributor order and existing confidence thresholds.
- **Series.** [SeriesManifestService](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Services/SeriesManifestService.cs#L691) distinguishes partial, truncated, empty and complete results. At [manifest hydration](../../src/MediaEngine.Providers/Services/WikidataSeriesManifestHydrationService.cs#L171), verify completeness before replacing good membership or displaying totals. Preserve source ordinals including decimals, membership scopes, named missing items and issue-level artwork. Confirm a later complete revision can remove obsolete members.

**Pass** cold, warm and restarted runs with near-expiry answers, identical names, translated titles, partial series responses, no Wikipedia article and a cancelled shared request. Assert identical accepted identifiers, work/edition links and local artwork. A fresh complete response may legitimately change the result. Document each intended change against the fixture.

### WP6 — Start stable files promptly and keep the fallback running

**Changes 4, 5 · Complex · After WP2–WP5**

[Event intake](../../src/MediaEngine.Ingestion/Pipeline/Parts/IngestionEventIntake.cs#L97) restarts one [30-second quiet timer](../../src/MediaEngine.Ingestion/Models/IngestionOptions.cs#L309) on each newly accepted path. [DebounceQueue.cs](../../src/MediaEngine.Ingestion/DebounceQueue.cs#L180) then waits [two seconds](../../src/MediaEngine.Ingestion/Models/DebounceOptions.cs#L16) and probes the file. Continuous distinct arrivals can keep postponing the first one. [Intake state](../../src/MediaEngine.Ingestion/Pipeline/Parts/IngestionIntakeState.cs#L24) can also suppress a changed version while the path is active.

Replace global silence with short bounded flushes and a maximum age for each pending path. Coalesce repeats while retaining a newer version for another pass. Require stable size and time across observations plus the lock probe. Recheck after reading and before any mutation. If the version changes, supersede the old operation explicitly so its original size-and-time key cannot leave an open job. Retry on change. Allow longer settling on network storage and retain group-specific holds for incomplete recordings. Test writers that permit concurrent reads and pause mid-copy.

Protect the entire [poll cycle](../../src/MediaEngine.Ingestion/Pipeline/Parts/FolderScanner.cs#L237) against transient errors, including loading known paths before the per-folder catch. Isolate directory failures, retry with backoff and signal a missed sweep. Keep watcher overflow recovery. Align scan, debounce, cache and durable key comparisons on case-sensitive storage, including legacy key lookup.

**Pass** change 4 under ongoing arrivals, a same-path edit while busy, case-distinct files, locked files, watcher overflow and a failed poll followed by a missed event. The next healthy sweep recovers it without restart. A partial scan never authorises deletion.

### WP7 — Stream large scans with bounded memory

**Change 5 · Complex · After WP6 and measured scan delay**

[FolderScanner.cs](../../src/MediaEngine.Ingestion/Pipeline/Parts/FolderScanner.cs#L78) collects new and resumed events across all roots before enqueueing. [IngestionEngine.cs](../../src/MediaEngine.Ingestion/IngestionEngine.cs#L152) starts consuming after the scan returns. The bounded channels do not bound the number of pending settle tasks. Polling also loads every known asset path.

Start the consumer before feeding it. Enumerate in bounded pages, bulk-read tracking and cache facts for each page, and apply the same intake decision as live events. Bound pending probes and queue writers as well as workers. Interleave roots and live arrivals. Retain move protection, exclusions, provider holds, overlapping-root deduplication and inactive-source rules. Verify query plans before adding indexes. Reduce repeated whole-library path reads only if they dominate warm scans.

**Pass** the large-scan and unchanged-scan goals in D4. Show bounded pending tasks as input size grows, zero new identity lookups for unchanged completed files, no starvation of live arrivals, and identical file outcomes across startup, sweep and Scan now.

### WP8 — Remove measured waits after registration

**Change 6 · Library · Complex · After WP5, WP5A and WP1 traces**

[RetailMatchWorker.cs](../../src/MediaEngine.Providers/Workers/RetailMatchWorker.cs#L185) already groups TV and music, isolates comics and awaits all normal work in a poll. A slow group can delay replenishing free capacity. [WorkReadinessService.cs](../../src/MediaEngine.Application/Pipeline/WorkReadinessService.cs#L24) checks changed inputs every two seconds and does a full check every ten minutes. Measure which wait actually affects Ready.

| If the trace shows | First change to test |
|---|---|
| Free capacity while unrelated work waits for a slow group | Refill available slots from the existing fair queue. Preserve TV and album grouping. Honour provider limits, retry dates and cancellation. Signal downstream work after committed results. |
| Repeated identical provider calls | For Wikidata use WP8A. For other providers share equivalent requests within the same credentials, locale and lookup options. Keep per-item matching and provenance. Never cache a timeout as a negative match. |
| Eligible titles waiting for a full readiness sweep | Signal affected work IDs after placement, file or artwork commits. Retain periodic repair and [the canonical Ready rule](../../src/MediaEngine.Storage/WorkReadinessSql.cs). |
| SQLite waits or one long-lived operation dominate | Shorten the measured write transaction or fix that operation's completion and wake-up path. Keep network and file work outside write locks. Recheck durable completion before closing it. |

**Pass** the mixed replay target and a provider outage test. Inject throttling and temporary failures for music. Unaffected lanes stay within 10% of healthy time to Ready. Recovery respects provider limits, preserves matches and shelf placement even without Wikidata, and leaves no unexplained operation. Do not raise global concurrency, relax SQLite durability or weaken Ready checks to hit a target.

### WP8A — Reduce the wait for the first and last Wikidata result

**Changes 6–8 · Joint · Complex · After WP1, WP5A and WP5B**

[Bridge resolution](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Services/BridgeResolutionService.cs#L119) deduplicates identifiers, then awaits each distinct search in sequence. It fetches the combined candidate set before yielding individual results. The [adapter](../../src/MediaEngine.Providers/Adapters/Internals/ReconciliationAdapter.BridgeResolution.cs#L277) collects the whole stream before evaluating candidates. The [finisher](../../src/MediaEngine.Providers/Workers/WikidataBridge/BridgeBatchFinisher.cs#L44) already shares claims by identifier and media type, then finishes jobs sequentially. These barriers can compound. They do not establish the cause of the historical delay.

Run one experiment at a time against WP1. Keep only changes with demonstrated benefit.

1. **Package.** Overlap independent identifier searches with bounded concurrency through the existing [host limiter](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Internal/HostRateLimiter.cs). Compare serial, two and three in flight. Deduplicate by property and normalised value, preserve request order where promised and keep scoring deterministic. Fetch candidates for ready groups in bounded chunks. Test stale IDs, cancellation of one shared waiter and failure in a later chunk.
2. **Engine.** Process completed groups without waiting for unrelated slow requests. Keep dependent album, episode, edition and sibling decisions together until their evidence is complete. Persist candidates with the associated job outcome before acknowledging it. Preserve claim sharing only where file language and scope permit. Compare the package's [built-in text fallback](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Services/BridgeResolutionService.cs#L356) with the [second adapter pass](../../src/MediaEngine.Providers/Adapters/Internals/ReconciliationAdapter.BridgeResolution.cs#L244). Skip a repeated search only when the constraints and coverage are equivalent.
3. **Joint.** Compare 0, 100 and 400 ms [entity windows](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Internal/WikidataEntityFetcher.cs#L122) on single arrivals and sustained imports. Full groups already flush early. Measure requests, bytes and memory with widened fetches on and off. Compare grouped [person searches](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/src/Tuvima.Wikidata/Services/PersonsService.cs#L182) with current calls using the same evidence. Avoid a faster bulk setting that penalises a lone book or changes identity quality.

**Pass** D5 with a slow lookup placed first and last. A fast independent result must reach durable storage before the stalled one finishes. Preserve identifier ranking, rejected choices, album evidence, TV placement, series scope, complete metadata and request limits. If throughput is already limited by host pacing, prioritise fewer redundant calls and retain the simpler scheduler.

### WP9 — Release and rollback

**All changes · Joint · After applicable packages**

1. **Package checks.** Build the Wikidata solution with zero warnings and run `dotnet test --filter "Category!=Integration"`. Extend [HTTP reliability](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/tests/Tuvima.Wikidata.Tests/Phase1HttpReliabilityTests.cs), [bridge contracts](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/tests/Tuvima.Wikidata.Tests/BridgeContractTests.cs), [batch windows](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/tests/Tuvima.Wikidata.Tests/EntityBatchWindowTests.cs) and [series tests](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/tests/Tuvima.Wikidata.Tests/SeriesManifestServiceTests.cs). Validate both packages against the previous public contract. Follow the [release rules](https://github.com/Tuvima/tuvima-wikidata/blob/140968a7199444516396399367bee3966e5ceec8/AGENTS.md#L481) for paired semantic versions, documentation and post-release baseline updates.
2. **Consumer checks.** Pack both candidates with a distinct prerelease version. Use an isolated local feed and package cache for validation, retaining normal NuGet sources for other dependencies. Verify the restored versions and hashes. Exercise [bridge batching](../../tests/MediaEngine.Providers.Tests/BridgeBatchingTests.cs), [cache](../../tests/MediaEngine.Providers.Tests/DurableWikidataResponseCacheTests.cs), person matching and a real Engine run through its registered client. Keep the repository's normal package source configuration unchanged.
3. **Attribute the results.** Compare current Engine with 3.13.0, current Engine with candidate packages, then revised Engine with candidates on identical inputs. Include revised Engine with 3.13.0 where compatible. Report changed outcomes and timing by build pair. Separate deliberate corrections to failed lookup handling from unexpected differences. A missing replay answer invalidates the comparison.
4. **Adoption.** Validate the candidate pair before publication. Once released, update both central pins together and repeat the consumer smoke test using the published packages. Keep the prior compatible Engine and package pair for rollback. Retain deferred jobs and honour existing retry dates on downgrade.

Run focused ingestion, storage, provider, application and API suites, then the full offline suite and WP1 comparisons. Test a restart on an existing store and an empty-store ingest. Verify [the existing health-pass checks](../validation/batch.md) alongside the new metrics. Compare per-file dispositions, work membership, review reasons, retained edits, covers, shelves, playability and source manifests. For the frozen fixture set require 100% of input paths accounted for, zero lost or duplicate logical items, zero unauthorised file changes, zero false completions and zero unexplained differences. Compare actual Ready titles to a fixed expected list. A missing eligible title fails the run even if the remaining titles are faster. Count expected review, intentional exclusion and duplicate outcomes separately. Repeat the crash cases at least ten times per boundary.

Ship recovery fixes separately. Enable scheduling changes independently on test libraries first. If a speed or resource limit fails, revert that scheduling change and remeasure with the safety fixes retained. On a correctness failure, stop affected mutations, retain journals and evidence, and reconcile before resuming. No reset or blind reimport.

## 7. Local acceptance checks

1. On disposable Windows folders and a network share, repeat changes 1–5 with a slow copy, a locked file and a disconnected drive. Verify read-only inputs by comparing names and contents. Repeat case-sensitive tests on Linux.
2. Replay identical provider answers on the same computer, then verify with live providers and the read-only real-media sample. Include a multi-track audiobook, an album, a combined TV episode, a comic and a series without a Wikidata match. Report any provider drift separately.
3. Watch Operations and open titles from the relevant lanes during the run. Confirm an early title works, required work stays visible, no duplicate additions appear after restart, and ordinary users see no private items.
4. During a mixed lookup, throttle Wikidata only. Confirm other providers progress, then restart during the wait. Verify automatic recovery, genuine no-match handling, preserved retail shelves, correct namesakes and no duplicate additions. Use a controlled HTTP fixture for faults. Keep live-provider checks small and within configured limits.

## 8. Risks and boundaries

A paused writer can look finished, especially on a share. Keep conservative source-specific checks where the five-second target would be unsafe. A disconnected source may delay cleanup. Keep the reason visible to administrators and retry once it is accessible. A quick fingerprint is sampled for large files. Where the original is gone and identity evidence conflicts, retain both records for resolution instead of transferring history on a guess. Power-loss durability remains subject to the existing SQLite configuration.

## 9. Implementation evidence on 2026-12-12

### What changed

- **WP1.** The baseline exporter and comparer report elapsed time to the stored Ready mark separately from identification. Re-exporting the original generated sample found 20 files with Ready marks between 15.2 and 263.2 seconds. That run registered 32 catalogue assets and 14 View files. It held 22 inputs for unavailable providers and failed complete input accounting. Keep it as a diagnostic sample.
- **WP2–WP4.** Missing-file cleanup checks for possible moves and incomplete inventory before deleting a record. Failed refreshes stop before successful completion. Duplicate checks share a lease until the last owner or waiter leaves.
- **WP5–WP5B.** Startup recovery releases abandoned reservations and retains review intent and future retry dates. A leased bridge result and its accepted candidate commit together. A superseded reservation cannot commit that result. Rate limits retain the retry time. Cache promotion respects the saved expiration.
- **WP6–WP8A.** A new arrival cannot postpone the first watcher flush. Per-file settling and bounded scan probes protect files still being copied. The fallback retries failed sweeps. Music and non-music bridge groups can finish independently. The package overlaps independent identifiers within the existing host limit.
- **WP9.** [Release 3.14.0](https://github.com/Tuvima/tuvima-wikidata/commit/70ab22840395d484632ee6e279dd8f7572571a02) and [the compatibility baseline](https://github.com/Tuvima/tuvima-wikidata/commit/adbd1c06bf13bdf4b0da7245d794e8d82674347f) are on main. Both package binaries in the separate Debug Engine build matched the public NuGet downloads by SHA-256. Both Wikidata targets passed 304 offline tests each. The Debug solution and the two production apps built without warnings, and 149 focused tests passed.

| Final Library suite | Passed | Skipped | Configuration |
|---|---:|---:|---|
| Ingestion | 848 | 2 | Separate Debug output |
| Storage | 2,533 | 0 | Isolated checkout with shipped configuration |
| Providers | 1,557 | 2 | Separate Debug output |

The storage tests for shipped settings require the original defaults. Four failed in the configured working tree before the isolated rerun. The search-history UI check passed on rerun.

### Search timing

The workload used 15 movie lookup requests with 12 distinct IMDb identifiers and three duplicates. A local HTTP handler returned an empty search response after a fixed delay. Each measurement used a fresh client with caching and retries disabled. The table reports the median of three runs after one warm-up. Each run made 12 requests and returned 15 correct no-match results.

| Simulated latency and request budget | Maximum concurrent requests | 3.13.0 | 3.14.0 |
|---|---:|---:|---:|
| 100 ms, no rate limit | 1 | 1,295 ms | 1,293 ms |
| 100 ms, no rate limit | 2 | 1,299 ms | 651 ms |
| 100 ms, no rate limit | 3 | 1,301 ms | 432 ms |
| 500 ms, Engine limit of three per second | 3 | 6,088 ms | 4,261 ms |

The rate-limited search step took 30% less time. Actual time to Ready also includes file processing, provider availability, enrichment and placement.

### Open acceptance work

Run the matched cold, warm and restart comparisons with complete input coverage. Validate large scans, crash boundaries, provider outages, partial series responses and lease expiry across the remaining worker paths. Check the live Expanse series assertion separately. The [follow-up integration job](https://github.com/Tuvima/tuvima-wikidata/actions/runs/49017786026/job/150772236625) recorded 73 failures amid repeated Wikidata maxlag responses. Local attempts on 3.13.0 and 3.14.0 both encountered maxlag before reaching the assertion. The earlier broad offline run also exposed a Dashboard date assertion that still fails on the local time zone. Avoid inferring overall ingestion speed from the simulated search step.

### Follow-up provider verification

The [metadata and artwork verification report](../reports/2026-12-12-ingestion-implementation.md) separates the original and updated live runs, the recorded replay and the focused checks. Use the per-file report alongside the JSON record. A Ready timestamp and an idle Engine measure different outcomes. Keep the comparison open when a provider answer is missing, a run reaches its budget or other work is waiting for a capability.

## Completion summary

The published package and local Engine changes protect interrupted work and shorten independent lookups. Files still need to settle before ingestion, and the existing Ready rules still apply. Full acceptance remains open until a complete sample demonstrates correct placement, safe recovery and a measured reduction in time to Ready.
