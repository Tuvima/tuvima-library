# AI connections across Tuvima Library

[Current delivery plan and verification gates](world-delivery.md) · This document retains the detailed design and historical checkpoints.

**M8A simulation foundation.** [Detailed plan and dependencies](world-drafts-m8a.md) · [Shared entry model](world-drafts-m8a.md#shared-world-model) · [Configure](../design/mockups/world-enrichment.html#settings) · [Browse](../design/mockups/world-enrichment.html#expanse) · [Review](../design/mockups/world-enrichment.html#review). [M7’s local lookup](https://github.com/Tuvima/tuvima-library/pull/1697) has merged. M8A implements the [simulation and safety checks](world-drafts-m8a.md#simulation-handoff). Live integration awaits World Builder in M8B.

**M7 review update · 2026-12-18.** The proposal below records the original design. [M6 refinements](https://github.com/Tuvima/tuvima-library/pull/1691) are now merged. See the [M7.1–M7.9 plan and World Builder dependencies](companion-answers-m7.md), [Companion preview](../design/mockups/companion-m7.html#companion) and [personal Settings preview](../design/mockups/companion-m7.html#settings). M7 is in progress. The first release uses local credits. AI question dispatch awaits verified World evidence.

Implementation proposal · v8 · Awaiting product review · No runtime changes shipped

**Review path.** [Product walkthrough](#product-walkthrough) · [Build sequence](#build-sequence) · [Execution mechanics](#execution-mechanics) · [First working release](#first-working-release) · [Sign-off](#product-review-and-handoff)

This document supersedes v1–5. Approval would start M1. Each later milestone needs the evidence in its exit column. A merged planning document does not complete a milestone.

Companion to the [World Builder plan](universe-detail-and-phone-companion.md), especially WP5–6 and WP12–16. Its evidence, rights, identity and publication rules remain authoritative. Packages A–F below belong to this proposal.

[M8B readiness review and implementation sequence](world-builder-m8b.md) · [Verification gates](world-builder-m8b.md#verification-and-stop-points)

## Product walkthrough

Connect an existing model once and use it across Library wherever it can safely perform the selected task. All six current text features and both proposed World Builder tasks are in scope. Today, turning on a feature can start a model download. A household with a working model server should be able to use these features without installing a second copy.

**First demonstration.** Connect a model server, select it once, enable only Mood tags in Description insights and add a book. Follow the result from its source through the chosen model to the displayed tags and usage record. Change the default while a second request is waiting. See exactly which work pauses, with no unexpected download or charge. The remaining features follow the same rules.

| Journey | Technical design | Delivery and demonstration |
|---|---|---|
| 1. Start without AI or upgrade | A, B, F | M1–M2, M4 |
| 2. Add a service and pick a default | B–D | M2–M4, M6 |
| 2a. Override one feature and leave its sibling alone | A–D, F | M4–M6 |
| 3. Ask a question safely | C–E | M7 |
| 4. Review a private draft | C–E | M8 |
| 5. Keep sharing separate | D–F | M8 boundary tests and separate World Builder delivery |

### 1. Start without AI (A, B, F)

On a new server every inference task reads **Off**. Add a book and it becomes available as usual. Trusted metadata, credits, ordinary metadata editing and bookmarks still work. The local World companion can answer from permitted facts with AI off. A missing detail can stay blank. Opening Settings, installing a plugin or signing in starts no inference or model download. Existing users see their previously enabled built-in features and a summary of what carried over.

**Launch journey (change 5, E and M8).** On an unlinked server choose **Build locally** for one book. Review a suggested link and optionally search a short audiobook window using an installed speech pack. Confirm a position yourself. With the network disconnected the accepted link and phone cue still work. When free contribution opens, review only eligible facts separately. Cancelling sends nothing. A qualifying contributor can import a manual snapshot. Later a subscriber can automatically match approved details with AI off through the owner’s linked server. Companion answers and general drafting can remain off.

### 2. Connect once and choose each use (A–D)

Use the existing **Settings → Server → Connections** for external services. Keep today’s provider accounts together and add an **AI services** section. When empty it offers one **Add AI service** action. Choose **My model server** or **Hosted provider**. For LM Studio, enter the address reachable from Library, check access, pick a loaded model and name it “Home GPU”. Library never copies its weights. Explain that even a nearby server may keep or forward requests.

Rename **Settings → Server → Local AI** to **AI** and keep its address. Open on **Default and usage** with one other tab, **Models and hardware**. The default starts at **None**. Offer **Built into Library** and eligible shared connections. Show the effective model, status and a **Manage AI services** link straight to the AI section of Connections. If setup starts here, **Add AI service** opens that same form and returns here with the new option visible. Saving a connection never selects it automatically.

For built-in processing, open **Models and hardware** to see installed files, download sizes, disk space, benchmark and resource limits. The built-in runtime needs no external account and has no card in Connections. Show installation controls only when requested. A household using external models can leave this tab alone.

For OpenAI, Claude or Gemini, use Connections to add, test, rotate or disconnect an administrator-funded key. Set shared spending limits and review usage on AI → Default and usage before enabling paid work. For a personal key use My profile → Linked accounts, subject to permission, with the same setup form and owner-only usage and limits. A personal key never appears in the server default list. See the destination, who can use it and which checks passed. Checking access and running a potentially billable sample are separate actions. Saving either leaves all unassigned tasks Off. Unsupported installations explain what is missing. OpenClaw users can connect a separately supported model server behind it. Onyx Studio by Tuvima awaits a verified interface.

Choose **Home GPU** as the Library default. This answers “Where should enabled features run?” Nothing turns on. When approving a plugin, its eligible features already say **Use Library default · Home GPU**. Review the data and frequency once during setup. No repeated provider selection is needed. Personal features still require the person's agreement.

### 2a. Use the same setup across Library (A–D, F)

Each feature has one place to change its connection. Connections shows a compact **Used by** count on each external AI service. Built-in usage appears under Models and hardware. Expand “Home GPU · Used by 2 features” to see “Series order · Suggest positions” and “Description insights · Mood tags”. Each line shows Default or Override, status and a link to the relevant setting. Keep this list read-only and limited to what the viewer may see. The default change preview also lists affected tasks, including any waiting for a default.

**Plugin example.** Open **Settings → Server → Plugins → Description insights**. A single line reads “AI connection · Library default (Home GPU)”. Expand **Customize** to see separate choices for Mood tags and Description analysis. Set analysis to Gemini and leave tags inherited. The collapsed summary now reads “Mood tags · Home GPU, Description analysis · Gemini”. Keep the existing vocabulary, schedule and plugin switch. Turning the plugin off stops both tasks and retains their choices. A single-feature plugin such as Series order needs just one selector.

**Features built into Library.** Put the choice beside the action or preference it affects. The following placements are proposed. Each row describes a different decision.

| Decision | Only place to edit it | What other screens show |
|---|---|---|
| Assisted companion answers for my profile | My profile → Preferences → Companion answers | The companion shows the current destination and a link to that preference. Ordinary sourced answers work with assistance off |
| Private World drafts | World Builder → Draft missing details → AI options | Label the choice “For my World drafts” and remember it across titles for this profile. The preview shows the destination and per-run cost |
| Automatic World enrichment for a shared library | Settings → Library → Libraries → selected library → World enrichment | The editor can show that background work is configured. Only an administrator can authorize its scope and funding |
| Personal consent for Taste summary | My profile → Taste | The Taste summary plugin owns its connection. The person sees the destination and can decline without changing the plugin for others |

Choose **Use Library default**, a named authorized connection or **Off** for an optional subtask. Use an existing enable switch where it already expresses Off. Selecting a named connection pins it even if it matches today's default. Returning to **Use Library default** clears that override. Show destination, data, payer and limits before approval. A profile choice never changes a shared job. For a new feature without a settings page, put **AI options** in its first-use or run dialog and keep it reachable afterward. Fixed local tools such as face matching get no connection picker.

**Changing the default.** Switch from Home GPU to another server. Before saving, see which inherited tasks can move, which need consent or lack a capability, and which overrides stay put. Approve eligible changes together after reviewing data, payer and price. Unapproved tasks pause. A personal consent decision stays with that profile. Clearing the default pauses inherited tasks only. A disconnected override stays visibly blocked until repaired or explicitly reset. No automatic fallback.

The six text features below are the target experience. Smart filing remains hidden until its ingestion hook is verified.

- **Clean filenames** can turn a messy episode name into a search title and episode number. Approve sharing cleaned filename text for the Movies and TV folders only. If that text might contain a personal note, leave this task Off and keep ordinary filename parsing.
- **Identify media type** can help distinguish a long music recording from an audiobook using technical clues. Keep folder names private. An uncertain answer still follows Library’s review rules.
- **Suggest series order** can propose where a newly added book belongs. See which other titles would be disclosed. Leave the suggestion pending until reviewed.
- **Choose mood tags** can use the existing server to pick tags from Library’s list. **Analyze descriptions** can use a different model for themes, warnings and a short summary. Opt into extracting contributor suggestions separately. A model mention alone cannot add a verified credit.
- **Summarize my taste** lets each profile preview broad preferences such as science fiction, books and the 1990s. Generate a sentence on request without sharing titles or play history. Other people’s settings stay untouched.

For example, run tags and series suggestions on the household server, use a hosted model for approved descriptions only and leave filename sharing Off. New imports respect those choices. Processing the existing library requires a separate preview of eligible items, skipped items, request count and cost ceiling. Switching provider shows which tasks would lose support before saving.

### 3. Ask about The Expanse (C–E)

Changes 3–5 work on an unlinked server. Automated Library alignment, hosted guide publishing and any future managed inference require their own permissions. The proposed free intake accepts selected facts independently of membership. Consent and spending controls remain independent.

Watching the show, ask “Who is Holden?” See the credit for this adaptation and any eligible links. If you request assisted wording, Library can use the question and the facts safe at this point. A completed subtitle cue requires separate permission. Rewind while waiting and the old answer disappears. If the model becomes unavailable, the eligible sourced answer remains, with a short explanation. No other model takes over.

### 4. Fill a book’s gaps privately (C–E)

Open *Leviathan Wakes* and choose **Draft missing World details**. Preview the novel, missing fields, permitted sources, destination, maximum charge and payer. A choice for the show never authorizes this action. Choose one run or explicitly allow a bounded background scope. Review a proposed ship, the Canterbury, and Holden’s role as executive officer against the book sources. Accept the relationship, decline the introduction and undo the change if needed. The ship and Holden show opposite views of one relationship. The show, playback reveal times and public catalog do not change.

### 5. Share deliberately or stay private (D–F)

Another eligible household can use a permitted imported record with AI off or use Tuvima+ automatic matching without enabling inference. A user can leave downloads off and draft privately. Saving a draft never submits it. A separate contribution review shows the exact public facts, sources and audience before sending. **Default and usage** shows counts, estimated and reported costs, failures and outstanding reservations. Disconnecting stops new requests and cancels queued work. Previously accepted edits keep their source history. Requests already delivered cannot be recalled.

**Product acceptance.** Set one default, override one of two sibling features in Plugins, change the default and verify only the inherited sibling moves after approval. Turn the plugin off and confirm neither runs. Demonstrate changes 1–5 including 2a with two profiles and two editions. Verify no built-in download for external-only use, no cross-profile spending and no publication from draft acceptance. Follow Used by to the one editable control. Change personal companion assistance from its preference and verify shared World jobs and other profiles keep their settings. Start setup from AI and from Connections. Verify one shared record, no automatic default change, a working return path and no external setup for built-in use.

## Technical investigation

Read-only source review. No configured service, credential, model or live database was used. The interfaces below describe proposed support, with no claim of interoperability testing.

### A. Inventory and responsibility (changes 1, 2 and 2a)

[AI registration](../../src/MediaEngine.Api/DependencyInjection/TuvimaAiServiceCollectionExtensions.cs) wires LLamaSharp and Whisper.net. [SharedAiRuntime](../../src/MediaEngine.AI/Infrastructure/SharedAiRuntime.cs) resolves native backends. [AiSettings](../../src/MediaEngine.AI/Configuration/AiSettings.cs) owns catalog, role selection, hardware, memory and plugin budgets. [LocalAiEngineRoom](../../src/MediaEngine.Application/LocalAi/LocalAiEngineRoom.cs) admits work by caller, queues, preempts, validates JSON and records outcomes. Keep these local resource controls.

[Four official plugins](../../src/MediaEngine.Application/Plugins/AiFeatures/AiFeaturePluginIds.cs) gate six features. [AiFeatureGate](../../src/MediaEngine.AI/Infrastructure/AiFeatureGate.cs) checks local readiness. [ModelAutoDownloadService](../../src/MediaEngine.Application/LocalAi/ModelAutoDownloadService.cs) uses AnyOn for TextQuality and a separate audio flag. HardwareBenchmarkBackgroundService and plugin availability also use broad local enablement. A remote assignment would otherwise trigger unrelated local work or fail a local readiness check.

**Eligibility rule.** Offer built-in, verified direct model servers and hosted providers for each text task below. Enable a choice only when the exact model can fulfill the output contract, the data may go to that destination and the user has granted that task. Explain the failing condition in the row. A local network address alone proves none of these. The source references describe current inputs. Filtering and grants are proposed changes.

| Feature and current caller | What a connection needs and what could prevent use |
|---|---|
| Smart Filing · ProcessStage → [SmartLabeler](../../src/MediaEngine.AI/Features/SmartLabeler.cs) | Structured title extraction from a filename stem. Parse season and episode locally first. Strip paths, release noise and identifiers locally. Require explicit permission for remaining filename text in named catalogued folders. Skip uncertain or private inputs. Validate title, year and episode against available clues. Retain local parsing on failure |
| Smart Filing · [MediaTypeResolver](../../src/MediaEngine.Ingestion/Services/MediaTypeResolver.cs) → MediaTypeAdvisor | Today the prompt includes filename and directory. Build a fresh packet from container, duration, bitrate, controlled genre and chapter flag. Use local folder priors. Require a bounded media type or unknown. Never let uncalibrated model confidence alone override a processor result. Enforce a short import deadline and preserve review thresholds |
| Series Order · [SeriesAlignmentRunner](../../src/MediaEngine.Application/Enrichment/SeriesAlignmentRunner.cs) → SeriesAligner | Send only target and series titles plus expressly permitted sibling context. The list can reveal ownership. If context is denied or too large and insufficient to decide, abstain. Require a nullable position and validated confidence. Preserve review gating, decimal ordinals, missing positions, editions and locks. Input list order is no evidence of canonical sequence |
| Description Insights · VibeBatchRunner → [VibeTagger](../../src/MediaEngine.AI/Features/VibeTagger.cs) | Title, category, genres, controlled vocabulary and up to 1,500 characters of eligible Wikipedia summary. Require classification in the input language. Validate, deduplicate and retain at most five allowed tags. Skip without a permitted summary |
| Description Insights · DescriptionIntelligenceRunner → [DescriptionIntelligenceService](../../src/MediaEngine.AI/Features/DescriptionIntelligenceService.cs) | Check provenance and destination rights before combining plot and description. Exclude private edits and unknown sources. Require enough context for structured themes, mood, setting, era, audience, warnings, pace and summary. Separate optional second call for people and roles with its own capability and cost. Keep unverified credits as candidates. Never infer spoiler safety or age permissions from output |
| Taste Summary · PersonalTasteService and ProfileOverviewReadService → [TasteProfiler](../../src/MediaEngine.AI/Features/TasteProfiler.cs) | Short text only. Compute locally, send up to three normalized genres, three media types and two eras. Never transmit raw labels, signal fingerprint, asset IDs, activity, dates or counts. Require profile opt-in and applicable household policy. Cache per profile and grant. Page reads must not trigger unapproved billing. Preserve local statistics and plain summary |
| Companion answers and World drafts | Separate capabilities and approvals under E. Grounded text support alone cannot qualify a model for structured drafts |

**Other consumers and boundaries**

- PluginAiClient and PluginAiGateway currently accept plugin-authored prompts or grammars. Existing Local AI permission stays local. Offer external use to plugins that declare a reviewed typed task, bounded fields with verifiable origins and an output schema. Require per-plugin, per-task and destination approval. The Engine builds requests from allowed data. Reject arbitrary prompts, opaque strings and unsupported grammars. Preserve permissions, quotas and priority.
- WhisperInferenceService has a local audio pack and no downstream World caller today. WP24 adds a separate built-in speech step for selected windows. An approved text server gets no audio permission. External transcription remains out of scope.
- DocumentOcrService and plugin image reading use local Tesseract. View’s DocumentSuggester uses local rules. External image reading would expose document pixels and require a separate privacy decision, page and language handling, confidence validation and Documents authorization. Keep existing processing local. Do not route Personal Space or Vault content through text grants.
- View FaceScanService and OnnxFaceEngine require biometric processing and consistent comparison vectors. Switching models could invalidate existing matches. Keep local permissions, assets and matching separate. HardwareBenchmarkService and model management remain specific to the runtime they manage.
- Ordinary search, metadata lookup, taste scoring, filing rules and playback need no inference connection. No autonomous tools, general chat or remote server administration.

[PromptTemplates](../../src/MediaEngine.AI/Llama/PromptTemplates.cs) couples several outputs to local GBNF grammars. Define provider-neutral typed input and result contracts per task. Retain local grammars, translate tested schema subsets for other adapters and validate all responses in Library. A provider requiring an object root can wrap a tag array. Test round trips. Never forward a rendered local prompt and attempt to redact it afterward.

### B. Task selection and runtime ownership (changes 1, 2 and 2a)

Keep [Settings navigation](../../src/MediaEngine.Web/Models/ViewDTOs/SettingsNav.cs) at /settings/ai. Use the current Settings navigation and update all internal links when changing tab names. Preserve access to runtime diagnostics and plugin allowances. Reuse [Local AI panels](../../src/MediaEngine.Web/Components/Settings/LocalAiSettingsTab.razor) for built-in files, runtime and hardware. Usage includes plugin allowances and provider spend. Keep [Plugins](../../src/MediaEngine.Web/Components/Settings/PluginSettingsTab.razor) as the sole owner of plugin approval, enablement, lifecycle and feature settings. Reuse an AppSelect-based control only at each task’s owning surface. Register one editor destination per task and scope alongside its capability and access rules. Reuse the same revision-checked [AI endpoints](../../src/MediaEngine.Api/Endpoints/AiEndpoints.cs) for plugin and native choices. Native tasks use their own permission and consent checks without synthetic plugin registration. Return a permission-filtered read-only dependency summary for connection owners, including status and authorized navigation targets. Keep blocked assignments discoverable after disconnection. Exclude private assignments from other users’ counts and links. Do not expose a second assignment editor through Usage or the default change preview.

[Connections](../../src/MediaEngine.Web/Components/Settings/MetadataSettingsPage.razor) currently loads ProviderCatalogueDto, filters by user-supplied credential fields and opens ProviderOnboardingDialog. Keep metadata behavior intact. Compose a separate AI list and setup dialog on this page with independent loading, empty and error states. A failed metadata catalog must not hide AI services or vice versa. Support multiple named instances per adapter and authorized keyless loopback even when HasAccount would exclude them. Reuse the existing card and dialog patterns. Keep AI model discovery, verification, grants and secrets in the AI service. Use a fixed internal return target and restore focus after save or cancel. Show affected authorized assignments before disconnecting. No duplicate inventory on AI.

[Official manifests](../../src/MediaEngine.Application/Plugins/AiFeatures/AiFeaturePlugins.cs) declare local_ai requirements. Migrate reviewed features to stable task IDs and capability requirements. Preserve AiInfer, token limits, schedule, audience, library restrictions and [approved, enabled and loaded checks](../../src/MediaEngine.Application/Plugins/AiFeatures/PluginAiFeatureSwitches.cs). Keep legacy local_ai requirements local. Smart filing declares hidden and returns no capabilities. Verify its ingestion-assist registration and a real import before exposing either task. Existing helper calls alone do not establish plugin availability.

Replace global LocalAiBlocked checks for migrated plugins with per-task readiness in setup, filters, badges, notices and job admission. Show “1 of 2 ready” when only one eligible task works. Do not block approval on missing local files for remote tasks. Show a download remedy only for opted-in built-in tasks. Keep new plugin tasks inactive until reviewed. Changes to requested data or permissions invalidate affected approvals.

Introduce an Application task router before prompt construction. Domain keeps feature contracts free of provider dependencies. Store these records separately from local hardware settings.

- **Connection** holds owner, adapter/version, approved origin, trust class, secret reference, credential generation and enabled state. A model binding records exact model/version where exposed, language, context/output limits, schema profile, test result and expiry. Unknown support stays unavailable.
- **Routing preference** stores one administrator-selected shared default connection or None and one choice per task and authorized scope. Inherit resolves the current shared default, Override references a fixed authorized connection, Off prevents dispatch. No implicit provider list. Bind each connection to a tested model or explicit built-in role mapping. Never select a personal key as the server default. Profile-owned choices apply only to personal requests. Shared jobs use administrator configuration exclusively.
- **Task grant** records allowed binding, payer, library/profile, trigger, fields, policy revision, consent time and limits independently from routing. Separate one-shot, new additions and confirmed backfill. Reject ambiguous overlaps. A personal grant cannot authorize server ingestion or write shared metadata.
- **Default change** preview and commit use expected revisions. Recompute only inheriting scopes. Require matching destination, model, payer and field approval before dispatch. Batch approval covers only choices the actor can authorize. Keep overrides and Off untouched. Invalidate affected queued work and discard stale responses without replay. Deleted connections leave blocked references until explicitly replaced. No compatible binding means a visible reason and repair action.
- **Execution** intersects feature approval, task grant, active permissions, input policy, capability proof and budget. Check on enqueue, before send and before applying results. The Engine resolves caller identity. Never accept a client-supplied payer or arbitrary provider payload. On mismatch return a typed skip reason. No second destination, hidden local call or automatic model upgrade.

Replace role checks in callers and background runners with task readiness. Retain role resolution inside the built-in adapter. Route approved local work through IAiEngineRoom. Keep external queues separate with per-owner fairness and interactive priority. Never preempt and replay a billed request. Include task, model, prompt/schema and policy revisions in generated-result fingerprints. Keep existing plugin retraction and user locks distinct from disconnect.

Compute installation demand solely from confirmed built-in selections. Resolve shared roles to one artifact, verify digest and existing shared files, lock per digest across workers, check space, resume safely and publish atomically. Show additional bytes before download. Never import an external server’s cache, request loading/downloading or delete weights on disconnect. Suppress local benchmarks, missing-model alarms and startup downloads for external-only use.

### C. Adapter evidence and safe setup (changes 2, 2a, 3 and 4)

These are separate protocol contracts. Pin a reviewed version and run recorded synthetic success, refusal and error fixtures before listing any model. Treat grammar, schema-constrained output, plain JSON, free text and timed transcription as distinct. A successful JSON parse alone cannot qualify a World writer.

| Connection | Interface evidence and decision |
|---|---|
| Built-in | Test local constrained decoding against each task schema and context size. Keep ordinary local abilities if strict World output fails |
| LM Studio | [Native model list](https://lmstudio.ai/docs/developer/rest/list) exposes loaded instances. [Structured output](https://lmstudio.ai/docs/developer/openai-compat/structured-output) uses POST /v1/chat/completions with response_format. Require a loaded instance, server-side automatic loading disabled and tested schema subset. If unavailable ask the operator to load it |
| OpenClaw | [Gateway documentation](https://docs.openclaw.ai/gateway/openai-http-api) describes agent execution and internal tools. Exclude the gateway even for probes. Omitting client tools cannot establish inference isolation. Allow a separately configured direct inference service only |
| Onyx Studio by Tuvima | No verified first-party inference contract located. Obtain versioned discovery, authentication, no-agent execution, forwarding, loading, cancellation, usage and schema examples from its owner. Keep unavailable until reviewed and tested. Do not infer compatibility from branding |
| OpenAI | [Responses structured outputs](https://developers.openai.com/api/docs/guides/structured-outputs) via text.format with strict JSON schema. Use a project API key. [ChatGPT billing is separate](https://help.openai.com/en/articles/8156019) |
| Anthropic Claude | [Messages structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs) via output_config.format and provider version header. Use an Anthropic API key |
| Google Gemini | [Gemini structured output](https://ai.google.dev/gemini-api/docs/structured-output) via Interactions response_format with JSON MIME type and schema. Use a Gemini API key. Pin supported API version and verify stateless operation before release |

Use native authentication headers, fixed hosted origins and direct model requests. No agent identifiers, tools, remote content URLs, persistent conversations, web search or file attachments. Disable storage where supported. Confirm retention, processing region, pricing, model pinning and input/output rights per provider before release. Do not promise zero retention or trust a LAN server’s upstream behavior based on its IP address.

1. Validate offline first. Only an administrator registers a server origin. Show Engine-relative localhost and container networking guidance. Allow explicit loopback or approved LAN host and port only, require verified TLS and authentication across LAN, restrict plain HTTP to explicitly approved loopback without secrets. Reject embedded credentials, query strings, fragments, arbitrary routes, metadata services, link-local, multicast, wildcard and unapproved addresses. Validate all resolved IPv4/IPv6 addresses on every connection, bind the socket to a validated address, retain TLS hostname checks and disable redirects and ambient proxies. Follow [OWASP SSRF guidance](https://cheatsheetseries.owasp.org/cheatsheets/Server_Side_Request_Forgery_Prevention_Cheat_Sheet.html).
2. **Check access** sends only a documented bounded read to the selected origin on explicit request. No network scan or automatic startup probe. If no safe metadata operation exists show Unverified. Limit time, bytes and frequency. Separate reachability, authorization, model availability and schema results. Never render provider error bodies.
3. **Run sample** previews fixed fictional input, model, maximum tokens and possible cost. Require explicit approval and budget before a single constrained request. Validate refusal handling and output locally. No household data, tools or retries. Invalidate proof on origin, key, adapter, model or schema change. Reconfirm destination changes with a new secret and fresh grants.

### D. Privacy, secrets and limits (changes 2–5 including 2a)

Reuse [ProviderCredentialForm](../../src/MediaEngine.Web/Components/Shared/Providers/ProviderCredentialForm.razor) for write-only entry. [ProviderConfigurationRepository](../../src/MediaEngine.Storage/ProviderConfigurationRepository.cs) illustrates encrypted value reads. Use [DataProtectionSecretStore](../../src/MediaEngine.Api/Services/DataProtectionSecretStore.cs) for owner-bound encrypted rows with separate access checks. IConfigSecretsStore handles configuration overlays. Do not reuse an unscoped provider key or put credentials in ai.json. Resolve only at authorized dispatch, bind to origin and generation, return configured status only. Exclude secrets and portable key material from exports, transferable backups, telemetry, exceptions, prompts and jobs. Test restore without keys as disconnected.

Rotate atomically, invalidate prior jobs and retest. Disconnect revokes grants, removes stored credentials, cancels pending and in-flight work where possible and discards late results. Explain upstream key revocation separately. Keep only restricted counts, timestamps, model, task, token totals, latency, payer, cost basis and sanitized outcomes in usage. Never log questions, evidence, cues, request bodies or raw output.

Give each task its own deadline, input and output maximum, request count and cost estimate. For ingestion, propose a two-second total advisory wait per file, including queueing. On timeout continue normal processing and discard late results. Prefer background batches for enrichment. Show both description passes in estimates. Reserve only selected work, cap each backfill and allow pause or cancel. On source, model or policy changes mark existing results for review without automatically rerunning the library. Remove filename, path and free-form reason logging from affected AI paths before rollout.

Proposed pilot ceilings per request are 4,096 input and 384 output tokens for answers with a 15-second deadline, 12,288 and 2,048 for drafts with 90 seconds, and 128 output tokens for samples. Enforce the smaller model limit including schema overhead. Reduce evidence only in complete units or skip. Start with one background request per connection and bound queue length. Apply hourly request, daily token and daily/monthly payer spend limits atomically across workers. Paid tasks remain unavailable until caps and a verifiable upper price bound including ancillary tokens exist.

Reserve worst-case cost before dispatch, reconcile reported usage and label estimates. Hold uncertain charges for reconciliation after timeout or crash. Honor Retry-After with bounded backoff only for known unprocessed requests. Never automatically repeat uncertain billable work. Persist deduplication keys and reservations across restart. Local work retains resource ceilings and plugin budgets.

### E. World Builder integration (changes 3–5)

**Ownership under WP14.** World Builder supplies the scoped evidence, schema, semantic checks and editor. The AI service validates transport and structure, enforces grants and limits, then returns a candidate to that owner. Metadata within Tuvima Library Services owns public identity reconciliation. For local-only tasks, block an unverified downstream route even when the first hop is on the LAN.

**Answers, WP5–6.** Resolve selected guide, profile, work, edition, performer, spoiler boundary and verified playback position in the Engine. Personal guide answers stay deterministic and guide-specific. Send only the submitted question, eligible facts with temporary handles and separately permitted completed cues from the correct asset, track and offset. Warn that the question itself goes to the destination. Exclude guide prose, history, paths, IDs, full subtitles and unrelated context. Treat all evidence as untrusted data. Require supported references per statement. With spoilers hidden render verified facts through local templates if wording cannot be proven safe. Recheck position, guide, session and permissions on return. Discard stale output. Never persist an answer as evidence.

**Drafts, WP12–14.** After identity resolution run permitted deterministic enrichment and independently enabled signed downloads first. Reuse IUniverseEnrichmentScheduler plus work-scoped jobs without a QID. Failed downloads never trigger paid work. Deduplicate by owner, grant, work, edition, continuity, evidence revisions, missing fields, language, schema, policy and binding. Skip unchanged or rejected proposals. Never block ingestion.

For external destinations, including LAN servers, build a one-work packet of temporary handles and public fields explicitly cleared for model use. Track display, caching, inference, export, redistribution and expiry separately. Unknown rights exclude the field. Never include private writing, book text, transcripts, media, bookmarks, paths, local IDs or profile data. The Engine retrieves evidence. Model output cannot grant rights, assign authoritative IDs, set spoiler timing or change permissions.

**Built-in processing only (WP24).** With explicit local permission, the Engine may use short permitted passages and temporary Whisper segments to locate evidence. Keep these inputs out of generic provider requests, telemetry, logs, durable job records and contributions. Bind processing to the built-in runtime and cancel if that binding changes. Never fall back to another provider. Keep only permitted local references, reviewed facts and confirmed anchors. Test cancellation, interruption, cleanup, playback priority and zero outbound requests with installed packs.

Use WP14’s versioned response with required workRef, continuityRef, entries, assertions, introductions, events and unresolved arrays. Allow empty arrays. Cap each at 16 items, text at 500 characters and evidence at four supplied handles per positive assertion. Reject extra properties, duplicate keys, dangling references, fabricated sources, invalid types, wrong continuity, unsupported predicates, tool calls, refusal or truncation as a whole. Compile each adapter’s supported schema subset and enforce the full contract locally. No prose repair.

For the novel example, bind work1 to the book and holden to its existing character. Source1 must support the role and source2 the description independently. A candidate new1 of subtype ship maps to an object. Stage holden → crew_member_of → new1 with role executive_officer. If a scoped Canterbury already exists, show the match evidence before creating another. A television credit cannot support this claim. A valid source handle alone proves nothing.

Resolve redirects, compatible typed IDs and verified work-scoped roles in order. Use immutable local placeholders for unresolved entities. Names and translations suggest matches only. Preserve explicit adaptation edges. Deduplicate normalized directional assertions by subject, predicate, object/value, qualifiers, scope, language and spoiler class separately from citations. Enforce transactional uniqueness, retain independent citations and count repeated model readings of one source once. Attach later QIDs in place. Support reversible redirects and splits, reindex links and flag ambiguous bookmarks.

Show the per-title diff in the existing editor with source revision, rights, generation method, model, schema, review state and conflicts. Only independently corroborated exact facts qualify for deterministic empty-field filling. Require review for generated prose, inferred edges and uncertain matches. Apply accepted rows atomically against expected revisions with undo and rejection memory. Preserve locked edits. A missing World fact stays out of Needs Review. Personal drafts remain private unless an authorized editor explicitly applies them to a shared scope.

**World access and exchange, WP15–16 and WP23.** Use [the hosted service boundary](universe-detail-and-phone-companion.md#wp23--enforce-the-tuvima-boundary-for-hosted-operations-change-23). Keep local World tasks and user-provided connections available independently. WP25 allows free reviewed submissions with separate consent and authority. The Social app checks contributor eligibility for manual JSON. WP26 uses Library Services and a local catalogue index for owner-authorized automatic updates. Matching works with inference off. Keep external AI, general drafting and companion answers separately disabled until selected. No remote fallback. Recheck hosted permissions on dispatch and receipt, suppress duplicate managed builds and never fall back to another payer. Distribute approved reusable records separately from private inference. Enforce source expiry and preserve the user’s independent edits.

For submission require fresh per-batch approval, authority and redistribution rights. Build a new allowlisted envelope of public or temporary references, typed facts, source revisions, rights, assisted flag and random nonce. Exclude private IDs, prompts, keys, raw output, media and activity. Use separate submit and receipt scopes, idempotency, moderation, correction and withdrawal. Saving, downloading and signing in cannot enqueue publication. A credited guide is a separate WP9 action.

### F. Migration and acceptance (changes 1–5)

1. For the current supported storage epoch, initialize routing once after plugin approval state is available and before workers start. Use a transaction and an initialization marker. New installations start with None. Pin previously approved active local tasks to Built-in within their existing scope. Preserve disabled plugins, existing audio selection, files, results and budgets. Pause ambiguous grants. No automatic backfill, new install or inferred external grant. Unsupported databases follow repository reset policy.
2. Follow M1–M8 below. To stop rollout, suspend new external admission, cancel pending work and keep unknown charges reserved. Preserve accepted artifacts. Recover a prior build only with its corresponding pre-change safety copy and workers stopped. Never open the newer schema with an older binary or reroute pending work.

| Acceptance suite | Required observations |
|---|---|
| Fresh install, repeated upgrade, safety-copy recovery and restart | Zero implicit inference and downloads. Four plugin mappings, six distinct tasks, independent audio and OCR, preserved locks and no duplicate weights across concurrent roles |
| Connections and AI | Test both setup entry points, cancel, two named instances, keyless loopback, independent catalog outages, personal key isolation and removal of the active default. Verify current settings links and no second credential editor |
| Default and plugin settings | Assert one editable location per task and scope, read-only dependency links, correct permissions and no private count leakage. Test reopening a native task after first use. Test None, inherited, pinned to current default, Off, reset, deletion, unavailable model, partial plugin readiness and disabling during a run. Reject stale saves and unauthorized personal-key use. Switching default during a job must never resend it |
| Six existing features | Run each with built-in, fake LAN and fake hosted bindings plus Off and unsupported cases. Capture field allowlists using planted private paths, user edits and activity IDs. Check episode parsing, type conflicts, series gaps, forbidden tags, second-pass opt-out, disputed credits and profile isolation |
| Mixed routes and backfill | Split tasks within one plugin across two destinations. Verify separate grants, no automatic historical run, capped cost, cancellation, slow import fallback to deterministic processing and no duplicate paid calls after restart |
| Routing and permissions | Built-in works offline. External-only runs with no local runtime. No fallback in either direction. Deny cross-profile funding, unapproved plugin requests and disabled features. Revoke mid-flight and verify no write |
| Synthetic transport capture | Compare exact allowed fields and auth origin per adapter. Block redirects, DNS rebinding, IPv6 bypass, agent paths, model substitution and oversized replies. Verify logs, backup and Dashboard responses contain no secrets |
| Capability and cost | Plain text cannot unlock drafts. Test unsupported schema, short context, missing model, 401, 429, timeout after send, restart and concurrent final-budget claims. At most one reservation succeeds for the last allowance |
| Companion and World | Rewind, change profiles, switch cuts and inject instructions into cues. Reject invented facts with real citations. Repeat the Canterbury draft, attach a later ID, merge, split, undo and retry a stale diff. One scoped edge, no TV leakage |
| Independence | Exercise all eight on/off combinations of inference, download and submission permission. No upload without batch review. Two isolated servers converge on a corrected signed revision with private edits intact. Reject tampered packages |

Use AI, Application, Storage, API authorization and Dashboard contract tests with fake transports. Review Engine and wire snapshot changes and backup classifications. Verify task explanations, keyboard access and mobile layout. No real keys or paid calls in CI.

## Build sequence

Milestones are proposed reviewable changes in dependency order. M1–M3 stay internal until M4 can demonstrate one useful feature. Use fake transports and temporary stores throughout development. Keep release controls closed for unqualified combinations. No provider credentials or paid calls are needed for automated acceptance.

| Milestone | Work and dependencies | Required evidence before moving on |
|---|---|---|
| M1 · Task contract | Define typed input, result, access policy and decision records. Implement a pure resolver with a fake binding catalog. Establish built-in behavior with the current six callers. No network or settings change | Decision table below passes. Local tests preserve existing outputs, plugin limits and deterministic fallbacks |
| M2 · Durable settings | After M1, add schema, store, revisions, startup initialization, grants and scoped API projections. Convert built-in readiness, download, benchmark and startup checks together | Fresh, interrupted and repeated startup, current-epoch upgrade and restored-copy tests. Remote-only fixture never requests a runtime or artifact |
| M3 · Safe execution | After M2, implement the admission ledger, cancellation, bounded transport, validation and LM Studio adapter. Preserve separate local queue. Add synthetic provider fixtures | Captured requests contain only approved inputs. Prove no redirect, load, agent invocation, duplicate dispatch or silent retry. Restart between reservation, send and result |
| M4 · First usable release | After M3, connect Server → Connections, AI, Plugins and Mood tags end to end. Include read-only dependencies, failure states, usage and mixed plugin availability | Run the [first working release](#first-working-release) demonstration. Review desktop, small screen and keyboard behavior before expanding |
| M5 · Existing features | After M4, migrate series order, personal taste, description analysis and its optional people pass. Complete and verify Smart filing's ingestion hook separately before exposing its two tasks | Per-task fixtures in A and F, a mixed import, no paid calls from page reads and no changes to locked or rejected results |
| M6 · Hosted and personal services | After M4, qualify OpenAI, Anthropic and Google independently. Deliver owner-only Linked accounts, spending limits, price bounds, reservations and denial messages before any paid route. Re-run M5 combinations as each qualifies | Two profiles and two payers, simultaneous last-budget requests, revoked credentials, unavailable prices, refusal and transport ambiguity. Publish only proven task/model combinations |
| M7 · Companion | After M4 and World Builder WP5–6 evidence and access controls, add profile opt-in and transient grounded answers. Hosted choices also require M6 | Rewind, switch devices, profiles and adaptations during inference. Only current, verifiable answers appear |
| M8 · World drafts | After M4 and WP12–14 identity, evidence and editor contracts, add structured drafts, acceptance and undo. Add WP24 local evidence search with a separately enabled Whisper step. Reuse M6 for paid work. Test independence from WP15–16 | One accepted edge appears in both directions. Repeated generation creates no duplicate. No implicit upload, catalog lookup or paid retry |

M5 and M6 can proceed independently after M4. Neither requires World Builder. A missing World dependency or lost hosted permission blocks the affected operations only. Hosted Metadata operations, moderation and entitlement delivery remain in the World Builder track. This track owns the isolation tests, with simulated catalog clients.

## Execution mechanics

### M1. Carry the task and its owner to the point of use

Keep [AiAbilityCatalog](../../src/MediaEngine.AI/EngineRoom/AiAbilityCatalog.cs) as the built-in mapping. A local role describes a resource, while a task states what information may be sent and what result is valid. Extend existing caller identities with stable definitions for companion answers, private drafts and library drafts. A connection selection alone conveys no authority.

| Proposed boundary | Responsibility |
|---|---|
| MediaEngine.Domain | Immutable task identifiers, scope and outcome values, feature-facing contracts. No transport, storage or Dashboard references |
| MediaEngine.AI | Typed task definitions, constrained local prompt builders, provider schema translation and response validation. Define an executor interface here so feature services need no reference back to Application |
| MediaEngine.Application | Implement the executor, resolve actor and grant, assemble approved inputs, reserve limits, dispatch and authorize writes. Register beside [LocalAiServiceCollectionExtensions](../../src/MediaEngine.Application/LocalAi/LocalAiServiceCollectionExtensions.cs). Inject fake clock and transport in tests |
| MediaEngine.Storage | Implement scoped repositories, unique constraints, transaction checks, recovery and reporting. Keep all network and model work outside database locks |
| MediaEngine.Contracts, Api and Web | Typed request and response records, authorization, redacted projections and one editable setting per scope. The browser cannot supply raw prompts, arbitrary transport headers or a payer identity |

For scheduled work, derive library scope from each owned item before reading evidence. Never use the last Dashboard profile. For interactive work, capture the authenticated profile, access revision and request cancellation token. Pass those explicitly through feature calls. The current tagger arguments omit library and evidence identity. Add a scoped request at the runner boundary. A generic local prompt cannot be converted safely to an external request after rendering.

Resolve in the order below. Return the first blocking reason and a permitted repair link. A ready result holds one immutable destination plus the revisions needed for revalidation. Return no secret. Use the same resolver for setup previews and actual work, with previews forbidden from reserving, downloading or invoking a model.

| Check | If it fails |
|---|---|
| Known task, authorized caller, current scope, approved loaded plugin where applicable | Denied or Disabled. Do not reveal another profile's configuration |
| Task choice Off, Inherit or Override | Off stops here. Inherit with None is Unassigned. An explicit missing override is Disconnected even if the default works |
| Active connection, exact verified model and required schema, language and context | Needs verification, Incompatible or Offline. No substitute model |
| Current grant covers destination, payer, trigger, fields and effective scope | Needs approval. A configured default cannot override a refusal |
| Evidence allowed for this destination and adequate for this task | Insufficient evidence. Skip before sending or charging |
| Same work already current, queued, rejected or awaiting settlement | Reuse valid scoped result or skip. Do not count a second request |
| Capacity, plugin allowance and atomic payer reservation | Busy or Limit reached. Expire interactive work at its original deadline |

### M2. Persist decisions and expose narrow commands

**Worked transition.** The default is Home GPU at revision 7. Mood tags inherits, analysis explicitly selects Home GPU and the people pass is off. Change the default to Gemini at revision 8. Only Mood tags needs a new destination grant. Until that grant exists it waits. Analysis keeps running on Home GPU, including queued work whose effective binding has not changed. The people pass remains off. Removing Home GPU now blocks analysis. It cannot inherit Gemini until the owner selects Use Library default and approves that use. Track effective revisions per task so unrelated changes never cancel valid work.

Proposed logical schema follows. Assign the next free numbered upgrade at implementation time. Use the repository's internal GUID BLOB convention, explicit non-null scope keys and partial unique indexes where nullable columns would otherwise admit duplicates. Add constraints for mode, owner kind and valid state transitions.

| Record | Identity and durable state |
|---|---|
| ai_connections and ai_connection_secrets | Connection ID, owner, adapter, normalized approved origin, selected model, generation, health and deletion marker. Store encrypted credentials separately, bound to owner, origin and credential revision |
| ai_capability_checks | Unique connection generation, model revision, adapter and schema version, tested capabilities, last check time and expiry. Never persist sample bodies |
| ai_default and ai_task_routes | Singleton server default plus unique task and scope choice. Store Built-in as an explicit destination. An absent choice means inheritance only for an independently approved task. Retain tombstones when a referenced service is removed |
| ai_task_grants | Scope, task, exact effective binding revision, permitted inputs, trigger, payer, policy version and revocation. Consume one-shot authorization atomically with reservation |
| ai_limits and ai_reservations | Payer, connection, time window, currency, integer cost units and token caps. One reservation per attempt. Keep unresolved liabilities until reconciled |
| ai_work and ai_attempts | Scoped deduplication key, source and route revisions, lease, deadline, status and sanitized outcome. Store references for background work. Never persist a companion question or raw request for replay |

Use synchronous Dapper operations inside bounded IDatabaseConnection.ExecuteWriteAsync callbacks. Apply compare-and-swap revisions for saves, leases, settlement and result publication. Refresh the generated schema snapshot, classify each table in [BackupTableClassification](../../src/MediaEngine.Storage/Backup/BackupTableClassification.cs) and exercise actual restore. Retain non-secret settings and accepted artifacts. Omit transferable credentials and live approvals. On restore invalidate verification and pause paid work until balances and credentials are rechecked. No restored attempt can dispatch automatically.

Proposed routes under the existing API version prefix. Reuse the current /ai group for administrator settings and keep personal actions under an authenticated current-profile resource. Existing AI status readers must not acquire secret management or spending authority. Explicitly authorize every operation and recheck ownership in Application.

| Operation | Proposed interface and observable behavior |
|---|---|
| Manage services | GET/POST /ai/connections and PATCH/DELETE /ai/connections/{id}. Owner-scoped equivalents under /me/ai/connections. Return masked status, model, revision and authorized dependencies. Write-only credential replacement increments generation |
| Check service | POST /connections/{id}/check or /sample relative to the appropriate AI root. Separate rate limits and explicit paid sample approval. No probes on browsing Settings |
| Change default | GET /ai/default, POST /ai/default/preview, PUT /ai/default. Bind preview to actor, proposed binding, affected revisions and short expiry. Reject stale approval with 409 and refresh preview |
| Feature choice | GET/PUT /ai/routes/{task} or /me/ai/routes/{task} with validated scope. Plugin enablement remains in existing plugin operations. Separate permission to grant billable or personal use. Server validates that the scope belongs to the task |
| Usage and limits | Preserve local /ai/usage summaries. Add scoped aggregate views and versioned limit updates under each AI root. Show unsettled amounts separately. Do not include profile names in shared feature dependency lists |

Return field errors for invalid combinations, a safe unavailable reason for an unverified model and a conflict for stale writes. Use opaque not-found responses for inaccessible private objects. Dashboard requests retain current Engine credential resolution. Provider credentials never become Dashboard service credentials. Check endpoint, authorization, rate-limit, Engine and wire snapshots.

### M3. Dispatch, settle and recover

Background work follows Queued → Reserved → Sending → Validating → Applied. An unsent item may finish Skipped or Cancelled. After dispatch, a known response may finish Refused, Invalid or Discarded. An ambiguous send stays Unknown until reconciled. Track money independently as Held, Released, Settled or Uncertain. A validated output can be discarded after a permission change while its charge remains settled. A terminal attempt is immutable. An authorized retry creates a linked attempt with a fresh reservation.

1. Select candidates within the authorized trigger and snapshot boundary. For new additions, record the activation watermark. For an existing-library run, page by stable addition time and item ID up to a confirmed upper bound. Persist a cursor per scope. Resuming must reach older items even when the newest page contains no candidates.
2. Build a local fingerprint of task, scope, item, edition, permitted evidence revisions, vocabulary, policy, binding and output contract. Separate this from the idempotency ID of an individual attempt. Keep rejected matches and accepted user edits across model changes. A changed fingerprint alone never starts a paid backfill.
3. In one write claim eligible work and reserve worst-case spend against every applicable cap. Capture the window at admission, use UTC boundaries and integer currency units, and never combine currencies. Do not double-charge the local plugin allowance already recorded through [IAiUsageRecordRepository](../../src/MediaEngine.Storage/Contracts/IAiUsageRecordRepository.cs).
4. Recheck revisions after queue wait. Acquire a single send lease and persist Sending before I/O. Resolve the secret just in time. Use a dedicated bounded HTTP client with automatic retry and hedging disabled for inference. Keep native text and OCR calls behind IAiEngineRoom. External-only work never enters its model loading path.
5. After response, settle the reservation once even if the caller has since lost access. Charge only the recorded payer. Store token counts and the applicable pricing revision. Validate separately, recheck scope and source revisions inside the final write and apply only a current validated result. A stale result can have a real charge. Show it as discarded without exposing content.
6. On restart, release expired unsent reservations when non-dispatch is certain. Treat interrupted Sending or a lost response as Unknown. Hold the reservation and block automatic retries. Present a reconciliation action to the payer with estimated maximum, reported amount if available and an explicit choice before another attempt. A crash after settlement must never trigger another paid call.

Bound concurrency by destination and owner, reserve interactive capacity and age queued background work fairly. Back off known unsent failures within the original deadline. Stop new admission on revocation. Signal cancellation to active calls, discard stale output and preserve audit facts. Distinguish skipped, refused, invalid and successful empty responses. Only a validated successful result can update a feature artifact.

## First working release

### M4. Prove the whole path with Mood tags

[Description insights](../../src/MediaEngine.Application/Plugins/AiFeatures/AiFeaturePlugins.cs) already schedules mood tags and description analysis separately. [VibeBatchRunner](../../src/MediaEngine.Application/Enrichment/VibeBatchRunner.cs) currently checks TextQuality before scanning, reads the newest 200 entries, passes the general description to a parameter named wikipediaSummary and records a fixed model role. This is the first conversion because it exposes all four issues with a small controlled output.

- Replace the local role check with scoped readiness and the page-zero scan with the bounded cursor. Trace the winning description claim, provider, revision and field-level model-input permission. A general description or WinningProviderId alone cannot establish rights. Omit private edits and unknown lineage. Do not fetch a substitute source silently.
- Build the outbound input from permitted category, title, genres, vocabulary and bounded summary. Keep entity, scope and source IDs inside Library. Record actual adapter, model revision, transformation and evidence with the resulting feature artifact. Preserve array storage, review thresholds, source attribution and locks. On a skip or malformed reply leave previous tags intact.
- Change setup, plugin badges and download notices together. If Mood tags is ready and the second task is Off, show that exact state without reporting a broken plugin. Report a partial failure only when another enabled task is blocked. Keep the existing switch authoritative.

**Demonstration script.** Use temporary data, two profiles, a fake LM Studio server and no installed text model. Start on AI, add Home GPU through Connections, save and return. Verify None is still selected. Choose Home GPU, approve Description insights with only Mood tags and add one permitted and one private description. Capture exactly one request. Return two allowed tags and verify their provenance and a single usage record. Repeat the scan and restart with no second request. Enqueue another eligible item, change the default and confirm the old queued work cannot send. Pin Mood tags to Home GPU and disable the plugin. Confirm no invocation or download. Exercise 201 or more records, including an eligible older item, in an explicitly approved backfill.

### M5–M8. Finish one caller at a time

- **Series order** must preserve review gating on sparse, fractional and alternate sets. Never treat the position of a sibling in an array as source evidence. Verify a refused proposal leaves existing order intact.
- **Taste** separates computing statistics from generating wording. ProfileOverviewReadService and PersonalTasteService read a scoped cached summary or plain text. Only an approved action schedules external wording. A profile switch during generation must invalidate display.
- **Descriptions** attribute each input before combining sources. Account for each pass separately. If the people pass fails, retain prior verified credits and report the partial outcome. Do not repeat a successful paid first pass.
- **Smart filing** tests ProcessStage and MediaTypeResolver with actual ingestion fixtures, missing runtime, private filenames and timeouts. Share the per-file deadline across both calls. Prove the ingestion-assist hook before making the plugin visible.
- **Hosted adapters** require golden synthetic requests, redacted error tests, a provider-specific price ceiling and review of terms at release. Disable unproven combinations. Keep provider-specific payloads out of feature code.
- **World** delivers the two E journeys independently. Use temporary evidence handles for generation and durable scoped IDs only inside Library. Preview per-title changes, verify undo and validate contribution isolation with no service subscription.

## Original product review and handoff

**Original decision, since accepted.** Approve M1–M4 as the first implementation target with Mood tags on a direct model server. Keep the remaining tasks in scope and use the M4 demonstration to decide whether the interaction is clear enough for wider rollout. The pilot ceilings in D are starting values to validate. No commitment to a paid provider, agent gateway or undocumented service is required.

**First implementation handoff.** Begin with the resolver and table-driven tests in M1. Preserve [local execution guardrails](../../tests/MediaEngine.Api.Tests/LocalAiEngineRoomGuardrailTests.cs), add route and restart races beside [existing queue tests](../../tests/MediaEngine.Api.Tests/LocalAiEngineRoomRaceTests.cs), and extend [feature persistence tests](../../tests/MediaEngine.Storage.Tests/AiFeaturePersistenceTests.cs), [wire tests](../../tests/MediaEngine.Api.Tests/AiWireContractTests.cs) and [Dashboard tests](../../tests/MediaEngine.Web.Tests/Phase7LocalAiTests.cs). For UI changes capture before and after at 1920×1080, a shorter desktop viewport and phone width. Record build, test, migration and sanitized request evidence with each implementation PR. No implementation checks are claimed by this plan.

## Plain-English completion summary

Manage external AI services alongside existing accounts in Connections. Use AI for the Library default, usage and hardware. Plugins keep their existing on/off and approval controls. Change each exception inside its plugin or built-in feature. Follow Used by from a connection to find the right control. Changing a default never silently moves private data or spending to a new provider. Existing installations keep their approved local behavior. Local World assistance remains available without membership. Contributing and receiving catalog updates are separate choices.
