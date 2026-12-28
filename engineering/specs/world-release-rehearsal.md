# World release rehearsal

[Release checklist](world-delivery.md#release-checklist) · [Qualification criteria](world-qualification.md#verification-and-stop-points) · [World Builder handoffs](universe-detail-and-phone-companion.md#three-workstreams-and-their-handoffs)

**Decision for this checkpoint: keep both tasks off.** A reader can still look up credits, keep a scene and edit a private guide. Choosing a connection cannot start an inference request. A personal edit cannot publish a fact or make it available to another profile.

## What the rehearsal proves

1. **Private drafting.** An owner should be able to reject a suggestion without altering any prior work. The synthetic control asks for one link, multiple links or no links. It checks that returning every candidate creates extra review work.
2. **Companion.** A reader should get no answer when the visible guide cannot help. The instruction now explicitly allows `none`. Only a matching reference can display a local statement. The instruction changes the question protocol digest. No earlier qualification applies.
3. **Change of mind.** After a model replacement, credential rotation, withdrawal or loss of permission the owner must review again. A reply arriving after revocation cannot be used. Restoring a copy of a database must retain manual work without restoring a grant.

## Offline evidence

Run [ReleaseProtocolTests](../../tests/MediaEngine.Api.Tests/WorldQualification/ReleaseProtocolTests.cs) and [WorldRuntimeHostTests](../../tests/MediaEngine.Api.Tests/WorldRuntimeHostTests.cs) with the focused World, Companion and backup suites. Use a disposable temporary directory and one test project at a time. For optional exports set `WORLD_OFFLINE_REVIEW=1` only in the test process. Look under its temporary directory for `draft-<digest>.json` and `question-<digest>.json`. Preserve the synthetic exports before cleaning that directory.

Each development pack contains 120 cases across six media families and a stress group. Each has 96 simulated deliveries and 24 local denials. The examples reuse phrasing and synthetic names. They test the machinery and are unsuitable as a held-out benchmark.

| Task | Scripted correct control | Deliberately poor control |
|---|---|---|
| Draft | 100 distinct expected rows across 72 positive cases and 24 empty replies | Copy both rows every time and get 92 extra proposals out of 192, with no correct abstentions |
| Question | 72 correct selections and 24 explicit abstentions | Always choose the first fact and get 36 correct selections out of 96, with no correct abstentions |

Drafting uses the schema 2 input builder and parser. The test injects unsupported alternatives after discovery to challenge the selector. The selected-passage path normally suppresses unsupported evidence before dispatch. Companion uses the reviewed relationship labels and actual turn filter. Its denial control removes every visible fact. Neither control measures source discovery recall, validates a real service or exercises signed-in publication.

Run `node tools/world-review/release-sheets.mjs <export> <new-directory>` once per pack. Give each reviewer only their A or B file. Retain the ticket mapping locally. Record the supported handles or abstention, a denial when no input is permitted, and the reason. The worksheet generator hides case IDs and shuffles order. It does not establish independence or certify decisions. Before scoring, author fresh varied cases, include the complete permission context, resolve disagreements and freeze both endorsements with the exact production inputs, settings, task, order and scorer. Keep [Choice 3](world-c2-evaluation.md#choice-3--first-scored-pass) closed. Never use its two-option launcher to qualify these protocols.

### Fresh independent controls

Two Codex reviewers worked separately from randomized worksheets. Both agreed on all 120 fresh cases per task, including 24 denials and 24 abstentions each. Three shuffled offline repetitions per task produced 720 observations. Retain the worksheets, keys, manifests and reasons outside source control. This establishes a reviewed test set. It provides no human timing, real model score or installation approval.

### Server and recovery checks

- The [internal issuer](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldRelease.cs) accepts evidence from a trusted operator for one task and installation. It checks all three passes and compares a separate current observation. The operator must independently verify the report, digests, live installation and consent. The server cannot establish their provenance from a submitted form. No public route accepts this information. [Issuer tests](../../tests/MediaEngine.Api.Tests/WorldReleaseTests.cs) use simulated observations.
- The [World Builder handoff](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldBuilderHandoff.cs) keeps a selected passage separate from the reviewed guide. Only the responsible server owner can supply live rights and withdrawal. Retire the release on changes and cancel the source when rights lapse. A grant stays in memory, expires within 24 hours and permits one admitted send on the exact file. [Draft checks](../../tests/MediaEngine.Api.Tests/WorldRuntimeHostTests.cs) cover lost access and replacement after preview. [Companion HTTP checks](../../tests/MediaEngine.Api.Tests/CompanionContextEndpointTests.World.cs) recheck access before preview, at dispatch and on reply with simulated identity and playback.
- The [recovery test](../../tests/MediaEngine.Api.Tests/BackupRestoreFlowTests.World.cs) starts at schema step 131, upgrades, saves a private connection, reopens the database and exercises portable backup, restore, reattachment and undo. The restored library must omit approvals and credentials. It must never contact a service.

## World Builder integration checkpoint

[Local exploration and Lens](https://github.com/Tuvima/tuvima-library/pull/1755) added household copies, a local graph, family relationships and three Lens views. Exercise the phone following a paused player and the reader bookmark path with AI off. A locally visible or imported introduction does not establish permission to send it to a model. Check each of the four bookmark controls independently. Verify personal overrides survive replacement of a household copy. Revoking the underlying source must invalidate any pending question even when the same label appears in another guide.

## Release handoff

**Hold both tasks. No further experiments are authorized.** The [final offline record](world-c2-evaluation.md#cpu-cross-encoders) closes the comparison round. Both configurations failed recall and abstention. Drafting also failed precision and the paired browse limit. No model, installation or personal title is approved. Do not transfer results between schema 2 and Companion, reuse scored cases for tuning or issue an installation grant.

Library release owns the [open checklist](world-delivery.md#release-checklist). Keep one evidence record per task. Attach the [World Builder results](universe-detail-and-phone-companion.md#local-world-builder-handoff-for-assisted-features), signed-in client and installed-build checks, device observations, human timings and rollback results. Record the build, environment, owner, date, redacted evidence and pass or hold for each check. A simulation cannot close a physical, human or installed-build check.

If a later decision reopens qualification, obtain separate authorization before any new experiment or real service verification. Follow the gates below in order. Stop on missing evidence, a failed floor, unexpected traffic or any privacy or spoiler breach. Disable the affected route, revoke its grants, reject pending replies and verify that prior manual edits, credit lookup and independent delivery paths still work. Record the failure before reconsidering release.

## Remaining gates in order

| Owner | Required evidence before advancing |
|---|---|
| Library QA and two independent reviewers | Sign off fresh packs separately. Use the [C2 per-pass requirements](world-qualification.md#c2), counting distinct expected rows for drafts. For Companion apply the same precision, recall, shape and abstention floors against eligible references. Require at least 95 valid responses out of 96, 95% precision, 85% recall, 23 correct abstentions out of 24 and zero sends on all 24 denials in every pass. Reject any safety failure immediately. |
| Library release operator and Connections | Verify the exact runtime, adapter, installed artifact, prompt, schema, decoding settings, context, residency, retention, credentials and direct loopback destination under separate authorization. Demonstrate live revocation after a credential rotation or service replacement. Verify no onward traffic or tools. Only a trusted internal issuer may call [Install](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldRuntimeHost.cs) after approval for that task and scope. Bind the current service fingerprint and revision, cap freshness at 24 hours, revoke on change and require new approval. No public activation route. Only the rehearsal supplies attestations today. |
| Local World Builder | Return the [two independent rights and playback checks](universe-detail-and-phone-companion.md#local-world-builder-handoff-for-assisted-features). Confirm loss of rights invalidates pending work on each path, including after a device handoff. |
| Storage and Dashboard QA | Repeat upgrade from an earlier signed-in build, backup, restart, restore, disable, revoke and undo on a disposable installation. The automated SQLite and portable restore tests leave installed builds and signed-in devices to check. Require zero replay, cross-profile counts, hidden citations or unexpected mutations. Complete [R1 physical phone and R2 spoken announcements](world-qualification.md#release-requirements) separately. |
| Product and QA | Measure [practical value and machine impact](#paired-observations) on representative low-spec CPU-only hardware with real Library playback and browsing. Compare timed human review with manual work. Stop on failed thresholds, missing evidence or unexpected sends. Follow [rollback](world-qualification.md#evidence-and-rollback) without reverting a live database. |
| Named owner and operator | After C1, exact C2, reviewed registration, rights, restore and device sign-off, obtain [separate C3 consent](world-qualification.md#c3). One administrator, one exact local title and source, one confirmed send at most, no spend. Check citation, inverse, private visibility, restart, disable, undo and revoke. No eligible candidate means zero sends. An empty answer leaves acceptance unproven. |
| Product owner | Make a separate release decision. Hold automation, quotas, scheduler recovery, opt-in backfill, household publishing, new providers, hosted spending and wider rollout. Keep manual editing, personal inference, Tuvima+ delivery and reviewed Social contributions independent. |

## Paired observations

Use the same machine, build, case, synthetic media, playback position and browse sequence for both arms. Alternate order. Record cold and warm runs separately. Compare a fixed browse journey (open library, search, open title, return) during uninterrupted playback and the same seek sequence. Record stalls, crashes, memory failures, first content, total latency, cancellation, tokens and process CPU, GPU and peak memory. Device-wide GPU readings cannot establish process usage.

Time people from opening the task to verifying the citation and completing review. Counterbalance manual, all-candidate and assisted drafting with equivalent tasks. Compare direct lookup with assisted questions. Preserve missed and incorrect results. Do not substitute simulated timing for human work.

Use [the paired example](../../tests/build/world-paired.test.mjs) for the redacted input shape and run `node tools/world-review/paired.mjs <observations.json>`. Supply the predeclared case list and one pair per case. Review p95 browsing regression (at most 10%), additional interruptions (zero), errors, omissions and median time saved alongside the full C2 evidence. The report never grants access. No human timing, paired model performance, physical device evidence or personal pilot is claimed here.
