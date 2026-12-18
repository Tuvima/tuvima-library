# Local alignment and shared artwork demand

Product proposal · [Worlds in Social](../../../handoffs/world-social-app.md) · [Offline member and staff previews](README.md)

## What people would experience

**Agreed scope.** Reading & Listening Sync runs locally for anyone with matching editions. Steps 2, 3 and 6 work without step 1, a Tuvima account, a subscription or any contribution. AI begins off. Existing navigation and separate resume points still work when the owner declines speech processing. Automatic updates from the shared Worlds catalog remain a Tuvima+ benefit.

1. **Connect a Library (A1).** A Tuvima+ owner enables local World AI on a linked server. Show hardware readiness, pack size, estimated work and the public identifiers used for matching before consent. Leave cloud inference, community submissions and participation in demand counts off by default. A server unable to run this task can still read eligible snapshots and use local editors. Other subscription features are unaffected.
2. **Improve numbered chapters (A2).** In the example Jefferson Mays recording of *Leviathan Wakes*, marker 001 holds the prologue. Preview 002 as Chapter 1 · Holden and 003 as Chapter 2 · Miller. Compare the evidence and apply or restore display names. Preserve file tags, source order and personal labels. A different recording with no prologue needs its own alignment.
3. **Switch between formats (A2).** Preview a nearby match without moving either saved position. After verifying the opening passage, choose **Continue listening** from the ebook or **Continue reading** from the audiobook. Return to the prior position if the match is wrong. Do not transfer a percentage between formats. No verified match means separate resume points.
4. **Improve the shared record (A3).** A permitted author can review and send a structured suggestion. Staff see the edition, supported label and reference. One thousand users repeating the same model guess supply no independent evidence. Agreement across different recordings can support a shared chapter title while each recording retains its own marker mapping.
5. **Prioritize illustrations (A4).** Staff can compare audience estimates, raise the minimum and inspect blocked requests. Text can ship immediately after ordinary review even when artwork is deferred. A popular series does not justify generating portraits for every minor character.
6. **Keep playback first (A5).** While someone watches a direct stream, another reader can request a switch. Library checks that passage before continuing routine scans. If the server starts transcoding or runs short of resources, background work pauses. The administrator can schedule large scans in Library jobs and resume them without starting over.

**Acceptance.** Show a disabled local model, working local model, unavailable speech pack, unmatched recording, manual override, rollback and consent withdrawal. An eligible subscriber can sync without contributing. An opted-out server supplies no popularity signal. No viewing or reading activity reaches Social. Below-threshold requests cannot spend even after staff approve evidence. All numbers and player actions in the preview are illustrative.

**Local acceptance.** Disconnect the server from the internet after installing the optional speech pack. Verify a switch in each direction, undo it, and repeat after subscription expiry. An ambiguous match must leave both positions intact. Cancel a scan during playback and confirm that completed locations survive and temporary audio is removed.

## Engineering handoff

### A1 — Library AI and access

Library owns the small local task, with AI off on a fresh install. Require a working local model for new Tuvima+ World synchronization. Check readiness at setup and before work. Pause on disable, failure or loss of authorization. Do not fall back to a metered provider. Use deterministic identity and chapter extraction first, then one bounded local model job for unresolved material. Skip unchanged revisions, yield to playback and support cancellation. Whisper is optional when text and timings suffice. Use short selected windows with explicit audio processing permission and clear temporary files. Keep model weights and execution in Library. Measure time, memory and false matches on supported hardware before advertising a minimum.

### A2 — Edition-specific chapter and position mapping

At ingestion, extract the ebook spine, headings and normalized words with a reversible mapping to reader locations. Index embedded markers and file boundaries independently. When authorized, sample openings with local Whisper and match ordered words against the ebook. Retry past introductory material. For unmarked recordings, use cumulative word counts to select probe windows, then check both sides of each transition. Show a one-sided result as approximate. Keep a separate navigation layer. Never rewrite source files or rename embedded tracks automatically.

Support multiple tracks per section and multiple sections per file. Test a single story split across two tracks, a chapter split before the next numbered chapter, separate credits and an unmarked recording. For a listening position, match a short nearby excerpt to a unique passage. For a reading position, estimate the time between reliable anchors and check nearby narration before offering a jump. A percentage or semantic similarity alone cannot confirm a switch. Require consistent ordering and local text evidence. Reject repeated or conflicting passages. No generative model is required.

Reuse verified anchors for profile-authorized bookmarks and companion links. Keep personal positions separate from reusable edition evidence. Revalidate affected anchors after changes to either edition. Treat an abridgment or different narration as a separate mapping.

Resolve work, language, ebook edition, recording, abridgment and file layout before comparing ordered sections. Separate prologues, end matter and navigation from story chapters. Preserve source markers and align sequences with gaps, allowing split and combined tracks. Word count versus recording duration can rank candidates. Confirm boundaries with permitted headings and local speech matches. Never infer a narrator, chapter name or exact time from marker numbers. Persist display overlays with provenance and invalidation when the file changes. Prefer manual overrides.

Map a passage identifier to a track-relative offset and a bounded support span. Distinguish chapter-only, candidate passage and confirmed passage. Resolve the newest deliberate position per profile and reject stale updates from another device. Preview before switching. Record the destination progress only on confirmed playback or reading. Preserve an undo point. Rewinding is not an instruction to overwrite another edition silently. No automatic book-to-TV alignment.

### A3 — Private processing and community aggregation

A connected server sends the public work and edition identifiers needed for synchronization, locale and known revision. Separate contribution consent covers a fresh allowlisted packet of eligible claims, approved source identifiers and revisions, scope, model-assisted flag and rights basis. Extend the launch schema for chapter ordinals only after source and format review. No transcript, ebook excerpt, private note, progress, raw media hash, exact cue time or personal bookmark. The member JSON contains text facts only.

Social groups equivalent facts by work and recording-specific assertions by edition. Keep source lineage and collapse retries, aliases and common upstream evidence. Quarantine conflicts, require qualified reviewers for new facts and publish corrections under the existing review policy. Keep private positions on the home server. Tuvima ID handles benefit eligibility independently of model output or editing credit.

### A4 — Demand gate and budget

**Proposed pilot values** are 100 distinct participating Library servers over 90 days and a minimum reporting floor of 10. These are tunable examples. The mock counts are synthetic. Count opt-in installations with a verified public work match. Collapse duplicate files, profiles, editions and reruns on the same installation. Count a World once per server. For each requested entity require the same minimum on the union of directly supporting works in its continuity. Never sum title totals. A film World supported by few installations gets normal text and a fallback. No automatic exception for subscribers or staff.

Keep counting consent separate from matching and contribution. Do not repurpose access logs. Send only a scoped public subject key and a rotating subject-specific deduplication proof under a separately reviewed protocol. Do not store account-to-library inventories. Limit retention to the counting window, support withdrawal, restrict staff to aggregates and suppress small cohorts. Rate-limit forged signals and defer the feature until privacy and abuse tests pass. Treat absent data as ineligible for generation, not proof of unpopularity.

Recheck demand, missing eligible art, rights, evidence, job deduplication and available budget immediately before dispatch and retries. Prioritize a shared banner or commonly encountered entry over marginal additions. Limit concurrent jobs per World. Eligibility permits review only. Reuse accepted art until a material change or withdrawal requires review. A dip in reach does not delete an approved asset. No recurring regeneration schedule.

### A5 — Scheduling and release checks

Start trials with one below-normal-priority worker using two CPU threads. Prioritize requested switches over new pairs, then defer backfills and unmarked chapter discovery to scheduled quiet periods. Allow bounded work during healthy direct playback. Pause background jobs during transcoding, memory pressure, sustained CPU contention or playback stalls. Checkpoint between windows and resume after recovery. Expose schedule, pause and cancellation in Library jobs.

In a four-pair local trial, 102 of 102 sampled clips matched the surrounding text and 94 matched the reference paragraph. Audio verification brought 39 of 40 reverse seeks within five seconds, up from 12. One stayed unresolved. The reference was a longer Whisper pass over overlapping audio. Validate independently with hand-timed fixtures including mismatched editions before setting confidence thresholds.

Two simultaneous loopback streams on a Ryzen 7 9800X3D met measured steady playback deadlines during roughly nine minutes of processing. Peak worker memory was 722 MiB. The 95th percentile random seek increased from 21 to 30 ms. This trial used staged files, a looping video excerpt and a separate worker. Repeat with an N100-class server, network storage, the actual player and active transcoding. Compare startup, buffering, seek latency, memory, false jumps and recovery against playback alone before finalizing defaults.

## Completion summary

Readers can switch formats locally, even offline, while large scans wait for quieter periods. If Library cannot verify a location, it keeps both places saved.

A small local model helps align chapters and supporting facts. Contributors decide which eligible findings to share. Staff can review the same structured records and concentrate illustration spending on subjects with demonstrated demand.
