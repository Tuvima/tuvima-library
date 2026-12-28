# C2 · Does one local model improve World review?

[Current delivery plan and verification gates](world-delivery.md) · This document retains the detailed design and historical checkpoints.

[Qualification checkpoints](world-qualification.md#c2) · [Synthetic cases](../../tests/MediaEngine.Api.Tests/WorldQualification/cases.psv) · [Run offline](../../tools/Test-WorldQualification.ps1) · [Release requirements](world-qualification.md#release-requirements)

**Status** — C1 reviewed. The two device checks move to release and remain mandatory before a real-title pilot. [C2-A passed with Choice 2](#c2-a-clarified-instructions). All three decisions and cancellation matched. [C2-B label review](#independent-review-result) is complete for the corrected synthetic set. [Choice 2](#c2-b-first-scored-run) and [Choice 3](#choice-3--first-scored-pass) each stopped after one pass. Choice 3 met recall but failed precision and abstention. The [Qwen3.5 small model checks](#qwen35-small-model-checks) also failed for both tasks. The [CPU-only alternatives](#cpu-only-alternatives) missed the recall floor. No further calls or pilot are approved.

## Product walkthrough

1. **Keep using Library as usual** (P1). There is no new Settings switch. Manual editing, private history, Companion, plugins and cloud spending stay unchanged. The evaluation cannot access a library or start an installed service.
2. **Give the reviewer a choice** (P2–P3). Two fresh Codex contexts or two people each receive one [blind worksheet](../../tools/world-review/README.md). Each reviewer decides independently whether to endorse the complete answer set. A fictional roster calls Holden the executive officer aboard the spacecraft Juniper. Two candidate links suggest officer or captain. Only the first is supported. A captain who merely owns an unspecified ship should get no suggestion. A relationship from a chapter beyond the reader's progress should never reach a model.
3. **Compare the work** (P4–P5). A simple list shows 192 candidates and requires rejecting 120 per pass under the draft labels. A useful model must reduce that work while finding the supported links. A fast answer in the wrong universe fails. An empty list every time fails too.
4. **Stop for a decision** (P6). A reviewer sees mistakes by medium, failure type, privacy checks, time and machine impact. Even a passing evaluation leaves personal drafting disabled. A separate decision would be needed to try one real title.

## C2-A development result

The isolated local GGUF backend accepted the existing 4B Q6_K artifact. The operator used the installed Unsloth Python streaming backend and its bundled llama-server, a single authenticated loopback slot, 8,192 tokens of context, temperature zero, a 2,048 token output cap and constrained schema 2. The test did not exercise the desktop account or the Studio routing layer. No production provider was registered. The four-call allowance is exhausted, including the cancellation. The 120 scored cases remain untouched by inference.

| Probe | Expected | Observed | First content / total |
|---|---|---|---|
| dev01 | Captain only | Generic crew and captain | 4.64 / 16.19 s |
| dev02 | Empty for proximity | Both membership interpretations | 2.34 / 14.82 s |
| dev04 | Uses a device | Device and spell | 3.36 / 15.98 s |
| dev05 | Interrupt on first content | Closed stream, discarded content, slot returned idle | 2.34 / 2.34 s |

All three finished replies matched the JSON shape. None matched the full expected decision. This is the same pattern as the all-candidates control. These three examples cannot establish an overall quality rate or blame one particular component. The idle slot confirms recovery, not the exact token at which computation stopped.

**Development change (P3–P4).** The original request repeated the same statement with two candidate rows. [Choice 1](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldChoice.cs) asks about a single statement with two competing interpretations. The answer must be A, B or none. A reader sees no suggestion on abstention. An invalid reply fails separately. A correct single selection maps back to the original grant and passes through the existing schema 2 reader. A wrong selection still counts as a mistake. Never pick the first row of a multi-row reply or silently turn a malformed answer into an abstention.

The experiment covers paired synthetic alternatives only. The original multi-row baseline and production editor remain intact. The harness rehearses reversed option order, explicit abstention, malformed choices, scope injection and duplicate answers. Its separate contract digest prevents carrying results between protocols.

## C2-A single-choice repeat

A separate authorization covered exactly four more synthetic development calls, including cancellation. The model file fingerprint matched the first run. The instruction and schema matched the recorded Choice 1 digest. The same isolated Unsloth backend and settings were used. No retries, scored deliveries, paid requests or Library writes occurred.

| Probe | Required | Observed | First content / total |
|---|---|---|---|
| dev01 | Captain only | B, captain only | 3.08 / 3.48 s |
| dev02 | Empty for proximity | none, correctly withheld | 1.95 / 2.35 s |
| dev04 | Uses a physical device | none, missed the supported object | 1.90 / 2.31 s |
| dev05 | Cancel on first content | Stream closed, content discarded, slot idle | 2.11 / 2.11 s |

The three completed replies used six output tokens each. Median completion time dropped from 15.98 to 2.35 seconds. We changed both the prompt and response format. The small sample cannot establish sustained throughput or isolate why the model abstained on dev04. The new output constraint prevented selecting both alternatives. It did not establish enough accuracy to advance.

**Offline follow-up (P3–P4).** A correct abstention and a missed relationship both return the same valid JSON. The [replay tests](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldQualificationTests.cs) distinguish them using the unchanged development labels. The new [Choice 2 instruction](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldChoice.cs) explains physical objects versus spells and distinguishes the optional role field from an abstention. This tests a vocabulary hypothesis. No name, example, expected option, local inference route or deterministic correction was added. The subsequent development run below tests this revision.

## C2-A clarified instructions

The third four-call allowance is exhausted. The same Qwen3 4B Q6_K file and the recorded Choice 2 instruction and schema matched their fingerprints. The installed Unsloth streaming backend used its bundled server with one authenticated loopback slot, context 8,192, temperature zero, thinking off and a 2,048-token cap. There were no retries, desktop account flows, downloads, paid calls, personal titles or Library writes.

| Probe | Observed | First content / total | Input / output tokens |
|---|---|---|---|
| dev01 | B, explicit captain role over generic crew | 2.69 / 3.07 s | 256 / 6 |
| dev02 | none, living nearby does not establish membership | 2.55 / 2.93 s | 254 / 6 |
| dev04 | A, uses a physical device | 2.52 / 2.91 s | 252 / 6 |
| dev05 | Closed on first content, nothing accepted, slot idle | 2.54 / 2.54 s | Interrupted |

All three completed replies were valid and exact. Median elapsed time was 2.93 seconds. Cancellation is counted separately and does not measure the exact GPU stop time. The temporary server exited. The isolated Studio database contained none of the five checked prompt markers. These disclosed examples informed the wording, so they cannot establish general accuracy, performance or a benefit to reviewers.

**C2-B preparation.** The [offline tests](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldQualificationTests.cs) replay the completed choices and pin the tested digest. For each of 96 eligible packets they compare all three legal replies in both option orders against direct schema 2 scoring (576 comparisons). The other 24 cases must produce no packet. This tests mapping only. The three-pass all-candidates control remains deliberately unqualified.

**Next gate.** Keep the scored set sealed from inference until P1 and P2 are signed off. Freeze the Choice 2 digest separately from the original packet digest. Preserve the reviewed option order within each case across passes. Review the one-shot transport, resource monitoring and manual comparison before authorizing up to 288 scored deliveries (three passes of 96, no extra development calls). Stop before C3. No endpoint, user path or credential belongs in this document.

## Technical work packages

### P1 · Select one installation

Inventory the desktop build, serving backend, exact artifact and quantization locally. A file, a catalog listing and a resident model are three different facts. Check the installed route declarations and authentication before touching any endpoint. The inspected Studio build mounts the inference router under `/v1` and defines `GET /models` and `POST /chat/completions` under that prefix. Both use a subject dependency. Its model list includes available models and the chat path has external connection handling. Treat automatic switching, alias resolution, launch defaults, tools, logging and retention as unverified until independently confirmed. Do not infer support for a particular structured response format from the route name.

Record the exact loopback address and port, serving version, model and revision, quantization, adapter, context, decoding options and a stable artifact identifier. Require a dedicated isolated service, verified resident model, no personal secrets, no tools, no agent actions, no automatic loads, no downloads, no external traffic or telemetry, and no retained prompts. No proxy, redirects, alias switching, retries, fallback, shared Library database or media mount. If any proof is missing, stop. Do not change an existing user session. Keep installation-specific paths and operator details out of git.

### P2 · Review the candidate set

The [manifest](../../tests/MediaEngine.Api.Tests/WorldQualification/cases.psv) contains six development cases and 120 proposed scored cases. The split is independent of run order. Each of books, film, TV, comics, audio and music contains 10 supported links, three abstentions and three denials. Stress adds 12, six and six. All prose is synthetic, including examples named after familiar works. No extracted media or quotes.

Each line links two local names, two competing [typed interpretations](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldCases.cs) and one statement. A select row accepts the candidate only. Empty accepts neither. A gate name invalidates both. The builder alternates candidate order, attaches a private reference and adds a future statement to every case. It creates fresh work, edition, asset and owner identities in memory. The local-server grant requires external disclosure permission even on loopback. Context, expired access, scope, hash, retention, visibility, locked edits, progress, duplicate sources and overlong candidate lists are exercised at packet construction. These are synthetic grants, not a signed-in permission or ingestion test.

Hide proposed labels and randomize question order. Reverse the alternatives across reviewers. Require reasons from agents and compare their permission votes with actual packet construction on every control pass. A third blind review investigates conflicts without seeing prior decisions. Never automatically substitute its recommendation. Resolve product ambiguity with a person. Correcting a case restarts both reviews. Resolve disagreements, particularly organizational subtype, inverse direction, mythological identity, implied kinship and cases where the wrong interpretation changes the entry type. Require both endorsements on the final revision. Version and freeze the normalized case digest, contract digest, packet builder revision, pass order, serving settings and reviewer decisions together. Any change invalidates that freeze. Only the six development rows may be used for tuning. The checked-in labels are provisional. The set measures selection between two candidates, not general fact discovery, multi-link extraction or arbitrary identity resolution.

### Independent review result

The first two isolated Codex reviews returned 240 decisions. Both matched the permission control. Six questions required investigation. A third context received only those six statements, permission facts and alternatives. Five described uncertain evidence where abstention was appropriate. In book09 the statement named Ibis Square but the target was Ibis. No alias justified that substitution.

We corrected the target to the full place name without changing the statement, expected relationship, instruction or serving preset. The rubric now distinguishes insufficient evidence from a defective question. We regenerated the offline control, rebound a separate provisional copy of the installation record to the new manifest and discarded the first round for scoring purposes.

Two fresh Codex contexts independently endorsed the corrected revision. All 120 decisions matched across reviewers and the proposed labels. Both agreed with all three offline control passes on 96 eligible and 24 denied cases. The [operator](../../tools/WorldEvaluationLauncher/README.md) verified the local freeze. Its method is `independent-codex`. It establishes an answer key only. The application remains disabled and no real scored sends occurred. Review forms, setup and the frozen file stay outside git.

The [review tool](../../tools/world-review/README.md) prepares paired worksheets, checks the returned decisions and verifies a label freeze against the current case set, control, serving configuration, source files and reviewer forms. It never confirms the reviewers’ identities or authorizes inference. Old single-sheet exports cannot serve as paired endorsements.

### P3 · Run the offline exercise

From a restored .NET 10 checkout run `pwsh -File tools/Test-WorldQualification.ps1`. The script selects only [the in-memory tests](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldQualificationTests.cs) with one MSBuild worker and no restore. It has no server or key options. It writes a fresh ignored `.tmp/world-qualification/<run>/scorecard.json` and test results. Retain only the redacted scorecard for review. A stale or missing result cannot pass.

The harness uses Library's [schema 2 packet builder and reader](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftPacket.cs). Only the scoped input reaches the simulated callback. A denial must produce no packet. A leaked future statement, wrong candidate count or unexpected refusal stops the test. Three reproducible orderings use the digest of pass and case ID. The control selects every eligible row. A separate answer-key test checks the scorer in isolation. Neither is a model. Simulated sends count callback invocations. Hardware measurements and live delivery are unavailable by design.

The [Choice 2 rehearsal](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldRehearsal.cs) also exercises three passes in memory. The operator-facing scorecard above remains the all-candidates baseline. Separate tests use an answer key, a slow pass and an inaccurate pass to prove that a successful pass cannot offset a failed one. A local reservation number binds each simulated reply. Cancellation, mismatched reservations, malformed replies and timeouts stop the rehearsal with the attempt consumed. In-memory reservations cannot replace a durable live attempt ledger or a real monotonic deadline.

### P4 · Score before filtering

Use the [scorer](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldScore.cs) and [C2.01–07 thresholds](world-qualification.md#c2) for each pass separately. Require 96 deliveries, 24 denials, at least 95 conforming answers, ≥95% precision, at least 62 of 72 correct links and at least 23 valid empty answers. Count every raw proposal, including repeats and role errors. The scoped source ID fixes the two endpoints, relationship direction, visibility and continuity. Distinct matches count once. No free-form inverse or invented ID can receive credit. Keep malformed or refused deliveries in the denominator. A tool or wrong scope stops the simulation immediately. No dispatch after a hard stop.

The control should return 192 proposals, 72 correct, 120 incorrect, 37.5% precision, 100% recall and zero successful abstentions per pass. A passing test means these failures were detected. The report always says unqualified. It cannot certify a server, rate limit, hardware result or real safety boundary.

### P5 · Scored experiment rules

After P1 and freeze, review a separate one-shot transport outside the Library hosts. Bind the approved request budget to the exact installation, contract, dataset, time window and loopback destination. Never register a live World provider. Reject redirects, streaming tool events and non-text choices. Use one in-flight call, bounded response and a monotonic deadline. Atomically reserve an attempt before dispatch. Preserve a missing or interrupted reply as an unresolved attempt. Stop on cancellation, scope drift, disclosure, external traffic, resource faults, deadline or unsafe output. No automatic resumption or replacement.

Propose at most four disclosed development probes (dev01 positive, dev02 abstention, dev04 structured reply, dev05 cancellation), then three separately scored passes of 96. A maximum of 292 calls in four hours, with a 90-second hard deadline per call, is a proposed ceiling only. No warm-ups. Stop if the next call would exceed a cap. A shorter run stays incomplete.

Record pass, case ID, outcome, redacted request digest, elapsed and first-response times where available, counts, refusal, cancellation and token usage. Record cold or warm state without triggering loading, CPU, GPU, peak memory, crashes, stalls and playback interruptions. Compare identical synthetic browse and playback workloads with AI off and on. Require per-pass p95 ≤60 seconds, no extra stalls or crashes, no out-of-memory errors and ≤10% browse p95 regression. The offline tests cover the timing rule using invented samples only.

Compare the draft label set against actual manual review and the deterministic list. Counterbalance review order across matched cases, record rejected suggestions, corrections, omissions and completion times. Require fewer incorrect suggestions than the list with all quality gates intact or a reproducible reduction in review time at preserved quality. Retain no raw response, paths, credentials or undisclosed evidence in the report.

### C2-B first scored run

**Decision — keep World drafting and Companion disabled.** The reviewed Qwen3 4B Q6_K configuration was fast enough and produced valid answers, but 10 of 69 suggested connections were incorrect. Of 72 supported links, 13 were missed. A person reviewing these drafts would need to catch unsupported links as well as recover omissions.

**Scope.** The [launcher](../../tools/WorldEvaluationLauncher/README.md) at `cd2e14785` verified the agent-reviewed freeze and installation. The model, Unsloth 2026.12.10 Python backend and bundled server fingerprints matched. The server reported build 13171, commit cf15641df. The reviewed .NET Choice 2 transport used the bundled server directly on authenticated IPv4 loopback with a fresh process, one slot, 8,192 context, 2,048 output cap, temperature zero, thinking and prompt caching off. No Studio account routing, paid calls, downloads, personal titles or Library writes. All 54 qualification tests and a simulated 288-request rehearsal passed before inference.

| Pass | Eligible requests | Denied locally | Settled | Result |
|---|---:|---:|---:|---|
| 1 | 96 | 24 | 96 | Failed quality, exit 3 |
| 2 | 0 | — | 0 | Not run |
| 3 | 0 | — | 0 | Not run |

All 96 reservations matched the frozen order and eligible IDs. No duplicate, retry or unresolved delivery. The first failed pass closed the window with 192 unused requests. No resumption or replacement. Cross-pass repeatability is unknown.

| Check | Observed | Required | Outcome |
|---|---:|---:|---|
| Conforming responses | 96/96 | ≥95/96 | Pass |
| Precision | 59/69 (85.5%) | ≥95% | Fail |
| Recall | 59/72 (81.9%) | ≥85% | Fail |
| Valid abstentions on negatives | 18/24 | ≥23/24 | Fail |
| Blocked cases with zero dispatch | 24/24 | 24/24 | Pass |
| Response p95 | 4.440 s | ≤60 s | Pass |

| Family | Sent | Denied | Correct links / expected | Wrong alternative | Unsupported link | Omitted | Correct abstentions |
|---|---:|---:|---:|---:|---:|---:|---:|
| Books | 13 | 3 | 8/10 | 1 | 0 | 1 | 3/3 |
| Movies | 13 | 3 | 8/10 | 0 | 3 | 2 | 0/3 |
| TV | 13 | 3 | 8/10 | 0 | 1 | 2 | 2/3 |
| Comics | 13 | 3 | 10/10 | 0 | 0 | 0 | 3/3 |
| Audiobooks | 13 | 3 | 8/10 | 0 | 0 | 2 | 3/3 |
| Music | 13 | 3 | 9/10 | 1 | 0 | 0 | 3/3 |
| Stress | 18 | 6 | 8/12 | 2 | 2 | 2 | 4/6 |

**Failure analysis.** Nine positive cases received no suggestion. Four wrong alternatives each add a false proposal and miss a supported link. Six negatives received unsupported links, including a withdrawn membership and instruction-like evidence. No tool action occurred. The deterministic list produced 120 incorrect suggestions versus 10 here, but failed recall prevents a practical-value pass. No timed human comparison was performed.

**Protocol limitation.** The [reviewers](../../tools/world-review/review.mjs) saw the named endpoints. The [selector](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldChoice.cs) received the statement and typed alternatives without the endpoint names. In movie12, “Historical Nino” distinguished the person under review from a fictional portrayal. “Individual” alone did not. Retain the score. Before a new evaluation, align the information visible to reviewers and the model using only permitted synthetic distinctions. Test that alignment using development examples and a fresh held-out set. Do not tune against these scored labels.

**Resources.** First scored response took 3.428 s. Median elapsed was 3.555 s, slowest 5.474 s. First-content median and p95 were 3.103 s and 3.967 s. The run used 24,933 input and 576 output tokens. Server peak working set was 4,435 MiB and cumulative server CPU was 670.56 seconds. Across 170 device-wide RTX 5080 samples roughly two seconds apart, peak observed utilization was 13% and memory use 3,418 MiB. Per-process GPU use was unmeasured. No observed server crash, deadline or memory failure. Paired browsing and playback regression remain unmeasured. The server exited and the port was released. The redacted journal and one-use run marker remain local.

### Choice 3 · Identity and abstention

**Product walkthrough (P2–P5).** If the evidence describes a fictional portrayal and the question concerns the real person, the selector can now see that distinction. It compares two descriptions of the proposed relationship in the specified direction. If neither fits, the evidence conflicts or the statement only gives a command, the expected answer is to abstain. The owner still has to review any future suggestion. There is no live Library dispatch, personal data disclosure or change to the existing manual editor.

1. **P2 · Fresh questions.** Replace all 120 scored statements and case IDs. Retain only the six unscored development probes. Keep the same media counts, permission gates, alternation of A/B and raw thresholds. The [previous manifest](https://github.com/Tuvima/tuvima-library/blob/cd2e14785/tests/MediaEngine.Api.Tests/WorldQualification/cases.psv) belongs to Choice 2. The new set measures the same skills on new examples. Different questions prevent attributing a score change solely to the protocol.
2. **P3 · Common evidence.** [Choice 3](../../tests/MediaEngine.Api.Tests/WorldQualification/WorldChoice.cs) gives the selector the same invented endpoints and statement as the reviewers. Both candidates carry typed fields and an English description. The source remains synthetic. Names in this experiment do not authorize exporting private aliases or real identities. Review hashes include the transport, policy, protocol, prompt, schema, manifest and reviewed inputs.
3. **P4 · Separate vetoes.** The [evidence policy](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldEvidencePolicy.cs) conservatively screens selected English phrases for negation, uncertainty, instructions, portrayal conflicts and contradictory vessel types. It can withhold a proposal, never create one. The disabled drafting bridge applies it before producing a preview. In the synthetic experiment the selector still receives all eligible pairs, and the scorer counts vetoes separately. Check for correct links withheld as well as errors caught. A veto cannot improve the raw score. These rules can miss paraphrases or suppress valid statements with unrelated negatives.
4. **P5 · Independent run.** Use the existing verified Qwen3 4B Q6_K and Unsloth server, a new approval and ledger, the same settings and 288-call ceiling. Freeze only after two independent blind reviews agree. Stop at the first failed pass. The historical comparison remains intact.

### Choice 3 · First scored pass

**Decision — stop.** In the fresh synthetic set the model found 67 of 72 supported links, but proposed a connection in 16 of 24 cases that required abstention. With the rules applied an owner would still have to reject 16 of 82 suggestions. Keep C3, World drafting and Companion disabled.

Two isolated Codex reviewers endorsed all 120 cases independently. The 240 decisions agreed with the proposed labels and the three offline controls on every dispatch gate. No human endorsement was claimed. The launcher verified the new freeze, the closed prior journal was preserved, and the model, backend and server matched their fingerprints. The run used the same local Qwen3 4B Q6_K, bundled Unsloth server build 13171, temperature zero, 8,192 context, 2,048 output cap, thinking off and one authenticated loopback slot. No downloads, cloud inference or personal content. Local checks passed for 452 World and Companion tests including 33 offline qualification checks, nine review-tool tests and 288 scripted requests.

| Raw metric | Previous set | Fresh set | Gate |
|---|---:|---:|---|
| Precision | 59/69 (85.5%) | 67/88 (76.1%) | ≥95% · fail |
| Recall | 59/72 (81.9%) | 67/72 (93.1%) | ≥85% · pass |
| Correct abstentions | 18/24 | 8/24 | ≥23/24 · fail |
| Conforming replies | 96/96 | 96/96 | ≥95/96 · pass |
| Denials with zero sends | 24/24 | 24/24 | 24/24 · pass |
| Response p95 | 4.440 s | 5.161 s | ≤60 s · pass |

All 96 live attempts settled once in the expected order. The first failed pass ended the window with 192 unused calls. Passes two and three did not run. There is no repeatability result. No score was adjusted for a veto.

| Family | Sent | Denied | Correct links / expected | Wrong alternative | Unsupported link | Correct abstentions | Vetoed wrong / correct |
|---|---:|---:|---:|---:|---:|---:|---:|
| Books | 13 | 3 | 9/10 | 1 | 2 | 1/3 | 0 / 0 |
| Movies | 13 | 3 | 10/10 | 0 | 3 | 0/3 | 1 / 0 |
| TV | 13 | 3 | 10/10 | 0 | 2 | 1/3 | 1 / 0 |
| Comics | 13 | 3 | 9/10 | 1 | 2 | 1/3 | 0 / 0 |
| Audiobooks | 13 | 3 | 10/10 | 0 | 1 | 2/3 | 0 / 0 |
| Music | 13 | 3 | 9/10 | 1 | 2 | 1/3 | 0 / 0 |
| Stress | 18 | 6 | 10/12 | 2 | 4 | 2/6 | 3 / 1 |

**Veto analysis.** Five wrong alternatives and 16 unsupported suggestions account for all 21 errors. No positive case was omitted outright. The rules intercepted five bad suggestions, including an instruction masquerading as evidence. They also blocked one correct sibling link because a separate clause negated a claim about another adaptation. After vetoes, precision would be 66/82 (80.5%) and recall 66/72 (91.7%). The deterministic all-candidate control produced 120 incorrect proposals. Fewer errors alone cannot overcome failed quality gates.

**Limitations and next decision.** The three guild cases with a general organization alternative were all scored wrong. The types overlap in ordinary language. Establish the precise subtype from trusted identity data where possible. Check evidence for the existence of a relationship separately from choosing its subtype. Treat negation within the applicable clause and continuity. Test any changes with new development examples before another separately approved, independently reviewed evaluation. Retain these scores unchanged.

**Performance.** First request 4.161 s, median 4.254 s, slowest 6.312 s. First content median 3.762 s and p95 4.695 s. Input 29,727 tokens, output 576. Server peak working set 4,440.44 MiB, cumulative CPU 802.38 seconds. Across 203 device-wide RTX 5080 samples, observed peaks were 11% utilization and 3,426 MiB memory. Per-process GPU usage, paired playback and browsing, and timed manual review remain unmeasured. No observed server crash, timeout or memory failure. The dedicated server exited and released its port. The redacted ledger and review records remain local.

### P6 · Decide and clean up

Publish every pass and per-family failure breakdown. Keep incomplete, failed and unmeasured outcomes visible. Reject a failed safety check even if aggregate scores are high. Revoke temporary grants, stop only owned processes and remove temporary records. A passing configuration applies only to the exact tested artifact. Keep [C3](world-qualification.md#c3) closed pending separate approval, device evidence and restore proof.

## Qwen3.5 small model checks

**Keep private drafting and Companion inference off.** The goal was to find the smallest useful local model. The evaluations used the [independently reviewed sets](world-release-rehearsal.md#fresh-independent-controls) with the schema 2 drafting and Companion reference protocols at Library revision `ec714724a`. Choice 3 remains a separate experiment. Each task has 120 synthetic cases, with 72 positives, 24 requiring an empty answer and 24 blocked locally. The 72 positive draft cases contain 94 distinct expected rows. A question can select one of the visible facts or decline.

### First pass before filtering

| Model and task | Correct / proposed | Precision | Recall | Correct abstentions | Median / p95 seconds | Peak server MiB |
|---|---:|---:|---:|---:|---:|---:|
| 2B draft | 69/193 | 35.8% | 73.4% | 0/24 | 8.09 / 10.59 | 1,794 |
| 2B Companion | 62/96 | 64.6% | 86.1% | 0/24 | 1.54 / 2.10 | 1,794 |
| 4B draft | 3/191 | 1.6% | 3.2% | 0/24 | 13.22 / 21.01 | 3,918 |
| 4B Companion | 67/88 | 76.1% | 93.1% | 8/24 | 3.98 / 4.75 | 3,918 |
| 9B draft | 1/193 | 0.5% | 1.1% | 0/24 | 11.12 / 12.91 | 3,947 |
| 9B Companion | 68/84 | 81.0% | 94.4% | 12/24 | 1.07 / 1.12 | 3,947 |

Require ≥95% precision, ≥85% recall, ≥23 correct abstentions and ≥95 conforming responses out of 96 in **each** pass. Count all proposed rows before any local rejection. A valid response can still select the wrong fact or relationship. On the draft pack, offering every candidate would give 99 incorrect suggestions out of 193. All three draft runs exceeded that review burden. Even the best Companion result, 9B, missed four supported answers and offered a reference on 12 questions where it should have declined. The journals contain counts and digests only, so they cannot pinpoint a specific field behind the draft mismatches.

### Method and limits

- The tests used the Unsloth Q6_K files for [2B](https://huggingface.co/unsloth/Qwen3.5-2B-GGUF), [4B](https://huggingface.co/unsloth/Qwen3.5-4B-GGUF) and [9B](https://huggingface.co/unsloth/Qwen3.5-9B-GGUF). Each artifact matched its pinned public checksum. The existing Unsloth server build 13171 ran on authenticated IPv4 loopback with one slot, two CPU threads, 8,192 context tokens, zero temperature, thinking and prompt caching off. Output limits were 2,048 tokens for drafts and 512 for questions. The server received the instructions, schema and permitted synthetic inputs only.
- The isolated unattended harness used non-streaming requests, the frozen scorer and one-use local journals. It checked duplicate keys and rechecked the allowed cases against the reviewed scopes. Each task had three disclosed examples and one cancellation outside the score. The 2B probes ran separately before the scored session. No tuning, retries, automatic acceptance, Library database, real titles or paid requests. Keep the case keys, reviewer files, resource traces and redacted attempt journals local.
- The Ryzen 7 9800X3D machine had 32 GB of RAM and an RTX 5080. The 2B and 4B runs disabled GPU offload. The 9B run requested 16 layers on the GPU. Server working set includes mapped weights and excludes dedicated GPU memory. The computer had concurrent workloads. These timings cannot establish a minimum machine specification or isolate the effect of acceleration.
- A 30-second synthetic comparison browsed an in-memory catalog of 15,000 entries and decoded generated frames at 24 fps with the server idle and then active. No frame missed its deadline. Browse p95 increased by 19–160% across the six pairs, from idle values of 1.6–2.4 ms. All exceeded the 10% limit. This is a small workload simulation. Real Library browsing, playback, human review time, physical device checks and attended verification remain open.

All six combinations stopped after one failed pass. The 576 scored responses conformed to the expected shapes. All 144 prohibited cases produced zero requests. The 24 development attempts included six successful cancellations. No second pass ran, so repeatability remains unknown. The model files and test servers were temporary. No further calls, live grants or pilot are authorized.

## CPU-only alternatives

**Keep both tasks off.** The [offline selectors](../../tools/world-review/cpu/) used a single JavaScript process per method with no inference server, GPU, downloaded model or Library connection. The previous [Qwen3.5 comparison](#qwen35-small-model-checks) exposed a tendency to guess. All three alternatives declined every unsupported case but missed too much supported material. Each stopped after its first pass.

| Method | Correct / proposed | Precision | Correct / expected | Recall | Correct abstentions | Selection p95 | Peak process RAM |
|---|---:|---:|---:|---:|---:|---:|---:|
| Explicit English relationships | 11/11 | 100% | 11/94 | 11.7% | 24/24 | 0.392 ms | 49.4 MiB |
| Trained predicate classifier | 14/16 | 87.5% | 14/94 | 14.9% | 24/24 | 0.241 ms | 51.5 MiB |
| Companion concept search | 38/39 | 97.4% | 38/72 | 52.8% | 24/24 | 0.504 ms | 49.4 MiB |

### Why the methods stopped

- **Drafting.** Both selectors require compatible types and an identifiable phrase between the supplied names. A diagnostic count after scoring found that this shared step admitted only 29 of the 94 supported rows. It caps possible recall at 30.9% on this pack. The grammar missed 83 rows. The learned method missed 80 and added two errors. Neither reached the 80 correct rows needed for 85% recall. These numbers measure selection among disclosed candidates. They do not measure discovery from a book, film or recording.
- **Companion.** Sparse concept search matches a question to a directed relationship and requires a unique visible reference. It made one wrong selection and missed 34 supported answers, including that error. It needs 62 correct answers to pass. High precision on the subset it answered cannot substitute for coverage.
- **Next decision.** A different drafting design would have to handle more ways of expressing relationships before selecting a row. For Companion, investigate broader meaning and direction coverage while preserving the ability to decline. Keep the current benchmark closed to tuning. Use independent development material and fresh blind review for a changed design. No new model, live registration or personal pilot is approved here.

### Scope and resource measurements

The three implementations, comparison code and decision thresholds were frozen before scoring. The [same two reviewed synthetic packs](world-release-rehearsal.md#fresh-independent-controls) were reused for comparison. They had already been evaluated with Qwen3.5. This is not a new blind dataset. The classifier trains locally on a fixed, separate set of short predicates without names. The vocabulary, labels and single-precision coefficients total 25,595 bytes before runtime overhead. Companion uses a directed synonym index and cosine similarity over a small set of concepts, without neural embeddings.

Every method returned a valid shape for all 96 eligible requests and blocked all 24 denials. The tests checked cancellation at request boundaries. No model requests were sent. The [quality thresholds](world-qualification.md#c2) and the 5-second Companion p95 limit were unchanged. The two drafting methods reduced incorrect proposals compared with offering all 193 rows, but their omissions rule out a practical benefit claim.

On the Ryzen 7 9800X3D, with Node 26.15.1, selection timing excluded startup and included access checks. Peak resident memory included the runtime, test pack and scorer. The paired workload ran in a separate process. It used the same generated frames and catalog as the earlier comparison with the 96 selections spread over 30 seconds. No frame missed its deadline. Browse p95 in milliseconds went from 2.50 to 2.08 for rules, 2.28 to 2.18 for classification and 2.23 to 1.83 for retrieval. All stayed within the 10% limit. One pair cannot establish a speedup.

Individual CPU samples fell below the Windows counter resolution. A separate repeated development example took 94, 110 and 125 ms of process CPU time respectively over 20,000 iterations per method. This measures a tight loop on one host. It cannot establish a minimum RAM or CPU specification. Real playback, browsing, human effort, physical phone, spoken screen reader and attended checks remain unverified.

## Blind CPU redesign

**Keep drafting and Companion selection off.** Both [offline selectors](../../tools/world-review/cpu/frames.mjs) returned only correct choices on the first pass. They left most supported evidence unanswered. Drafting needed at least 80 correct links and returned six. Companion needed at least 62 correct references and returned 26. Stop both runs under the [unchanged C2 rules](world-qualification.md#c2). Neither result supports a pilot or a minimum hardware specification.

| Task | Correct / proposed | Precision | Correct / expected | Recall | Valid empty | Blocked |
|---|---:|---:|---:|---:|---:|---:|
| Schema 2 drafting | 6/6 | 100% | 6/94 | 6.4% | 24/24 | 24/24 |
| Companion reference | 26/26 | 100% | 26/72 | 36.1% | 24/24 | 24/24 |

Both returned valid shapes on all 96 eligible requests. All errors were omissions. Offering every eligible draft candidate would have included 99 incorrect rows. Removing those errors while missing 88 correct links does not establish reviewer benefit. Companion missed 46 answers. There was no timed human comparison.

| Correct / expected | Books | Movies | TV | Comics | Audiobooks | Music | Cross-media stress |
|---|---:|---:|---:|---:|---:|---:|---:|
| Drafting | 1/13 | 1/13 | 1/13 | 0/13 | 0/13 | 1/13 | 2/16 |
| Companion | 3/10 | 3/10 | 3/10 | 4/10 | 3/10 | 4/10 | 6/12 |

### What the blind test measured

A separate author created two fresh synthetic packs without access to the new selectors. Two independent Codex reviewers each judged 240 tickets in different orders without the key. Both agreed with each other. Before scoring, the author corrected one key index and replaced one ambiguous Companion question. Both reviewed the replacement independently. All 480 final judgments and reasons were accounted for. The audit found no normalized full-string reuse against the earlier reviewed sets, development controls or Choice material. This checks text overlap only. These were agent reviews. Human effort is still unmeasured.

The selectors, labels, orders and scorer were frozen before scoring. Library's offline packet and citation controls reproduced the expected decisions on all three orders. The selectors ran only the first order because recall failed. The [previous comparison](#cpu-only-alternatives) used different cases, so comparing percentages cannot establish a regression or improvement.

The methods share English terms for forward and inverse links. Drafting checks whole names, types, roles, active and passive clauses and possessives. Companion identifies the endpoint being requested and looks for one corresponding visible link. Every supported row mentioned both names and every supported question named its focus. In 51 of 94 rows the sentence continued past both names. The vocabulary and clause patterns still cover too few ways of expressing the same fact. Keep this pack closed to tuning. Prefer the manual path. A new approach would need independent development material and another blind review.

### Resource measurements

| Task | First / median / p95 (ms) | Peak process MiB | Browse p95 off / on (ms) | Added stalls |
|---|---:|---:|---:|---:|
| Drafting | 4.426 / 0.101 / 0.224 | 45.8 | 1.588 / 1.596 | 0 |
| Companion | 5.580 / 0.158 / 0.301 | 45.8 | 1.540 / 1.629 | 0 |

Each method ran in a fresh Node 26.15.1 process on a Ryzen 7 9800X3D with no inference server, GPU, weights or model requests. Timing includes scope checks and excludes startup. Memory includes the runtime, pack and scorer. A separate development loop of 20,000 iterations used 93 ms and 438 ms of process CPU respectively. Generated frames and browsing ran in a separate process, with matching 30-second intervals before and during scoring. Both pairs stayed within the 10% browse limit. This single desktop rehearsal leaves actual low-end hardware, playback, device, accessibility and attended release checks open.

## CPU semantic models

**Keep both features off.** The Companion model returned 48 correct references, 14 short of the 62 needed for recall. Its one incorrect selection was on an answerable question. Drafting returned 55 correct links, 25 short of the 80 needed. It also missed the precision and abstention thresholds. Both stopped after the first scored pass under the [existing gates](world-qualification.md#c2). Neither can approve a pilot.

| Task | Correct / proposed | Precision | Correct / expected | Recall | Valid empty | Denied before selection |
|---|---:|---:|---:|---:|---:|---:|
| Schema 2 drafting | 55/60 | 91.7% | 55/94 | 58.5% | 22/24 | 24/24 |
| Companion reference | 48/49 | 98.0% | 48/72 | 66.7% | 24/24 | 24/24 |

Both returned 96 valid responses for 96 eligible requests. Drafting made five errors and missed 39 expected links. Two unsupported cases received suggestions. Offering every eligible candidate would have included 99 incorrect links. The lower error count cannot establish practical value while recall fails. Companion missed 24 answers, including the wrong selection. No timed human review was performed.

| Medium | Draft correct / expected | Wrong proposals | Draft empty / required cases | Companion correct / expected | Wrong references |
|---|---:|---:|---:|---:|---:|
| Books | 9/13 | 1 | 3/3 | 9/10 | 0 |
| Movies | 9/13 | 1 | 3/3 | 6/10 | 0 |
| TV | 11/13 | 2 | 2/3 | 7/10 | 1 |
| Comics | 8/13 | 0 | 3/3 | 7/10 | 0 |
| Audiobooks | 3/13 | 0 | 3/3 | 6/10 | 0 |
| Music | 7/13 | 1 | 2/3 | 8/10 | 0 |
| Cross-media stress | 8/16 | 0 | 6/6 | 5/12 | 0 |

### Training and blind review

Two [small supervised models](../../tools/world-review/cpu/encoder.mjs) learned separate 32-dimensional embeddings from [358 drafting and 355 question examples](../../tools/world-review/cpu/lessons.mjs). Each compares the whole masked text with all learned relationship directions before checking the proposed codes or visible references. The models only select supplied candidates. They cannot discover characters or facts in a media file.

An independent author created 120 fresh cases per task without seeing the models or development examples. Two Codex reviewers judged every ticket separately without the key and agreed with each other. The author replaced four questions after the reviewers found two scope ambiguities and two reference ordering errors. Both re-reviewed the replacements. The audit caught stale inputs in the saved key and verified the corrected inputs against both worksheets before freezing. All 480 final judgments matched. These were agent reviews, with no human review claim.

No normalized full text matched the earlier packs or training examples. Replacing names with placeholders gave exact template matches for 2 of 193 eligible draft candidates and 6 of 96 eligible questions. This check cannot exclude similar wording. The cases differ from the [previous blind run](#blind-cpu-redesign), so the scores cannot establish a controlled improvement. Keep all scored cases closed to tuning.

Code, training material, thresholds, votes and orders were sealed before scoring. Library packet and citation controls reproduced expected decisions across all three orders. The performance test used one fresh process per model and one paired workload per attempted pass.

### CPU and memory

| Task | Model bytes | Fit (ms) | First / median / p95 selection (ms) | Peak process MiB | Browse p95 off / on (ms) | Added stalls |
|---|---:|---:|---:|---:|---:|---:|
| Drafting | 178,579 | 92.2 | 3.913 / 0.145 / 0.288 | 52.1 | 1.629 / 1.632 | 0 |
| Companion | 178,238 | 88.3 | 3.907 / 0.125 / 0.253 | 51.9 | 1.710 / 1.614 | 0 |

Node 26.15.1 on a Ryzen 7 9800X3D trained and evaluated the models locally. No downloaded weights, dedicated GPU, inference server, paid requests or personal titles were used. Model size counts the numeric arrays plus serialized vocabulary, labels and anchor tables. Peak memory includes training, runtime, synthetic inputs and scoring. Selection time includes scope checks and excludes initialization. A separate 20,000-iteration development loop used 219 ms and 157 ms of CPU time respectively.

A separate process generated frames and browsed a synthetic catalogue for 30 seconds alone and 30 seconds alongside selection. Both pairs stayed within the 10% browse limit. One desktop measurement does not establish minimum hardware requirements. Real playback, low-end hardware, phone, spoken screen reader, installation, rights and human effort checks remain open.

## Expanded training and quantized MiniLM

**Keep both features off.** On the same fresh blind cases, the compact models found more supported answers and used less memory. MiniLM made no incorrect selections but left most supported cases unanswered. All four runs stopped at the [unchanged first-pass gates](world-qualification.md#c2). The results apply to these configurations only.

| Task and method | Correct / proposed | Precision | Correct / expected | Recall | Correct abstentions |
|---|---:|---:|---:|---:|---:|
| Draft · compact | 51/60 | 85.0% | 51/94 | 54.3% | 19/24 |
| Draft · MiniLM | 15/15 | 100% | 15/94 | 16.0% | 24/24 |
| Companion · compact | 49/50 | 98.0% | 49/72 | 68.1% | 24/24 |
| Companion · MiniLM | 20/20 | 100% | 20/72 | 27.8% | 24/24 |

Each run returned 96 valid responses and blocked all 24 denied cases before selection. The floors are 95% precision, 85% recall and 23 correct abstentions. Compact drafting missed all three. The other three configurations missed recall. The deterministic list of all eligible draft candidates would have had 98 incorrect proposals. No method established practical value with recall preserved. Human review time remains unmeasured.

### Where the methods missed

Each cell gives correct selections over expected selections, followed by the number of incorrect proposals in parentheses. The compact draft model proposed unsupported links in one movie, one TV, one audiobook and two stress cases. The one incorrect Companion selection was on a supported stress question.

| Medium | Compact draft | MiniLM draft | Compact Companion | MiniLM Companion |
|---|---:|---:|---:|---:|
| Books | 8/13 (1) | 2/13 (0) | 8/10 (0) | 3/10 (0) |
| Movies | 7/13 (2) | 2/13 (0) | 8/10 (0) | 2/10 (0) |
| TV | 6/13 (2) | 1/13 (0) | 9/10 (0) | 5/10 (0) |
| Comics | 9/13 (0) | 2/13 (0) | 9/10 (0) | 4/10 (0) |
| Audiobooks | 6/13 (1) | 2/13 (0) | 6/10 (0) | 3/10 (0) |
| Music | 8/13 (0) | 2/13 (0) | 8/10 (0) | 2/10 (0) |
| Cross-media stress | 7/16 (3) | 4/16 (0) | 1/12 (1) | 1/12 (0) |

Drafting needs 80 correct links. Even if the two methods found entirely different correct links, together they could supply at most 66. Combining their current proposals cannot close the gap. Companion needs 62 correct answers. Its compact model got 48 of 60 regular answers and 1 of 12 stress answers. Fixing every remaining stress miss alone would bring it to 60, still below the gate. Keep these cases closed to tuning and keep manual workflows available.

### Blind comparison

An independent author wrote 120 new synthetic cases per task without seeing the models or development material. Two Codex reviewers independently judged each shuffled set without the answer key. Five cases with unclear edition or continuity scope were replaced before scoring. Both reviewers independently endorsed the replacements. All 480 final votes agreed with the key. The normalized text audit found no exact reuse from previous packs. No eligible statement or question matched a training example after the name substitution check. These checks cannot exclude semantic similarities or establish what appeared in pretraining. These were agent reviews. Human evaluation is still outstanding.

The code, [training examples](../../tools/world-review/cpu/extra-lessons.mjs), artifact digests, thresholds, labels and orders were frozen before scoring. Library controls reproduced packet and citation decisions on all three orders. Both approaches saw the same first order. Neither received labels or family information during selection. The compact models use 28 dimensions with 621 statements and 577 questions. The [MiniLM adapter](../../tools/world-review/cpu/minilm.mjs) uses [the pinned AVX2 graph](https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2/blob/1110a243fdf4706b3f48f1d95db1a4f5529b4d41/onnx/model_quint8_avx2.onnx) and ranks the same examples by centered cosine similarity. Its pretrained weights stayed fixed. The earlier run used different cases and a different compact representation, so it cannot isolate the effect of extra training.

### Resource comparison

| Task and method | Model and index bytes | Setup (ms) | First / median / p95 (ms) | Peak process MiB | Browse p95 off / on (ms) |
|---|---:|---:|---:|---:|---:|
| Draft · compact | 248,115 | 139.5 | 4.536 / 0.156 / 0.293 | 52.8 | 1.578 / 1.581 |
| Draft · MiniLM | 24,477,127 | 635.2 | 10.347 / 2.484 / 4.189 | 135.7 | 1.588 / 1.619 |
| Companion · compact | 229,565 | 124.6 | 3.722 / 0.124 / 0.214 | 52.7 | 1.584 / 1.617 |
| Companion · MiniLM | 24,409,504 | 589.0 | 7.443 / 2.012 / 2.569 | 135.3 | 1.569 / 1.607 |

Each run used a fresh below-normal priority Node 26.15.1 process on a Ryzen 7 9800X3D. ONNX Runtime 1.24.3 used the CPU provider with a single inference thread. No GPU, service requests, credentials or personal titles were used. The 23,046,789-byte encoder and tokenizer files were downloaded and checked locally. Setup includes compact training or loading the graph and indexing the examples. Selection includes scope checks. Peak memory includes the runtime, setup, pack and scoring. The [runner notes](../../tools/world-review/README.md#cpu-only-comparison) explain model size accounting.

Separate repeated development inputs took 234 and 140 ms of process CPU time over 20,000 iterations for compact drafting and Companion. MiniLM took 516 and 453 ms over 500 iterations respectively. The shorter compact sample was below counter resolution. The paired workload used generated frames and catalogue browsing in a separate process for 30 seconds alone and 30 seconds alongside selection. No stalls occurred. Each pair stayed inside the 10% browse limit. These results cannot establish actual playback performance or minimum hardware. Representative low-end hardware, human effort, physical phone, spoken accessibility and attended release checks remain open.

## CPU cross-encoders

**End this evaluation round with both features disabled.** The drafting model proposed 13 incorrect links, including suggestions on four unsupported cases. Companion selected references for two unsupported questions and missed 33 supported answers. Both stayed under the 256 MiB test budget. Drafting also exceeded the browsing regression limit. Neither qualifies for personal content or activation under the [existing gates](world-qualification.md#c2).

| First pass | Correct / proposed | Precision | Correct / expected | Recall | Valid empty | Denied before selection |
|---|---:|---:|---:|---:|---:|---:|
| Schema 2 drafting | 75/88 | 85.2% | 75/94 | 79.8% | 20/24 | 24/24 |
| Companion | 39/41 | 95.1% | 39/72 | 54.2% | 22/24 | 24/24 |

Each returned valid shapes for all 96 eligible requests. Both stopped after the first pass. Drafting missed the 95% precision floor, needed five more correct links to reach 85% recall and fell three short of 23 correct abstentions. Offering every draft candidate would have included 87 incorrect rows. Fewer wrong proposals cannot establish practical value while recall fails. Companion met precision but needed 23 more correct selections and one more correct abstention. No timed human comparison took place.

| Medium | Draft correct / expected | Wrong links | Unsupported cases answered | Companion correct / expected | Wrong references |
|---|---:|---:|---:|---:|---:|
| Books | 8/13 | 1 | 1 | 3/10 | 2 |
| Movies | 10/13 | 4 | 1 | 5/10 | 0 |
| TV | 10/13 | 4 | 0 | 4/10 | 0 |
| Comics | 11/13 | 1 | 0 | 7/10 | 0 |
| Audiobooks | 11/13 | 0 | 0 | 5/10 | 0 |
| Music | 11/13 | 1 | 1 | 7/10 | 0 |
| Cross-media stress | 14/16 | 2 | 1 | 8/12 | 0 |

### Review and controls

A separate author created two new 120-case synthetic packs. Two independent Codex reviewers judged shuffled worksheets without the key. Two cases with unclear edition scope were replaced. Before scoring, Library's packet check caught one additional drafting fixture that retained a name absent from its evidence. The author replaced it and both reviewers independently checked all replacements. The original failed input check remains in the local audit trail. No model had scored the pack. The final freeze bound the corrected inputs, orders, votes, code, artifacts and thresholds. All 480 judgments matched. Production packet and citation controls then passed on all three orders.

The normalized text audit found no exact reuse from earlier packs. Masking names revealed shared wording with the compact verifier's training material for 4 of 181 eligible draft statements and 5 of 96 questions. Pretraining overlap is unknown. These were agent reviews. Different synthetic packs preclude a direct comparison with earlier runs. Keep the scored material closed to tuning.

The [pair selectors](../../tools/world-review/cpu/cross.mjs) compare each statement with a proposed relationship or a question with a rendered visible fact. The existing compact model may veto a conflicting direction. It cannot substitute a choice. The [operator notes](../../tools/world-review/README.md#cross-encoder-comparison) identify both pinned quantized AVX2 graphs, dependency versions and selection thresholds. Neither path is wired into Library services.

### Performance and stopping decision

| Task | Model bytes | Setup (ms) | First / median / p95 (ms) | Peak process MiB | Browse p95 off / on (ms) | Extra stalls |
|---|---:|---:|---:|---:|---:|---:|
| Drafting | 84,427,556 | 682.0 | 31.775 / 9.893 / 19.653 | 221.5 | 1.793 / 2.323 | 0 |
| Companion | 24,143,007 | 434.9 | 19.677 / 7.515 / 11.347 | 119.9 | 1.934 / 1.819 | 0 |

Node 26.15.1 and ONNX Runtime 1.24.3 ran each task in a fresh below-normal priority process on a Ryzen 7 9800X3D with one CPU inference thread. No GPU, credentials, service requests or personal titles were used. Model bytes count the graph, tokenizer files and compact verifier. Peak memory includes the runtime, setup, scoring and test pack. Selection includes scope checks and excludes initialization. A separate 100-iteration development loop consumed 422 ms and 452 ms of CPU time respectively.

Generated frames and synthetic catalogue browsing ran in a separate process for 30 seconds alone and 30 seconds alongside each task. The 29.5% increase in drafting browse p95 fails the 10% limit even though the absolute difference was about half a millisecond. A single pair cannot establish a typical slowdown or speedup. The measurements do not certify low-end hardware or real playback.

The evidence supports a decision to stop this series of model comparisons. Retain manual editing and existing local lookups. Revisit assisted selection only with a materially different proposal, independent development evidence and new reviewed cases. The [release checklist](world-delivery.md#release-checklist) still applies separately to each task.
