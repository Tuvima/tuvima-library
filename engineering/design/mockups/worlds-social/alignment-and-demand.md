# Local alignment and shared artwork demand

Product proposal · [Worlds in Social](../../../handoffs/world-social-app.md) · [Offline member and staff previews](README.md)

## What people would experience

**Agreed scope.** Reading & Listening Sync runs locally for anyone with matching editions. Steps 2, 3 and 6 work without step 1, a Tuvima account, a subscription or any contribution. AI begins off. Existing navigation and separate resume points still work when the owner declines speech processing. Automatic updates from the shared Worlds catalog remain a Tuvima+ benefit.

1. **Connect a Library (A1).** A Tuvima+ owner enables local World AI on a linked server. Show hardware readiness, pack size, estimated work and the public identifiers used for matching before consent. Leave cloud inference, community submissions and participation in demand counts off by default. A server unable to run this task can still read eligible snapshots and use local editors. Other subscription features are unaffected.
2. **Improve numbered chapters (A2).** In the example Jefferson Mays recording of *Leviathan Wakes*, marker 001 holds the prologue. Preview 002 as Chapter 1 · Holden and 003 as Chapter 2 · Miller. Compare the evidence and apply or restore display names. Preserve file tags, source order and personal labels. A different recording with no prologue needs its own alignment.
3. **Switch between formats (A2).** Add either edition first. Read or listen as soon as it is available. Library connects matching editions and prepares chapter and passage locations in stages. Choose **Continue listening** or **Continue reading** to preview a verified match without waiting for a new speech check. If only the chapter is known, choose **Open chapter** or keep your place while Library checks the passage. Neither position moves until you act. Undo restores the previous position.
4. **Improve the shared record (A3).** A permitted author can review and send a structured suggestion. Staff see the edition, supported label and reference. One thousand users repeating the same model guess supply no independent evidence. Agreement across different recordings can support a shared chapter title while each recording retains its own marker mapping.
5. **Prioritize illustrations (A4).** Staff can compare audience estimates, raise the minimum and inspect blocked requests. Text can ship immediately after ordinary review even when artwork is deferred. A popular series does not justify generating portraits for every minor character.
6. **Keep playback first (A5).** While someone watches a film, saved matches still work. For a missing match, Library can check a short passage during direct playback or a healthy hardware conversion. If software is converting video, show **Waiting for video conversion** with an option to cancel the check. Work can restart while the viewer watches already prepared video. Administrators can see completed chapters, the reason for a pause and the next scheduled scan in Library jobs.

**Acceptance.** Show a disabled local model, working local model, unavailable speech pack, unmatched recording, manual override, rollback and consent withdrawal. An eligible subscriber can sync without contributing. An opted-out server supplies no popularity signal. No viewing or reading activity reaches Social. Below-threshold requests cannot spend even after staff approve evidence. All numbers and player actions in the preview are illustrative.

**Local acceptance.** Disconnect the server from the internet after installing the optional speech pack. Verify a switch in each direction, undo it, and repeat after subscription expiry. An ambiguous match must leave both positions intact. Cancel a scan during playback and confirm that completed locations survive and temporary audio is removed.

## Engineering handoff

### A1 — Library AI and access

Library owns the small local task, with AI off on a fresh install. Require a working local model for new Tuvima+ World synchronization. Check readiness at setup and before work. Pause on disable, failure or loss of authorization. Do not fall back to a metered provider. Use deterministic identity and chapter extraction first, then one bounded local model job for unresolved material. Skip unchanged revisions, yield to playback and support cancellation. Whisper is optional when text and timings suffice. Use short selected windows with explicit audio processing permission and clear temporary files. Keep model weights and execution in Library. Measure time, memory and false matches on supported hardware before advertising a minimum.

### A2 — Edition-specific chapter and position mapping

#### First Engine implementation

Library discovers committed EPUB and MP3, M4A or M4B pairs after insertion and on a periodic reconciliation pass. A matching work QID takes precedence. Without one, an unambiguous base title can nominate files for a speech check. Conflicting known identities or languages remain separate. The worker prepares per-file probe windows without delaying ingestion. Unmarked long recordings get additional searches during the configured transcoding maintenance window. An estimate alone never becomes a match.

Local speech requires both `audio_pack_enabled` and `reading_sync_speech_enabled` in `config/ai.json`, a ready local audio model and FFmpeg. Both switches default off. Leave them off to test structural preparation alone. The temporary word index holds one EPUB revision in memory. SQLite keeps the work queue and matched locations across restarts. A content change invalidates the pair. No transcript is saved.

**Dashboard passage switches.** Open Contents in the reader to see Continue listening when one recording has a checked start on this page. The track name and file time identify the destination. In Chapters, Continue reading pauses playback and opens Contents for confirmation at a checked start up to 60 seconds behind playback. After opening the passage, Contents offers a return to the previous reading position during that reader session. These controls read the local cache only. Missing or ambiguous evidence leaves normal navigation available. The reader checks normalized words against a 32-bit checksum before building a location. Revision 2 replaces earlier cached results during reconciliation and requires local speech permission to rebuild. No saved percentage is transferred.

Use [Test-ReadingSync.ps1](../../../../tools/Test-ReadingSync.ps1) with an authenticated local Engine session and the two asset IDs. The read action returns matching passages for that file. Add `-PositionMs` for a file-relative listening position. A cached sentence returns immediately. An explicit check can refine a broad passage or locate a missing position. Both assets must be available to the active profile. Spine and word offsets are zero-based. The local alignment job requests word times during its existing Whisper pass. The reader gives verified full sentences priority while their audio is playing. A sentence must lie within an unambiguous exact run of at least six words and have ordered, non-overlapping times. Focused checks can recover shorter sentences inside that run. The reader verifies both the short span and six surrounding words including the span using `contextBefore` and `contextCheck`. The optional `isSentence` marker defaults to false for old passage results. Reuse those results until the files change or the administrator explicitly rebuilds the cache. No speech inference runs when switching. The single-use profile and file transfer carries a paused time for an immediate return on the same page within 60 seconds. Selecting words in a verified sentence explicitly chooses its own start. The word offset counts runs of letters and digits in the reading-order document with markup removed, entities decoded and apostrophes elided.

**Prepare matches as you read or listen.** With local speech checks enabled, the server can prepare the next switch in the background. Play an audiobook for a few seconds or leave a page open. A verified match appears in Chapters or Contents. Turning pages or seeking quickly drops obsolete requests. Selecting a sentence or confirming a passage remains your choice. The server never moves your bookmark automatically. Turn off **Prepare matches as you read or listen** in Local AI to keep only scheduled and manual checks.

The Dashboard sends a file time or a section and word number to the local Engine. An EPUB page needs verified anchors on both sides in one recording. Only one hint can wait, for at most 25 seconds. The same worker gives queued manual requests and file preparation priority, skips predictions during video encoding and respects maintenance hours and resource limits. After checking a 24-second excerpt it rests for twice the processing time or five seconds, whichever is longer, before another prediction. A single hint arriving in the last eight seconds of that rest can reserve the slot until processing is allowed. Moving away cancels the wait. Rest time counts toward the same 25-second deadline, and a wake for other work cannot start prediction early. Only completed alignment results enter the shared file cache. No page text, profile or playback history is added to that cache.

For continuous listening, the player initially aims eight seconds ahead. The Engine measures local speech time on complete 24-second focused checks, blending each new sample with three parts of the previous estimate. The next recommended lead is four times this average plus one second, rounded to seconds and bounded to 8–30 seconds. The optional X-Tuvima-Reading-Sync-Lead-Ms response header keeps the prediction response compatible with earlier clients. Only one timing estimate lives in memory on the server.

The player accounts for speed, leaves eight seconds of sentence context around the projected position and never advances its hint more than 30 seconds or into the next recording. The player waits at least 12 seconds between listening hints, increasing that interval to three quarters of the recommended lead on slow servers. A settled page still uses its visible text. The explicit switch always checks the actual pause or selection. Test both a fixed eight-second switch and a switch at the recommended horizon to separate changes in readiness from extra preparation time.

The in-memory EPUB index assigns book-local integer IDs to normalized words. Three-word sequences store the first position inline and allocate a position list only for repeats. A ninth occurrence still disqualifies a sequence from voting. Reader checksums use the normalized words so the compact index works with existing saved anchors.

**On-demand matching.** Pause an audiobook and choose **Find this passage in the ebook** or **Find a closer match** in Chapters. A cached passage stays available. To go the other way, select words in the reader and use **Find this sentence in the audiobook** when verified anchors bracket the selection in one recording. The page search in Contents uses the same evidence rule. An estimate can nominate audio for a check but cannot start playback. Confirm the verified destination separately. Opening either list alone leaves both positions unchanged.

Search normally uses two overlapping 24-second excerpts under the existing speech, scheduling and resource controls. The first starts two to six seconds before the requested time, clipped at zero. The second starts eight seconds earlier. After two misses, a selected word can request one final excerpt halfway between those starts. This gives older cached misses another chance without rebuilding the library. If the last two minutes of a recording have no match, the player can instead check 48 seconds back for closing dialogue. **Earlier passage** labels text that ends before the pause. A direct match takes precedence and the player never offers text starting more than a minute back.

Once a distinctive six-word run establishes a location, exact neighboring words can complete the sentence even when the intervening phrases are too common to locate it independently. A compound word can share a single timing interval. An isolated interior word with zero duration is valid only at a shared boundary between two timed neighbors. Neither case licenses a guess at the sentence edges. Timing beyond the excerpt cannot authorize playback.

The worker prioritizes pending requests even during initial file preparation. The 16-second background checks remain unchanged. English audiobooks prefer Whisper Base English when available. Other languages and unknown language use Whisper Medium.

#### Administration

Server administrators use **AI → Models and hardware** to enable speech separately from installing Whisper. **Only check speech during maintenance** applies the existing Playback maintenance hours to all speech checks, including requests for individual positions. Structural preparation still runs outside the window. **Activity → Library jobs** shows aggregate progress for all libraries and allows pause and resume. Counts describe samples and paired files, never reading progress or whole-book coverage.

The Engine persists `reading_sync_paused` and `reading_sync_maintenance_only` alongside speech consent. Pause preserves the queue and verified matches. Clearing requires a paused, idle worker, confirmation in the Dashboard and administrator access to the Engine. Clearing removes windows and resets preparation without touching the pair identity or profile data. Resume rebuilds the plan and checks only with permission.

#### Prepare the map during ingestion

1. **Capture structure without inference.** Reuse the ingestion inspection for each edition independently. Save the ebook spine, headings and stable reader locations, plus ordered audio files, durations and embedded markers. Match work, language, edition, narrator or recording identity, abridgment and file layout. A title or shared work ID alone is insufficient. Leave ambiguous pairs separate. Reconsider them on a later import or identity correction.
2. **Publish the title and enqueue missing work.** After the catalog transaction commits, reconcile the pair in either arrival order. Never wait for model startup or audio decoding to make a title usable. Recover missed enqueues on startup. Build a local normalized word index with reversible reader locations once per ebook revision. Reuse reliable publisher timing data first. With speech disabled, retain structural navigation and verified results and skip new speech work.
3. **Fill gaps progressively under A5.** Probe chapter openings with local Whisper, retry past credits and match ordered words. Then sample short passages inside long sections and near uncertain transitions. Add samples where estimates disagree. Stop when coverage is sufficient or the job budget is exhausted. Avoid a full transcript. For unmarked recordings, use cumulative word counts to pick search windows, then check both sides of each transition. Show one-sided evidence as approximate. Never rewrite source files or rename embedded tracks automatically.
4. **Reuse deliberate checks.** When a reader requests an uncovered passage, prioritize just that window over routine scans and persist a verified result. Bookmarks and companion links use the same lookup. A saved place can request a check without copying the profile ID, personal note or reason for the request into the shared map.

#### Local cache and lookup rules

| Record | Key and contents | Lifetime |
|---|---|---|
| Edition index | Local edition identity, content fingerprint and extraction version. Store ordered chapter locations or track offsets and a rebuildable word index | Reuse across compatible pairs and file moves. Rebuild changed parts on replacement |
| Pair map | Both edition revisions, ordered track layout and mapping version. Index by ebook location and by track plus time. Save verified spans, chapter links, confidence, provenance and verification method | Persist across restarts. Never reuse a timestamp for a new recording. Keep manual corrections separately |
| Pending work | Pair revision, section or time window, task version and checkpoint. Track attempts, retry eligibility and pause reason | Coalesce duplicate requests. Commit verified evidence and the checkpoint together. Retry inconclusive work only on new evidence, explicit request or bounded retry |

Check access to both editions and current revisions before every lookup and again before applying a result. A current verified span that covers the requested location can resolve in either direction without decoding audio, loading a model or calling a service. A nearby anchor only narrows the search. Never promote interpolation to a verified passage. Offer a separate chapter jump where supported. On a miss, queue a bounded check only with permission. Let the reader cancel, and recheck position and request freshness before offering the result. Never start playback from a delayed job.

On edits, replacement or removal, invalidate dependent spans before serving them. Discard writes from outdated jobs. Recheck overrides against the new revision before reuse. Remove unreferenced indexes and derived maps when their sources are removed. Bound scratch space and index storage, evict rebuildable data first and preserve user edits and progress. Clear temporary audio and transcripts on completion, cancellation and crash recovery. Keep all indexes and exact positions local.

Support multiple tracks per section and multiple sections per file. Test a single story split across two tracks, a chapter split before the next numbered chapter, separate credits and an unmarked recording. For a listening position, match a short nearby excerpt to a unique passage. For a reading position, estimate the time between reliable anchors and check nearby narration before offering a jump. A percentage or semantic similarity alone cannot confirm a switch. Require consistent ordering and local text evidence. Reject repeated or conflicting passages. No generative model is required.

Reuse verified anchors for profile-authorized bookmarks and companion links. Keep personal positions separate from reusable edition evidence. Revalidate affected anchors after changes to either edition. Treat an abridgment or different narration as a separate mapping.

Separate prologues, end matter and navigation from story chapters. Preserve source markers and align sequences with gaps. Never infer a narrator, chapter name or exact time from marker numbers. Prefer applicable manual overrides.

Map a passage identifier to a track-relative offset and a bounded support span. Distinguish chapter-only, candidate passage and confirmed passage. Resolve the newest deliberate position per profile and reject stale updates from another device. Preview before switching. Record the destination progress only on confirmed playback or reading. Preserve an undo point. Rewinding is not an instruction to overwrite another edition silently. No automatic book-to-TV alignment.

### A3 — Private processing and community aggregation

A connected server sends the public work and edition identifiers needed for synchronization, locale and known revision. Separate contribution consent covers a fresh allowlisted packet of eligible claims, approved source identifiers and revisions, scope, model-assisted flag and rights basis. Extend the launch schema for chapter ordinals only after source and format review. No transcript, ebook excerpt, private note, progress, raw media hash, exact cue time or personal bookmark. The member JSON contains text facts only.

Social groups equivalent facts by work and recording-specific assertions by edition. Keep source lineage and collapse retries, aliases and common upstream evidence. Quarantine conflicts, require qualified reviewers for new facts and publish corrections under the existing review policy. Keep private positions on the home server. Tuvima ID handles benefit eligibility independently of model output or editing credit.

### A4 — Demand gate and budget

**Proposed pilot values** are 100 distinct participating Library servers over 90 days and a minimum reporting floor of 10. These are tunable examples. The mock counts are synthetic. Count opt-in installations with a verified public work match. Collapse duplicate files, profiles, editions and reruns on the same installation. Count a World once per server. For each requested entity require the same minimum on the union of directly supporting works in its continuity. Never sum title totals. A film World supported by few installations gets normal text and a fallback. No automatic exception for subscribers or staff.

Keep counting consent separate from matching and contribution. Do not repurpose access logs. Send only a scoped public subject key and a rotating subject-specific deduplication proof under a separately reviewed protocol. Do not store account-to-library inventories. Limit retention to the counting window, support withdrawal, restrict staff to aggregates and suppress small cohorts. Rate-limit forged signals and defer the feature until privacy and abuse tests pass. Treat absent data as ineligible for generation, not proof of unpopularity.

Recheck demand, missing eligible art, rights, evidence, job deduplication and available budget immediately before dispatch and retries. Prioritize a shared banner or commonly encountered entry over marginal additions. Limit concurrent jobs per World. Eligibility permits review only. Reuse accepted art until a material change or withdrawal requires review. A dip in reach does not delete an approved asset. No recurring regeneration schedule.

### A5 — Scheduling and release checks

Start trials with one below-normal-priority worker using at most two CPU threads. Check the cache first in every state. The table governs new processing only. Apply the most restrictive active condition across playback and managed encodes. Consent, permissions and administrator pause always apply.

| Server state | Routine preparation | Requested passage missing from cache |
|---|---|---|
| Idle or scheduled quiet period | Process new pairs. Use quiet periods for existing libraries, extensive gap filling and unmarked books | Run next |
| Healthy direct play, remux or prepared segments only | Allow bounded work | Prioritize over scans |
| One confirmed hardware video encode | Allow one short window at a time only with measured headroom | Run first if healthy, otherwise wait |
| Software video encode, hardware fallback or unknown active encoder | Pause | Offer cached chapter navigation and queue the exact check |
| Multiple simultaneous video encodes, buffering, sustained CPU pressure or low memory | Pause even during maintenance | Wait for recovery or cancel |

The existing [transcode activity signal](../../../../src/MediaEngine.Application/Playback/TranscodeActivitySignal.cs) includes recent HLS reads. Keep that behavior for existing consumers. For alignment expose a read-only snapshot of actual running encodes from [adaptive playback](../../../../src/MediaEngine.Application/Playback/AdaptiveHlsService.cs) and [managed jobs](../../../../src/MediaEngine.Application/Playback/EncodeQueueService.cs). Count active conversions once, excluding queued jobs and segment delivery. Use the encoder actually running after fallback. Configuration or the presence of a GPU cannot establish headroom. Check CPU, memory, playback buffer and delivery progress, including CPU filters and subtitle burn-in. Defer uncertain hardware cases until reliable signals are available.

Recheck on job start, seek, encoder change, exit and before each window. Stop dispatch immediately when blocked. Cancel ongoing work if playback is at risk, otherwise checkpoint at the next short boundary. Release model memory under pressure. Resume once after sustained recovery, even while prepared segments are served. A new seek can close the gate again. Restore eligible work after restart, honor quiet hours for bulk jobs and avoid replaying completed windows. Expose schedule, progress, pause reason, resume and cancellation in Library jobs. Keep titles and private locations out of shared diagnostics.

#### Verification and evidence

Test cold and warm lookups in both directions, reversed arrival order, duplicate ingestion, permission withdrawal, changed recordings, deleted files, stale writes and restart mid-window. Instrument cache hits, model starts, windows decoded, wait duration, peak memory and false jumps. Require zero model starts and zero decoded windows for verified hits. Simulate hardware fallback, a second stream, a seek that reopens conversion and continued segment reads after encoder exit. Verify no new work during a block and no duplicate jobs on recovery.

In a four-pair local trial, 102 of 102 sampled clips matched the surrounding text and 94 matched the reference paragraph. Audio verification brought 39 of 40 reverse seeks within five seconds, up from 12. One stayed unresolved. The reference was a longer Whisper pass over overlapping audio. Validate independently with hand-timed fixtures including mismatched editions before setting confidence thresholds.

Two simultaneous loopback streams on a Ryzen 7 9800X3D met measured steady playback deadlines during roughly nine minutes of processing. Peak worker memory was 722 MiB. The 95th percentile random seek increased from 21 to 30 ms. This trial used staged files, a looping video excerpt and a separate worker.

In a separate 90-second HEVC to 480p software H.264 trial, all six verified runs kept up with the simulated HLS playback clock. With four CPU threads, delivery took 8.58 seconds alone and 10.44 seconds with alignment. The first eight-second passage lookup rose from 0.48 to 2.71 seconds. With two threads, the lookup took 27.56 seconds and outlasted the 24.58-second delivery run. These observations support deferring work even when playback appears smooth. Host load varied. CPU affinity on a Ryzen does not predict N100 performance.

Before fixing defaults, repeat on actual low-power hardware with software encoding and hardware acceleration such as Quick Sync. Include network storage, real players, multiple streams and forced fallback. Compare startup, stalls, seek latency, lookup latency, memory and recovery against playback alone. Keep hardware concurrency conservative until measured.

## Completion summary

Library will prepare chapter and passage matches as books arrive. Readers can use saved matches offline during a film. Missing checks wait when video needs the server, then resume without losing completed work. An uncertain location leaves both places saved.

A small local model helps align chapters and supporting facts. Contributors decide which eligible findings to share. Staff can review the same structured records and concentrate illustration spending on subjects with demonstrated demand.
