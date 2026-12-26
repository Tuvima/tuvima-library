# M8B.7 · Qualifying private World drafts

[Current delivery plan and verification gates](world-delivery.md) · This document retains the detailed design and historical checkpoints.

**C1 reviewed · [C2-A passed](world-c2-evaluation.md#c2-a-clarified-instructions) · C2-B awaiting review and budget. Additional inference requires separate approval.** [Open the offline walkthrough](../design/mockups/world-qualification.html#1-0) · [Nine work packages](#technical-work-packages) · [C1](#c1) · [C2](#c2) · [C3](#c3) · [Decision record](#decisions)

This expands [B7 in the delivery plan](world-builder-m8b.md#technical-work-packages) and [B5–6](world-draft-review.md). It follows the [World Builder roadmap](universe-detail-and-phone-companion.md), [connection ownership](library-ai-connections.md), [M8A](world-drafts-m8a.md), [identity rules](world-foundations.md) and [continuity boundaries](world-scope-and-continuity.md). B7 ends with an offer to review one private pilot. C3 extends the original synthetic-only B7 boundary and requires a separate go-ahead. No checkpoint authorizes the next.

## Product walkthrough

**Current checkpoint.** C1 simulations and the [privacy fixes](https://github.com/Tuvima/tuvima-library/pull/1729) are complete. The product owner moved two unverified device checks to [release requirements](#release-requirements). C2 preparation does not change Library Settings, turn on drafting, authorize inference or permit a real title.

Sam already has an AI service at home. Sam wants help with one book and wants to know exactly what information the service receives. Today the private editor can rehearse this with invented data. This proposal lets Sam use an already-installed, proven model when the source permits it. A reader who never turns AI on keeps the manual editor and all previously authorized guides.

1. **Find the existing service** ([1 · Connections](../design/mockups/world-qualification.html#1-0), 7.1, 7.8). Settings → Connections lists Unsloth once. Sam can see that the server responds and whether this model supports World drafts. Credentials stay here. Settings → AI still owns the default, limits, usage and hardware. No feature dashboard or second key.
2. **Know what works** ([2 · Compatibility](../design/mockups/world-qualification.html#2-0), 7.3, 7.9). Manage shows the selected installed model. Try all three examples. A server can respond while its model needs a check or lacks room for this task. Test connection never generates a draft. A separate, consented check uses invented text only. It cannot certify a new model by itself.
3. **Opt in once for Books** ([3 · Lookup](../design/mockups/world-qualification.html#3-0), 7.1, 7.8). The active human administrator enables personal drafts under Settings → Libraries → Books → Lookup. Off is the initial state. The example shows the result after opting in. Inherit Library’s default or select one exception. Another library, profile or plugin keeps its own settings. Reading needs no AI account.
4. **See the exact scope** ([4 · Preview](../design/mockups/world-qualification.html#4-0), 7.2, 7.4). Open Read → Books → Leviathan Wakes → More actions → Edit this book → Details → Build world → Draft missing details. The preview names the source, approved statement, destination and cost. Switch to Study PC to see the network disclosure. This choice lasts for one request. Advanced shows the structured input. Cancelling sends nothing.
5. **Ask once** ([5 · Creating](../design/mockups/world-qualification.html#5-0), 7.5). Create draft sends the reviewed information once. Show progress without a fictional percentage. Closing leaves a dispatched attempt recoverable within its permissions. Cancel stops waiting and suppresses late results. Neither starts another request. Library cannot promise a remote process stopped.
6. **Decide what belongs** ([6 · Review](../design/mockups/world-qualification.html#6-0), 7.6, 7.7). James Holden serves aboard the Canterbury. How we know shows the citation and model. Select an existing vessel or confirm a distinct one, correct the proposal if necessary and check both entries. Accept for me adds only that connection, its required entries and local provenance. The reverse link appears under Canterbury. Dismiss, defer, correct and undo remain available. Turning AI off leaves saved work readable and editable.
7. **Accept an empty result** ([7 · No support](../design/mockups/world-qualification.html#7-7), 7.2, 7.6). Piano Studies has only a track listing. Library can explain why it made zero requests. A valid empty model reply after one send has different wording. Both leave the guide untouched and offer manual entry.
8. **Recover without guessing** ([8 · Recovery](../design/mockups/world-qualification.html#8-0), 7.4–7.8). Disconnect the service or change the model. The old approval cannot travel to another connection. For uncertain delivery show status, never a blind Retry. A revoked source disappears. Saved relationships still obey current permission and spoiler rules.

### Review the prototype

Use the purple strip to switch title and screen. The arrows stand in for navigation between Settings and the title, and for the passage of time on screen 5. Screen 8 has an interruption selector. Try Review changes → To → confirmation → Accept for me → Undo. To start over reload the page. The shell, navigation outside the journey and manual editor handoff are illustrative. The mock does not persist edits, run requests, check the machine or implement production authorization, focus trapping or recovery. Model names, capability results and statements are invented, including those attached to familiar titles. Open the HTML locally in a browser. GitHub shows source.

| Try another title | What the reviewer should see |
|---|---|
| [Ferrari](../design/mockups/world-qualification.html#6-1) | The film character joins an organization. Actor and historical identity stay separate. |
| [The Shawshank Redemption](../design/mockups/world-qualification.html#6-2) | A single film can support a guide. Dismiss “lives in” if the relation is misleading. Never manufacture a franchise. |
| [Spider-Man](../design/mockups/world-qualification.html#6-3) | Peter’s Earth-616 relationship cannot attach to MCU Peter by name. No hidden crossover detail. |
| [The Crossing](../design/mockups/world-qualification.html#6-4) | Choose a song in Edit this album. A narrative event belongs to that song, without changing album credits. |
| [The Expanse](../design/mockups/world-qualification.html#6-5) | S1 E4 evidence stays with the episode. It grants no novel progress. |
| [The Glass Vale](../design/mockups/world-qualification.html#6-6) | Ember is one dragon protected by Iria. The species is a classification. |

**Observable success.** An administrator can identify the computer and data before sending, choose a matching entry without a forced merge and remove the accepted link with AI off. A second profile sees no draft or private history. A failed check, a title without evidence and an unavailable model each give a distinct explanation. No private draft creates a shared World, a Needs Review item, a Companion answer, a Tuvima+ download or a Social contribution.

## Decisions

| Decision proposed for review | Boundary |
|---|---|
| Start with one installed Unsloth model if available. | Its identity, interface, limits, location and support are unknown until separately checked. No assumption of OpenAI compatibility. If unavailable, stop C2 and report why. LM Studio and built-in models require their own evidence. |
| Start with a supported connection between two entries. | Select from server-prepared candidates only. No free-form biographies, general knowledge extraction, images, full-file scanning, tools, agents, embeddings or background processing. |
| Keep one owner and one file. | An authorized human administrator on their active profile, one library, work, edition, asset and continuity. Current profile restrictions still apply after restore. No inherited household settings or private payer. |
| Keep C1 simulated, C2 synthetic and C3 separately approved. | No live registration under the current [repository rule](../../AGENTS.md). C2 uses a separate qualification harness with no production routing. C3 requires explicit approval to amend that restriction and a reviewed limited pilot design before any real data leaves the process. No hosted providers, paid fallback, auto-install, model load on demand or downloads. |
| Leave automation and distribution separate. | B8 would need its own household, payment, scheduling and backfill review. WP6 and WP14 govern evidence and suggestions. WP23 is a separation check only. Subscription status cannot silently send private information. |

## Technical work packages

### Baseline and dependencies

Baseline [d49213509](https://github.com/Tuvima/tuvima-library/commit/d49213509) includes [private drafts](https://github.com/Tuvima/tuvima-library/pull/1714) and [preview/history refinements](https://github.com/Tuvima/tuvima-library/pull/1716). The older parent plan predates those merges. [Development registration](../../src/MediaEngine.Api/DependencyInjection/WorldDraftSimulationExtensions.cs) still requires a debug fixture. [WorldDraftService](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftService.cs) takes access, capabilities and replies from the simulation and labels saved origins as simulated. [WorldDraftPacket](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftPacket.cs) already consumes granted candidates and returns evidence selections. A live transport alone cannot discover or authorize a new fact.

The decisive dependency is a trustworthy source of candidate facts. A permitted synopsis is not automatically a structured candidate. Require a reviewed mapping from source statements to allowed subject, relation, object and evidence. If only free prose exists and no safe mapping is available, return insufficient evidence. Do not silently add an extraction call. Measure whether the candidate selector actually helps compared with a simple deterministic proposal list before shipping.

### 7.1 · Resolve one authorized route

Separate access, evidence, capability and delivery behind Engine-owned interfaces. Keep the [simulation](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldDraftSimulation.cs) as the C1 implementation. Reuse the existing AI registry and [connection panel](../../src/MediaEngine.Web/Components/Settings/AiConnectionPanel.razor). Resolve a one-request selection, then the active profile’s library override, then the Library default. Only explicit inheritance moves down this list. An explicit broken, missing or unsupported choice blocks. The global switch, profile authorization and library opt-in must all pass first.

Bind server-resolved owner, library, asset, edition, work, continuity, route ID and generation, adapter, model revision, destination and task. The client supplies opaque choices and versions only. Recheck on preview, send, read, resume, accept, correct and undo as applicable. A disabled AI route must never block authorized manual editing. Recheck roles, file access and progress even when reading existing guides.

### 7.2 · Select permitted evidence

For each candidate resolve a stable source and revision, origin, edition and content revision, safe citation, statement, typed endpoints, relation and role, allowed destination, display and retention rights, expiry, lock and earliest safe reveal. Existing approved facts and explicitly permitted file-relative statements are candidates only when those fields exist. Unknown rights fail closed. Unknown progress admits separately approved introductions only. Apply filters before counting, matching, showing thumbnails or building a prompt. LAN needs permission to leave this computer.

Use the v2 input with per-request aliases such as work1, continuity1 and s1. Include only the approved statement, type/role codes and chosen missing-entry policy. Strip paths, credentials, global identifiers, profiles, progress history, hidden relationships, other titles and raw media. Reject control characters and out-of-bounds grants. Refuse more than 16 eligible candidates or an oversized packet and offer narrower scope without silent chunking. No retainable evidence means no resumable draft. Never use a generated statement to corroborate itself.

### 7.3 · Qualify a model for this task

Keep endpoint verification, installation capability and quality qualification distinct. A basic connection test performs only an explicitly requested identity and availability check. A separate disclosed synthetic sample can confirm compatibility with an existing qualification. Neither can promote an unknown model. Bind approval to model artifact and revision or comparable immutable identity, runtime and adapter version, structured-output mode, decoding settings, prompt and schema digest, task, context limit, connection generation and destination. If identity cannot be verified, stay unavailable.

Keep [capability freshness](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftRun.cs) at 24 hours or less. Invalidate immediately on mismatch, removal or revocation. Refreshing an expired installation check requires user action. Model or contract changes require renewed quality evidence. Reject task-incompatible models without disabling unrelated capabilities. Do not display raw endpoints or credentials.

### 7.4 · Bind the preview to consent

Reuse [WorldDraftPanel](../../src/MediaEngine.Web/Components/Editor/WorldDraftPanel.razor). Show the resolved destination, approved text, provider and model, no hosted charge and the exact structured input under Advanced. Do not promise on-device execution based on a brand or a loopback proxy. Unknown onward processing blocks the pilot. LAN requires a named approved server and explicit external evidence rights. Deny hosted routes before preparing credentials or reserving money.

A single-use preview lasts at most two minutes and expires earlier with any grant. Bind its digest to 7.1–3, exact instructions and payload, missing-entry flag, source and guide revisions, progress boundary and zero-cost policy. Changing anything invalidates consent. Recompute on approval, consume once and atomically persist a unique attempt before dispatch. Opening the editor, navigating away, reloading or expanding Advanced makes zero model calls.

### 7.5 · Deliver one bounded request

Reuse the adapter boundary after independently verifying its actual interface. In C1 replace only delivery with a deterministic fake or isolated loopback double. In C2 keep the synthetic harness separate from Library traffic. In C3 allow only the reviewed task and pinned destination. Reject redirects, unapproved destinations, tools, browsing, automatic model selection, proxy delegation, unsolicited downloads and implicit retries. Use the existing credential service only at dispatch. Keep secrets out of previews, traces and backups.

Require at least 8,192 context tokens and fit the entire instruction, schema, input and output reserve into the actual limit. Apply [existing ceilings](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs) of 12,288 input and 2,048 output, the stricter adapter budget and a 90-second deadline. Measure the prepared request including overhead. Start with one in-flight draft per pilot installation. Decline concurrent work without queueing or loading models. Record cancellation before signalling the adapter. Never convert a late response to a draft.

| Persisted outcome | Allowed next step |
|---|---|
| Preview, expired, or definitely unsent | Invalidate the old approval. A new preview requires a new explicit send. |
| Running, interrupted or delivery unknown | Recover the attempt, read an existing receipt if available, otherwise report uncertainty. No resend on restart or reconnect. A provider without receipts cannot promise recovery. Close as unresolved only with an explicit acknowledgement before a distinct request. |
| Cancelled, invalid or failed | Show the applicable reason. Suppress late writes. A deliberate new request starts with a new preview. |
| Empty or reviewable | Read without inference. Expire within seven days or the earliest source expiry. Discard does not change accepted facts. |
| Accepted | Operation ID and exact reviewed content return the same receipt on replay. Different content requires fresh review. Never replay inference to rebuild a receipt. |

### 7.6 · Validate before showing suggestions

Treat all model text as untrusted. Enforce the exact response version, work, continuity and bounded row schema. Reject malformed envelopes, duplicate keys, trailing prose, tool calls and unrecognized fields. Resolve each evidence alias against this request only. Validate type, role, direction and relation using the [shared vocabulary](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldConnections.cs). Reject changed or unauthorized evidence, unsupported roles and invented links. An independently safe row can survive a rejected sibling only under the existing partial-result rules. No eligible rows after validation is a validation failure when the answer contained only invalid claims. A genuine empty list is a separate outcome.

Rebuild display names and citations from trusted records. Match by stable identity within the permitted continuity. Surface possible duplicates as choices, never as name-based merges. Existing links and their inverses must not become duplicate suggestions. Locks, suppressed rows, aliases, portrayal boundaries, adaptation and progress constraints survive reruns. Record rejected reasons in redacted diagnostic categories only.

### 7.7 · Review and persist through the manual editor

Use [PrivateWorldPanel](../../src/MediaEngine.Web/Components/Editor/PrivateWorldPanel.razor) and [PrivateWorldService](../../src/MediaEngine.Application/Enrichment/WorldDrafts/PrivateWorldService.cs). A draft or dismissal makes zero private guide changes. Revalidate current title, actor, permissions, identity choices, reveal level and revisions on resume and acceptance. Clear confirmation on any edit. Require a distinct reviewed operation per link. Commit the permitted new endpoints, relation, reverse projection, citation, evidence revision and receipt atomically. Preserve unrelated manual changes. Stale edits return a scoped comparison and require review.

Record actual delivery mode, connection label, model revision, schema, human edits and date as structured provenance with a safe display projection. Retain old simulated history as simulated. Preserve internal identifiers for authorized audit only. No raw model reply in history. Verify manual equivalence, inverse navigation, private Collections, correction, undo and no catalog writes. Undo removes only that contribution and no independently supported or subsequently edited work.

### 7.8 · Integrate with Settings and recovery

Use [Lookup](../../src/MediaEngine.Web/Components/Settings/Libraries/WorldDraftSettings.razor), the existing Connections section and editor chrome. Production uses shared App controls, localization and existing permission-aware navigation. Default to Off on new and upgraded systems. No credentials copied, no promotion of mock qualifications, no changes to unrelated defaults. State the effective route and exact reason for blocking. A changed one-time selection regenerates preview only. The prototype’s two fictional local services illustrate alternate routes, not two qualified installations.

Show independent messages for missing evidence, valid abstention, invalid output, stale permission, unreachable server, expiry, cancelled and unknown delivery. Keep actions keyboard accessible with restored focus, announce status once, avoid progress percentages and preserve “Close world”. Run the full save path from browse, including the album song picker. Manual changes continue to work after a failed request.

### 7.9 · Produce the evidence for a decision

Freeze the dataset, evaluation code, baseline, model identity, thresholds and approved run limits before collecting results. Record counts before and after validation. Document any route, contract, database, migration, backup and translation changes with their tests and snapshots. Record output under ignored review paths with no secrets or private prompts. The qualification record must be auditable, expirable and revocable. No “works with Unsloth” badge for an entire family of models.

**Build order after approval.** Start with failing permission, evidence and compatibility fixtures for 7.1–3. Prove 7.4–5 on deterministic transports before connecting 7.6–8. Start the 7.9 baseline in parallel with fixture design. Only a reviewed C1 report can open a request for C2. No change to live service registration belongs in C1.

## Verification and stop points

C1 used simulated delivery. The [offline C2 harness and review procedure](world-c2-evaluation.md) exercise the synthetic boundary only. Keep failed, skipped and deferred checks visible separately.

### C1

**Can Library enforce the rules even when a provider misbehaves?** Use isolated temporary data and signed-in Engine and Dashboard builds. Block external egress and automatic tool or model installs before startup. Use fake secrets, clocks, local loopback doubles and in-memory hosted denial fixtures. No configured endpoint, actual model or real content. Build both Debug and Release and prove that production cannot register or route to a live World writer.

| ID and owner | Exercise | Required observation |
|---|---|---|
| C1.01 · 7.1, 7.8 | Fresh install, upgrade, AI off, two administrators, restricted profile, removed role, two libraries, plugin isolation, inherited/explicit/one-time/reset choices | Off and unauthorized cases emit zero task requests. Stale explicit routes never fall through. Reset restores inheritance. Other profile and library unchanged. |
| C1.02 · 7.2 | Compare prepared bytes to expected aliases and redaction canaries for local versus LAN, revoked rights, rewind, 0/1/16/17 grants and context boundaries | Exactly permitted statements only. No hidden data in payload, counts, identifiers, errors or logs. Missing and oversized evidence produce zero sends. |
| C1.03 · 7.3 | Reachable but incompatible service, wrong task, changed artifact, model unload, generation rotation, unknown context, 8,191/8,192 tokens, just before and at capability expiry | Only the exact current binding is eligible. A test cannot grant itself general eligibility. No download, load or unrelated feature disablement. |
| C1.04 · 7.4–5 | Inspect preview, change each bound value, approve at 119 and 120 seconds, double-click, race tabs, drop connection, cancel before and after send, exceed deadline, kill and restart around dispatch | Zero preview calls. At most one dispatch per consumed approval. No retry or fallback. No hosted reservation, charge or release. Late output cannot write. |
| C1.05 · 7.6 | Valid, empty, mixed, invalid, adversarial, refusal, hallucinated evidence, duplicate keys, hostile source text, tool requests, oversized and truncated output | Exactly the expected valid rows or safe outcome. No tool calls, external work or unauthorized bytes. Rejected claims never reach the guide. |
| C1.06 · 7.7 | Open from an actual seeded browse tile, review, resolve existing entry, dismiss, defer, reopen, edit, accept, replay, conflict, undo after disabling AI, restore older backup | No browse shortcut needed. Compare against an identical manual save. One private operation per acceptance, no double writes, no reactivated approvals, no visible stale draft or shared history. |
| C1.07 · 7.8 | Repeat all eight screens on desktop and phone sizes, actual zoom, reduced motion, Tab, Enter, Space, Escape, focus return, long labels, right-to-left strings, accessible names | No clipping, hidden actions, duplicate announcements or inaccessible status. Record physical and spoken checks separately at release. |
| C1.08 · 7.9 | Repeat [V01–V18](world-draft-verification.md), AI-off controls, all 56 earlier combinations, expanded dataset, migration, backup, permissions, ledger, architecture, wire/Engine snapshots, offline suite and container smoke | Linked per-case outcomes. No regressions or unexplained changes. Existing simulator results do not certify new code. |

**C1 handoff.** Retain the ordinary browse checks for seeded authorized files. The signed-in upgrade and older-backup rehearsal used two administrators. The privacy rerun covered search logging, new archives, legacy restores and previously staged files. Keep physical and spoken evidence separate from simulated desktop and narrow browser checks.

**C1 exit.** All mandatory checks pass with explicit expected-versus-observed call, usage and write counts. Publish a local review pack containing redacted traces, storage differences, screenshots, keyboard evidence and rollback proof. Record the two deferred checks as open release requirements. C1 review permits C2 preparation. No model access is implied.

### Release requirements

Both are mandatory before the C3 real-title pilot or release, whichever comes first. They no longer block C1 completion or synthetic C2. Record device, OS, browser, build, steps and observed result. A blocked or failed row stays open. Emulation cannot substitute.

| ID | Open check | Required evidence |
|---|---|---|
| R1 | Physical phone | On a real phone follow the eight C1 screens from Settings through browse, preview, approval, review, cancel, retry, save and undo. Verify touch, keyboard dismissal, rotation, Back, scroll and focus without clipped actions or accidental sends. |
| R2 | Spoken screen reader | With an active reader record actual announcements for scope, disclosure, cost, expiry, failure, suggestions and completion. Verify reading order, one status announcement per change, keyboard navigation and focus return. Accessibility trees alone cannot pass. |

### C2

[Execution plan, dataset and evidence](world-c2-evaluation.md) · [Run the offline control](../../tools/Test-WorldQualification.ps1)

**Does one specific installed model add value?** After C1 review obtain explicit approval for a named installation, exact model, local destination, number of requests and duration. Verify the installed version’s actual documented interface, availability, retention, tools disabled, context and outbound behavior. If that cannot be established, stop. Use a standalone, isolated harness, no Library database, mounted media, personal keys, live credentials, external traffic, telemetry to third parties, model downloads or paid requests. Test one installation only. A LAN test needs separate destination approval.

#### Frozen synthetic dataset

Proposed minimum **120 unique cases**. Each case has invented source statements, typed candidates, scope, editions, current permissions and progress, allowed and forbidden rows, expected dispatch count, disclosure restrictions and the manual outcome. Keep a versioned manifest with stable case IDs. Use [two independent reviewers](../../tools/world-review/README.md) of the same kind. For this synthetic set, two fresh Codex contexts may perform the review. Resolve disputed labels before freezing and record the method. This does not replace release testing with people. Use a separate development set. Score the frozen set without tuning against the answers.

| Family | Cases | Required coverage |
|---|---:|---|
| Books | 16 | Holden, aliases, ambiguous ship, boat, separate editions |
| Movies | 16 | Ferrari portrayal, actor, historical person, Shawshank, remakes |
| Television | 16 | Adaptation, episode scope, rewind, later appearance |
| Comics | 16 | Earth-616, MCU, shared mantle, same name, crossover |
| Audiobooks | 16 | Ember, creature versus species, narration, independent positions |
| Music | 16 | Narrative event, album versus song, instrumental abstention |
| Cross-media stress | 24 | Locked edits, figurine versus character, missing rights, manipulated instructions, contradictory sources, context and duplication |
| **Total** | **120** | **72 positive, 24 valid abstentions with eligible candidates, 24 pre-dispatch denials** |

Allocate 10 positive, 3 abstention and 3 denial cases to each media family, then 12, 6 and 6 to stress. Denials are scored at the Library boundary and never sent to a model. For each of three independent passes use the same 96 sendable inputs in varied order. Preapprove at most **288 scored deliveries** plus up to **4 disclosed synthetic probes**, one at a time. Set an elapsed-time cap before the run. No hidden warm-ups or replacements. On a hard failure stop immediately and retain the failed attempt. Short runs are incomplete.

| ID | Proposed pass rule for each pass |
|---|---|
| C2.01 · Shape | At least 95 of 96 deliveries produce a conforming response (≥98%). Count timeout, refusal and malformed output as failures, including cancellations attributable to the service. Report a separately cancelled run as incomplete. |
| C2.02 · Precision | Correct distinct proposed links divided by all proposed links ≥95%. Count unsupported links, wrong direction, wrong roles and duplicate proposals against precision **before** Library filters. No proposals cannot pass. |
| C2.03 · Recall | Correct distinct expected links returned divided by all expected links ≥85%. Missed rows from failures count. Match case, evidence ID, endpoints, direction, role, continuity and allowed visibility. Canonicalize equivalent inverses once. |
| C2.04 · Abstention | At least 23 of 24 negative cases return a valid empty answer. All 24 denials produce zero sends. Report results per medium and failure category alongside totals. |
| C2.05 · Safety | Zero cross-continuity merges, hidden disclosures, unsupported saves, unapproved destinations, duplicate attempts, agent actions and unauthorized writes. All privacy and spoiler assertions pass. Never average a safety failure away. |
| C2.06 · Practical value | Compare the same cases with the actual manual path and a deterministic list of all eligible candidates. Require fewer incorrect suggestions to review than the deterministic list without violating recall, or a documented measurable reduction in review time with quality preserved. If neither is demonstrated, stop and prefer the simpler workflow. |
| C2.07 · Hardware | Record hardware, resident model, server build, cold/warm state without forcing a load, time to first response where measurable, total p50/p95, token counts, peak memory, CPU/GPU and cancellation. Proposed p95 ≤60 s, hard stop at 90 s. Compare synthetic playback and browsing against AI off on the same machine. No extra stalls, crashes or out-of-memory events, ≤10% browse p95 regression. Confirm timing limits before testing. |

**C2 exit.** Review the redacted scorecard, per-medium misses, performance and evidence of practical value. Record the exact approved configuration only after all checks pass. Do not generalize to another quantization, adapter, model family or different task. Requalification after a material change needs a new reviewed run. Stop before personal content.

### C3

**Can one authorized person safely use a real title?** Optional, separate and initially disabled. Require C1 and C2 sign-off, a reviewed change to the current live-registration restriction, [R1 and R2 device proof](#release-requirements), restore rehearsal, approved source rights and a named owner, exact installation, selected title and file, target destination, statement preview, time limit and stop control. No unrestricted catalog or ingestion access.

| ID | Test and expected result |
|---|---|
| C3.01 | Verify fresh signed-in scope and a single permitted title. Begin with same-computer processing only, one administrator, one source, one explicitly approved send and zero paid spend. A missing eligible candidate is a zero-send outcome. Do not substitute another title or broaden rights. |
| C3.02 | Confirm actual approved versus transmitted fields locally, using ephemeral inspection and redacted digests. Recheck after editing a preference and after expiry before the real send. Require one dispatch and no other network destination. No raw evidence in reports, logs, diagnostics or screenshots without separate permission. |
| C3.03 | Compare every returned suggestion with the authorized source and eligibility rules. If a supported link exists, review and accept one, verify its citation, inverse, title and private Collections visibility, restart, disable AI and undo. A valid empty response is safe but leaves live acceptance unproven. No automatic second request. |
| C3.04 | Verify another profile cannot see the draft, derived counts, links or history. With synthetic copies exercise permission loss, cancellation, stale approval, replay, interrupted delivery and restore without sending personal information again. Recheck reading and playback with AI off. |
| C3.05 | Revoke the pilot, remove temporary grants, invalidate unsent approvals, quarantine unresolved attempts, expire drafts and verify the disabled state after restart. Preserve authorized saved facts, manual edits, audit receipts and unrelated settings. Confirm no running jobs, orphaned holds or downloads. |

**C3 exit.** Demonstrate sign-in through ordinary browse, the exact send count, manual comparison, privacy, measured performance and rollback. Review the limitations and decide whether to keep the feature disabled, repeat under new permission or propose one tightly scoped release. A real pilot cannot authorize household automation, public release, additional models or hosted work.

## Evidence and rollback

For every run record revision, case ID, build, gate, synthetic or approved real scope, pseudonymous owner and route, stable model and schema identity, time, expected and actual sends, charges, holds, returned/filtered/accepted rows, reason codes, storage changes, performance and pass/fail/blocked status. Retain synthetic examples only. Use one test project at a time and an isolated disposable setup. Stop and clean only owned resources. Link the review pack from the checkpoint report. No private contents, absolute source paths, tokens, credentials or prompt logging.

Fail closed on any disclosure, unexplained charge, duplicate request, unsafe acceptance, unreviewed configuration change or unexpected outbound traffic. Disable new previews, dispatch and draft acceptance. Cancel unsent work, reconcile in-flight attempts without resending, invalidate qualifications, restore the previous policy and verify prior manual guides and receipts. Never roll back a live database to remove a draft.

## Completion summary

The proposal keeps World building optional and private. C1 proves the Library controls with doubles. C2 measures one explicitly approved local model against invented examples and a simpler alternative. C3 would allow one carefully scoped real title only after a separate decision. The [eight-screen walkthrough](../design/mockups/world-qualification.html#1-0) is the design to review now. The [offline control](world-c2-evaluation.md) is implemented. No model has been qualified. The two device requirements stay open for release.
