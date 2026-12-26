# M7 · Companion answers

[Current delivery plan and verification gates](world-delivery.md) · This document retains the detailed design and historical checkpoints.

> **Status:** In progress · **Version:** 2 · **Last updated:** 2026-12-18 · **Related docs:** [Library AI connections](library-ai-connections.md) · [World Builder v18](universe-detail-and-phone-companion.md) · [Reading and listening alignment](../design/mockups/worlds-social/alignment-and-demand.md)

**First increment approved.** [M7 implementation boundary](#first-increment-handoff) · The interactive study includes future World examples. [Try Companion](../design/mockups/companion-m7.html#companion) · [Open Settings](../design/mockups/companion-m7.html#settings) · [Try edge cases](../design/mockups/companion-m7.html#scenarios) · [Build order](#build-order) · [Review choices](#review-choices)

Download the HTML file and open it in a browser if the repository shows source. The three views share a session. Reload to reset. Names, positions, guide entries, prices and replies are illustrative examples. Use the suggested questions or type “Who is this?” to try disambiguation. The mockup matches a few example phrases only. The preview does not open a Library session, read media, call a provider or save preferences.

## Approved release sequence

1. **Build now (M7.1–4 and M7.8).** Phone and tablet users can ask about the cast, a supported role, or their current title using authorized Library data. Sources identify credits and their limits. Manual positions never claim a scene. Keep local questions separate from personal provider preferences.
2. **Prepare now (M7.4–7).** Save the personal route, confirmation choice and narrow funding permission. Exercise the assisted boundary with fictional data and simulated providers. No live question dispatch. Preferences remain preparatory until the evidence gate passes.
3. **Wait for World Builder.** WP3–6 must deliver rights, continuity and verified reveal boundaries before any model sees user questions. WP8/10 add exact events, WP7/22 private notes and WP24/27 matched passages. Enable local, then hosted assistance independently. Test each on real devices before releasing that capability.
4. **Keep household involvement exceptional.** An administrator running plugins does not need to grant anyone access to AI. A personal allowance is only relevant if someone chooses to ask for assisted wording. Keep shared Companion funding collapsed under Server → AI, off for every profile. Never add a household-wide AI switch or a setup prompt.

## 1. Goal

Help someone understand a story without leaving the moment or learning what happens next. A person with a few local credits should get a useful first answer. More verified sources should make that answer richer. AI wording is optional.

## Product walkthrough

### 1. Join a viewing or pick a place by hand · M7.1, M7.8

Mira is watching *The Expanse*. She opens Companion on her phone, selects Living Room TV and sees the episode and the point the TV last confirmed. Pausing freezes the story feed. Switching to a different screen requires a fresh match. The phone cannot seek the TV. If a device disappears, the phone says so and removes timed details.

For a physical copy or an unsupported player, Mira can pick an episode or a chapter on a title she can access. This gives her general information and a clear **Manual position** label. It cannot prove which line she has heard. **Check:** choose Change source, switch to the book, and verify that television cast information disappears.

### 2. Get an answer even without a guide · M7.2, M7.3

Choose **Test cases → Credits only**. Ask “Who plays Holden?” A permitted role credit links James Holden to Steven Strait in this adaptation. Open the credit to inspect the source. Asking “Who is this?” offers names to choose from because a cast list cannot identify the person in the frame. If the role itself would reveal a twist, only permitted actor names appear.

**Check:** turn off all AI and optional lore services. The credit still works. Asking about a ship assignment returns a specific gap. There is no guessed relationship, cloud call, model download or requirement to create a World first.

### 3. Use a richer guide without spoilers · M7.2, M7.3, M7.7

Choose **Test cases → Follow the TV**. At 24:36, the example has a completed subtitle mention at 23:48 and a separate approved ship assignment revealed at 23:50. A mention proves only that the name was spoken. The relationship comes from the guide. Neither proves who is on screen. A confirmed scene bookmark could support that claim.

**Check:** inspect the two sources, rewind to 18:12 and watch both later details disappear. In Strict mode, reveal one authorized detail without unlocking adjacent facts, source previews or follow-ups. Closing the view clears the exception. Repeat in Balanced with a completed related novel and in Unrestricted with a restricted title. It never unlocks a restricted title. Switching to **My guide** shows Mira’s attributed note locally, separately from shared facts.

### 4. Choose assistance once for your profile · M7.4, M7.5

In **My profile → Preferences → Companion answers**, leave **Off** for direct answers or select **Use Library default**, built-in AI, or an eligible named service. The resolved destination is visible. Approve the chosen destination, permitted information and payer. Then return to Companion and ask a question. A separate action requests assisted wording. Merely following a TV uses no AI.

**Check:** use the Library default with Unsloth. Change the simulated default to shared Claude. Mira now needs to review it. Pinning Unsloth instead keeps her choice independent. Switch to Leo and verify his settings start off. Built-in AI must already be available or explicitly set up. Choosing an existing server never downloads a second model.

### 5. See what a cloud question would send · M7.4, M7.6

Choose an eligible shared service or a personal service from Linked accounts. Ask about the mention and select **Review before sending**. The sheet shows the exact question, supporting facts, destination, payer, available allowance and estimated hold. The question itself may contain private details. A short, completed subtitle excerpt appears only after separate permission and a rights check. Cancel keeps the sourced answer without sending.

**Check:** a confirmed request uses one connection and one budget. Pausing that budget, removing the key or exhausting the allowance leaves the ordinary answer usable. Nobody else pays. Mira is the example administrator. The mockup shows illustrative balances. For a shared server, the proposed permission rule below limits who may see real totals.

### 6. Change your mind during an answer · M7.7, M7.8, M7.9

In **Test cases**, turn on **Hold reply until I release it**. Approve an available service in Settings, follow the TV, ask about the ship and request assistance. Choose **Simulate rewind** while waiting. The reply is discarded. Repeat without rewinding and select **Receive reply** to compare the sourced answer with the separately labelled explanation.

**Check:** changing profile, guide, cut, session, spoiler permission or access while waiting cannot leak an old reply. A provider may still charge for a request already sent. Library records usage separately from displaying the answer.

## 2. Scope

The first useful release is a phone and tablet experience with direct answers, inspectable sources and honest gaps. Add local and paid wording independently, after the same safety checks pass. A follow-up is a new explicit lookup scoped to a visible subject. No permanent conversation, environmental listening, visual recognition, autonomous tools, player control or unrestricted library search.

This milestone does not author World facts, locate scenes by scanning a recording, publish guides or change subscriptions. It can consume accepted material from any permitted origin. M8 owns drafting. World Builder owns evidence, publication, matching, and shared guide authoring. A server without Tuvima ID, Social, contributions or Tuvima+ can use its own sources.

## 3. Decisions and proposed defaults

- **D1.** Keep local lookup available with assistance off. Every new profile starts off. Existing users get no automatic grant from an installed model, a default, a plugin or an existing taste approval.
- **D2.** Keep one personal choice in Preferences, linked from Companion. Connections owns shared credentials, Linked accounts owns personal credentials, and Server → AI owns the shared default and spending. No new plugin, Features tab, duplicate credential form or second budget. This proposal reconciles the older Settings wording in World Builder change 12 with the merged M6 controls.
- **D3.** Recommend a deliberate request for assisted wording after lookup. Confirm each cloud send by default. The profile may turn confirmation off after reviewing the exact route, payer and allowed data. Each request still requires an explicit action. Changing scope, profile authorization, payer, service or key restores confirmation and requires fresh approval. An external local server receives the submitted question too. Explain that a LAN server can forward information upstream. A failed route never switches models, inference location or payer.
- **D4.** Apply the [World Builder WP5 profile policy](universe-detail-and-phone-companion.md#wp5--build-answers-in-evidence-order-changes-13-6-and-1112) across Companion, Tuvima Lens, Beacon and bookmarks. Strict uses current work and progress only and defaults for children. Balanced adds previously encountered related details and defaults for adults. Unrestricted still enforces content permissions. Reveal one authorized detail locally without changing the profile mode. Clear exceptions and stale answers on context changes. Hidden information stays on the Engine.
- **D5.** Personal guide questions stay local and use the selected guide only. Do not send the note or question to a model. Generated wording cannot become evidence, create a bookmark, change progress or write to a guide.

## 4. What the person sees

| Situation | Companion response |
|---|---|
| No active device or accessible guide | Offer eligible devices or manual lookup. Use work credits when available. No guide creation prompt is required. |
| Two people share a name | Offer only permitted matches with adaptation and role clues. Ask the user to choose. |
| Waiting for a reply | Keep the sourced answer visible. Allow cancellation. No repeated requests from page refresh or playback updates. |
| Session expires or the server cannot verify access | Clear private and timed content. Show reconnect or choose a source. Keep general facts only while independently authorized. |
| No supported answer | Explain the missing credit, relationship, timing or edition match without hinting at the hidden fact. |
| AI unavailable, paused or denied | Keep verified facts. Explain the reason and offer the relevant settings link when permitted. No automatic paid retry. |
| Old answer open during a change | Clear invalid text, images, suggestions, announcements, clipboard actions and open details before rendering the new context. |

### Coverage by format

| Format | Safe starting point | Additional evidence required |
|---|---|---|
| Movie or episode | Correct work and role credits | Specific file and cut, track, offset and completed cue for a mention. A scene marker for presence. Confirm episode order before showing earlier events. |
| Ebook | Work and verified chapter | Edition-specific passage or bookmark. A chapter heading alone cannot confirm a reveal. |
| Audiobook | Recording and chapter, when known | Matched recording time. A cross-format link requires a verified edition pair and location. Never convert a percentage to a guessed time. |
| Comic or fixed-page book | Issue and edition | Verified page anchor. Claim a panel only with a panel marker. |
| Manual or physical copy | Selected accessible title and safe general facts | Manual placement is always labelled. No live cue, inferred play history or remote seek. |

## 5. Information and ownership

Keep the existing device selection and authorized profile preferences. Store only the new assistance choice, approved destination and capability revision, payer scope, cue permission and consent version. Reuse the protected credential store and M6 accounting. Keep new preferences separate from taste, drafts and background jobs. Upgrading leaves current playback and progress untouched. No reingest is needed for simple lookups.

The question, selected facts, temporary source labels and response exist only for the active interaction. No question text in URLs, history, analytics, ordinary logs, replay queues, exports or backups. Usage can retain permitted cost, timing and sanitized outcome records. A provider’s own data policy still applies. If the server restarts, forget the question and preserve unresolved financial holds.

## Build order

| Start now after approval | World Builder handoff | What it unlocks |
|---|---|---|
| M7.1 audit, M7.4 preference design and M7.8 screen shell | WP4 validates device support per client | Reliable live or clearly manual context |
| M7.2 fixtures, M7.3 credit-only lookup and gaps | WP3 and WP5 supply sourced facts and visibility checks. WP1, WP12 and WP13 establish identity and populate coverage where missing | Publish source-backed direct answers for proven questions first |
| M7.5 and M7.6 adapter tests against invented facts. M7.7 stale-response tests | WP5 supplies filtered evidence. WP6 agrees on allowed requests and verification | Local assistance first, hosted separately after payer and privacy tests |
| M7.8 source and chapter previews against fixtures | WP8 and WP10 provide verified placements and reveal ordering. WP7 and WP22 govern private guides. WP24 and WP27 provide optional matched edition positions | Enable only the relevant matched formats and personal sources |
| M7.9 harness and negative tests | Accepted evidence packs and device results for each supported combination | Review production readiness per format and route |

**The blocking handoff is a reliable answer to “Which facts may this person use here, and why?”** WP5 and WP6 are shared work. World Builder defines evidence, rights and reveal rules. M7 consumes them and owns delivery, connection consent and reply validation. Do not build a second knowledge store or wait for two separate implementations of the same provider controls.

Use World Builder’s stage 1 for sparse and rich direct answers, stage 2 for authored moments and stage 3 for verified live formats. WP9 imports, WP11 portraits, WP14 drafts, WP15–16 publishing and WP25–26 delivery are optional sources or later capabilities. None blocks the credit-only release. A missed handoff disables only the affected answer type. Keep user questions disconnected from real models until M7.7 passes.

## 6. Work packets

Baseline inspected on main at `0e84655af`. The parent [milestone sequence](library-ai-connections.md#build-sequence) predates the merged [M6 connections](https://github.com/Tuvima/tuvima-library/pull/1689) and [M6 refinements](https://github.com/Tuvima/tuvima-library/pull/1691). Reuse those controls. The packages below describe future implementation. Source links identify starting points.

### M7.1 · Prove the current session

**Change 1 · Standard · Start now with WP4.** Trace [Companion endpoints](../../src/MediaEngine.Api/Endpoints/CompanionEndpoints.cs), [session service](../../src/MediaEngine.Api/Services/Playback/CompanionSessionService.cs), [device contracts](../../src/MediaEngine.Contracts/Playback/CompanionDtos.cs) and [Dashboard state](../../src/MediaEngine.Web/Services/Companion/CompanionState.cs). Existing follow, manual and context routes already exist. The context lookup accepts work, chapter and seconds. Those inputs alone cannot establish a live viewing boundary.

Produce a client-by-format table covering active profile, playback session, asset and cut identity, track, offset, position, freshness and seek notifications. Resolve live context from the authenticated server session. Reject a forged future position, previous session or another profile’s device. Use the existing 45-second device listing window only for discovery. Define a tighter freshness rule for timed evidence from measured client reports. Until proven, degrade to general facts. A confirmed pause freezes time and still requires a valid session.

**Done when** play, pause, seek, stop, expiry, reconnect and switch tests record which clients support live claims. Manual selection never upgrades itself to live.

### M7.2 · Agree the World evidence handoff

**Changes 2–3 · Complex · Draft fixtures now. Integrate after M7.1 and WP3–5.** Extend [context reading](../../src/MediaEngine.Application/ReadServices/CompanionContextReadService.cs), [spoiler checks](../../src/MediaEngine.Application/ReadServices/CharacterSpoilerService.cs) and [context contracts](../../src/MediaEngine.Contracts/Playback/CompanionContextDtos.cs). Reuse the authorized display projection. Require the following from the World team before integration.

| Engine-only input | Required guarantee |
|---|---|
| Viewing context | Authenticated profile, session, work, adaptation, edition or asset, current position or manual marker, chosen guide and revision, permissions and spoiler state |
| Fact | Stable entity and typed claim, direction, credited role, applicable work and continuity, source kind and attribution, accepted status, rights deadline and permitted uses |
| Placement | Verified edition locator, reveal point or safe-general designation, matching track and offset for captions. Unknown timing cannot establish presence |
| Result | Eligible facts with safe links, disambiguation choices and explicit reasons for unavailable coverage. No hidden counts or inferred alternative guides |

Resolve aliases within the permitted adaptation. Filter both ends of each edge, supporting text, labels and art. Keep conflicting evidence distinct. Use the performer credited for this work rather than the first match for a character. Mark local-only and external-use rights independently. Assign fresh temporary handles to the permitted subset per question.

**Done when** a sparse credit, two performers for one character, two cuts, two tracks, a revoked guide, private notes and an inaccessible title all produce the expected authorized subset. Return no private text to a provider.

### M7.3 · Answer directly before offering assistance

**Changes 2–3 · Complex · Prototype against M7.2 fixtures. Release by WP5 coverage.** Extend the existing Companion route group and client. Use a read-only question operation with a bounded POST body. Accept the question and a current context reference. Resolve permissions, position and evidence on the Engine. Never accept a client-provided evidence list, authority or price.

Start with aliases, role credits and explicit relationships. Add supported earlier appearances, source-backed event summaries and completed mentions only as their sources pass. Offer a choice for ambiguous people. Distinguish ownership from viewing history. Personal notes remain attributed to the selected author. Return a direct answer, permitted source previews, optional next questions and an unavailable reason. “What happened previously?” must not include a synopsis that gives away the ending.

**Done when** direct lookups pass offline with every AI adapter disabled. No question or subtitle is written to request logs. Following a reference on the phone leaves playback untouched.

### M7.4 · Add the personal preference

**Change 4 · Standard · Start now with M6. Complete with WP6.** Reuse [AI routing](../../src/MediaEngine.Application/LocalAi/AiRoutingService.cs), [personal authorization](../../src/MediaEngine.Api/Security/PersonalScopeAuthorizer.cs) and [Linked accounts](../../src/MediaEngine.Web/Components/Settings/Overview/OverviewAccountsPage.razor). Add a separate Companion permission and task for eligible profiles. Do not infer it from permission to edit taste. Recommend default denial for restricted profiles until an explicit household policy permits the feature. Never expose inaccessible connections or credentials.

Persist Off, inherit, built-in or named connection per profile. Bind approval to effective service, model, owner, allowed fields, capability and policy revision. Pin named choices even when they match the default. A changed inherited route, rotated key, expanded data scope or revoked access requires fresh approval. A broken override stays blocked. Removing permission cancels pending work and invalidates results.

**Done when** two profiles can choose independently. A changed default pauses inherited assistance only. Switching assistance off, removing a key and restoring a transferable backup cannot resurrect a grant. No inference occurs during setup.

### M7.5 · Qualify local wording

**Change 4 · Complex · Build simulators now. Requires M7.2–4 and M7.7 before user content.** Extend the [built-in capability catalog](../../src/MediaEngine.AI/EngineRoom/AiAbilityCatalog.cs) and existing direct model adapters with a distinct sourced-answer capability. Test with a fictional packet and the exact model. A successful mood test alone cannot qualify it. Unsloth is a user-managed example, conditional on the exposed interface and model passing. No assumption that another server, agent or proxy supports the protocol.

Require bounded structured text, temporary fact references, cancellation, no tools and a response deadline. Prefer the direct answer when the model is missing, busy or incompatible. No background model acquisition. A personal guide never enters this path.

**Done when** instrumented local doubles show exactly one selected destination, zero hosted requests, no additional model downloads and safe handling of malformed output, interruption and a busy server.

### M7.6 · Add paid requests without sharing a payer by accident

**Change 5 · Complex · Prepare fake transports now. Requires M6, M7.2–4, M7.7 and WP6.** Reuse [cloud inference](../../src/MediaEngine.Application/Enrichment/CloudInference.cs), [provider requests](../../src/MediaEngine.AI/Connections/HostedAiClient.cs) and [spending reservations](../../src/MediaEngine.Storage/AiRoutingRepository.Cloud.cs). Today personal spending is limited to taste summaries. Add Companion as a separate interactive permission with its own selected connection. Preserve the prohibition on personal keys funding ingestion or another profile. Shared funding requires an explicit administrator grant as well as personal consent.

Build an in-memory preview from the exact bounded request. Include the submitted question, eligible minimal facts and temporary handles. Excerpts additionally require permission, rights, matching asset and track, corrected offset and a cue end at or before the verified position. With per-question confirmation disabled, prepare the same package and bind the same authorization internally on explicit request. When cue sharing is off, keep cue-only answers local. Exclude guide prose, user identifiers, paths, history, bookmarks, raw media, full subtitles and unrelated titles. Treat question and source contents as data. No provider tools or web search.

Issue a short-lived single-use approval bound to the request, authority, route, price revision, payer and boundary. Recheck before dispatch. If the package or estimate changes, preview again. Consume approval with the atomic hold. Deny a second click or replay after restart. Enforce pause, expiry, hourly, daily, monthly, token and individual limits. Reuse M6 request sizing, settlement and overrun protection. Discarding a late answer never erases an incurred charge. Keep uncertain sends held for reconciliation. Never replay the question.

**Done when** simulated OpenAI, Claude and Gemini transports each pass outbound field inspection, cancellation, last-budget races, refusal, response loss and key rotation. Cloud mode starts no built-in model. No model or payer substitution is possible.

### M7.7 · Verify each statement and discard stale replies

**Changes 3, 5–6 · Complex · Start with M7.2 fixtures. Required by both assisted paths.** Make this a shared Engine check for every adapter. While spoilers are hidden, constrain the response to a selection and ordering of allowed facts and relationships. Render locally from approved phrases. A real source handle attached to a new claim is insufficient. Reject unsupported implications, wrong performers, invented links, injected instructions and unknown handles. Even with spoilers shown, require support for every statement. Use the direct result if validation fails.

Record an interaction generation for the current profile, session, edition, guide revision, consent, spoiler boundary and question. Revalidate at dispatch, receipt and display. Ordinary forward progress can retain an answer only if its entire original evidence remains eligible. Never add later facts to a pending request. Seek, cut change, expired access, guide edits, new questions and profile changes invalidate outstanding work. Cancel where possible, remove visible details immediately and reject delayed replies even when cancellation fails.

**Done when** a fabricated claim citing a real credit, a malicious subtitle and a late response after each boundary change all fail closed. No hidden text appears in a link, image description, screen reader announcement or network response.

### M7.8 · Fit the existing screens

**Changes 1–6 · Standard · Start with the review fixtures. Complete per proven format.** Extend [Companion page](../../src/MediaEngine.Web/Components/Pages/CompanionPage.razor), [screen](../../src/MediaEngine.Web/Components/Companion/CompanionScreen.razor) and [device rule](../../src/MediaEngine.Web/Services/Companion/CompanionDeviceRule.cs). Keep device selection and existing context sections. Add the guide selector only when needed, one spoiler control, question field, source sheet, optional assistance and a link to Preferences. Keep supported source links accessible without hover. Make repeated live updates quiet and keep focus on the current control.

Phone uses a single column and a dismissible sheet. Tablet can use two columns. The wide mockup is a layout study. Preserve the existing phone/tablet entry rule (1A). Desktop Settings remains available. A TV is a playback source only. Remove every simulation control, fictional value and test profile from production.

**Done when** keyboard and touch can follow, ask, inspect, cancel, change preferences and return without losing safe context. Escape closes the sheet and restores focus. Narrow widths, long names, missing pictures and reduced motion remain usable.

### M7.9 · Demonstrate the release boundaries

**All changes · Standard · Start fixtures immediately. Complete after the relevant packets.** Extend the [session tests](../../tests/MediaEngine.Api.Tests/CompanionEndpointRouteTests.cs), [context tests](../../tests/MediaEngine.Api.Tests/CompanionContextReadServiceTests.cs), [screen tests](../../tests/MediaEngine.Web.Tests/CompanionScreenTests.cs) and [cloud simulations](../../tests/MediaEngine.Api.Tests/CloudAiTests.cs). Refresh endpoint, permission, rate-limit and wire inventories when implementation changes them. Record results per capability, adapter and format. An untested combination stays unavailable.

| Release check | Evidence required before enabling it |
|---|---|
| Direct | Sparse title, denied title, duplicate aliases, no guide and wrong adaptation. Compare expected text and links. Count zero model calls. |
| Live | At 23:47, 23:48 and 23:50 check the mention and relationship independently. Rewind to 18:12. Repeat with a shifted track, alternate cut, new device and expired session. |
| Local | Approved local service, busy service, unavailable model, wrong schema, delayed response and consent revoked mid-flight. Confirm no cloud, download or saved prompt. |
| Hosted | Two profiles, two payers, shared funding denied, personal selection independent of taste, cue consent on and off. Check bytes, request count, budget before and after, cancellation and no retries. Use simulations only unless separately authorized. |
| Privacy | Search logs, error messages, telemetry, backups and browser storage for unique question and cue markers. Attempt profile, guide, session, price and permission substitution. No disclosure. |
| Presentation | Phone, tablet and desktop Settings at normal and high density. Keyboard, focus return, screen reader, zoom, missing labels and reduced motion. Verify TV playback never moves. |

## 7. Local checks

After implementation, use authorized test media and profiles. Record pass, fail or unavailable, client version, format and a redacted screenshot for each. These are future checks.

1. Follow a real player from a phone, pause, resume, rewind, change devices and reconnect. Confirm old details vanish without waiting for the model.
2. Compare two cuts and two tracks at the same displayed time. Only a verified copy can show the timed quote. Repeat with a mismatched recording and page locator.
3. Try two household profiles and an expired private guide. Check source previews, images, screen reader text and navigation after each switch.
4. With separate permission, qualify an existing local instance using synthetic text. No model downloads. Disable networking for the built-in lookup test. Keep paid providers simulated.
5. Review the direct, local and hosted evidence separately. Ship only the combinations that pass. Do not treat this design review as a production test.

## 8. Risks and open questions

### Review choices

| Decision | Approved behavior |
|---|---|
| 1A · Devices | Companion remains phone and tablet only. Desktop Settings is available. |
| 2C · Confirmation | **Confirm before sending cloud questions** starts on. Turning it off never enables automatic requests. |
| 3A · Shared money | Administrator grants a specific profile permission to use shared funds for Companion only. Each profile still opts in. Plugin processing and personal keys remain independent. |
| 4A · Release | Direct answers first, then World evidence, then local assistance, then paid assistance. |

The key risks are disclosing a later event through an apparently harmless link, accepting plausible unsupported wording, and charging for stale work. The tests above must cover those failures, including the period between dispatch and receipt.

## First increment handoff

- **M7.1 and M7.8** reuse the existing form-factor rule, device follow and manual picker. The question panel resets when observed source, position direction, chapter, permission-filtered credit data or spoiler level changes. Existing Up to here / Everything controls retain their profile behavior. A new session-only reveal switch requires the World handoff.
- **M7.2 and M7.3** use a bounded, permission-checked local lookup. Only work-matched performer credits are eligible. No transcript, scene, note, graph or timing assertions. Ambiguous names request clarification. Current title and credit results link back to permitted source information.
- **M7.4** persists profile choices with confirmation on by default. Funding is separate and initially denied. These preferences are preparatory. Real model use will require a new capability approval after the World gates pass.
- **M7.5–7** exercise local and hosted transport doubles, temporary fact selection, payer checks, consent, late replies and unsafe evidence. No production question path builds a provider request. Full source rights, live transport qualification, cue handling and exact preview approval remain future work.
- **M7.9** verify the available slice with synthetic sessions, local HTTP and browser fixtures. Real devices, media and World sources remain separate checks. No hosted test requires paid calls.

## 9. Completion summary

**Available today:** device following, manual positions, basic context and M6 connection management. **Approved design:** this draft, a linked interactive screen study and a dependency map. **First increment:** direct lookup, profile settings and simulated assistance. World evidence and live question dispatch remain pending. M8 is separate.
