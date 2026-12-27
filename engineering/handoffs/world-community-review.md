# World Builder web editing and community review

Product proposal for [contribution launch](world-contributor-launch.md) and [World Builder WP25](../specs/universe-detail-and-phone-companion.md#wp25--free-contribution-pilot-change-25). Thresholds and cost assumptions are pilot settings to test.

## What people would experience

Members browse and improve the approved dataset in [Worlds inside Social](world-social-app.md). Each qualifying acceptance earns three manual World choices, including unrelated Worlds. Selected Worlds keep free manual updates. Tuvima+ automates alignment. Review assignments have separate permissions.

1. **Propose a change (R1).** Sign in, select or create a persona, join Worlds, find *Leviathan Wakes* by public title or identifier, choose the novel and add a crew relationship. Supply an eligible reference and section. Preview exactly what will be contributed, including the manual download and paid reuse notice. A Library submission reaches the same queue. A browser contributor needs no Library server. A receipt tracks their own proposal.
2. **Check one fact (R2, R3).** A volunteer interested in The Expanse takes an assignment. See the proposed relationship, the affected field’s previous value if needed, the ship, the version of the story and eligible evidence. Choose **Support**, **Request evidence**, **Object** or **Skip**. Identify the source and reason. No subscription is necessary to participate. Every member can browse the released crew. Pending changes require assignment or authorship.
3. **Improve it together (R3, R4).** A reviewer notices a TV source attached to a novel claim. Ask for the book reference. The author revises the proposal on the web. The revision history shows the change and the reason. Two other eligible readers independently confirm the revised claim. A supported objection pauses approval. Editors can report a mistake or appeal a decision.
4. **Receive a reviewed change (R5).** After release members see the page and qualifying contributors can import the JSON. Once Tuvima+ launches, an eligible household with updates on sees the new connection in the novel and matched recording. Their TV pilot and private notes stay unchanged. Only the author controls their receipt.

**Acceptance.** Demonstrate this journey using one browser author, two independent unpaid reviewers and one subscriber who never contributed. Repeat with a stale approval, a disputed source, an unauthorized read and a rollback. No private material leaves a Library, no vote unlocks a download and no votes from a superseded version count.

## Technical delivery

### R1 — One web and Library workflow (change 1)

The Social app owns the web editor, assignment queue, field history, source checks, decisions and release log. Start with structured edits and reason codes, source requests, corrections and reverts. Defer public discussion, pasted prose, uploads and image editing until separate moderation and reuse policies exist. Make approved pages searchable to members. Avoid revealing pending private changes through search, duplicate hints or repeated edit previews.

Tuvima ID authenticates the web user directly. Keep linked-server checks for the Library client. Separate propose, assigned review, steward and earned downloads and paid synchronization. Follow the [Social privacy proposal](https://github.com/Tuvima/tuvima-social/blob/main/docs/worlds-community-plan.md). Evaluate an ID-side independence check bound to a complete assigned panel, case and version. Never give Social a reusable cross-persona account key. Block consensus until the design passes privacy review and whenever independence cannot be verified. Expose no account identity in public data or model inputs. Authorize each assigned change and version individually. Enforce short-lived assignments, daily limits and no arbitrary claim lookups. Payment buys no voting weight.

### R2 — Decide each assertion separately (change 2)

Split a batch into claims. Resolve identity, work, continuity, time, role, source revision, rights and spoiler scope before routing. Check both the right to use the evidence and the right to distribute the result. The examples below illustrate decisions conditional on approved evidence. Links illustrate the factual distinction and confer no reuse permission.

| Example around the Canterbury | Proposed handling |
|---|---|
| The same user retries an identical submission | Return the same receipt. A different person gets their own receipt. Count neither as extra evidence. |
| An existing approved ID resolves through a reviewed redirect, or an existing role code is displayed as XO | Apply the known mapping mechanically. No new identity, alias or role is inferred. |
| Same source revision, same scoped Naomi crew claim already approved | Close as unchanged. Preserve independent grants privately. A different citation takes its own evidence checks. |
| A trusted structured source explicitly states a cast credit with exact episode, actor and character IDs | Initially shadow-test. Later allow automatic approval only for that proven source and predicate. A credit establishes neither a scene time nor a shipboard role. |
| A reference establishes Naomi as crew but leaves her specific rank unclear | Decide crew membership separately. Request evidence for the role. Never infer rank from a mention. |
| Holden’s opening assignment differs between the [novel chapter summary](https://storiluna.com/books/d9b6e948-69df-4920-898a-c2e696628769/chapters/ee67dae3-20c2-4951-a80f-680ce2323d86) and [SYFY’s pilot account](https://www.syfy.com/the-expanse/photos/dulcinea-season-1-episode-1) | Keep the novel’s XO claim separate from the pilot’s second officer being considered for XO. A proposal is distinct from an appointment. Review each against its own evidence. |
| Two sources disagree about captain for the same ship and period, or a merge affects many works | Freeze the disputed field, keep the last supported revision if safe and escalate to stewards. |
| A subtitle, private bookmark, exact timestamp, invented source or raw model response arrives | Reject disallowed fields before storage or AI. Missing evidence gets a bounded request for a valid reference. Route abuse and privacy reports privately. |

Start with human approval for every new public fact. To enable an automatic rule later, compare its decisions with independent human outcomes on at least 200 diverse examples per source and predicate, including adversarial near matches. Require zero material false approvals in the sample, documented rights and steward sign-off. This sample cannot prove zero future errors. Block conflicts, ambiguous identifiers, stale evidence, unknown permissions, spoilers needing interpretation and changed source formats. Audit 10% of automated approvals. Disable a failing rule, inspect affected releases and issue corrections. Sparse predicates stay manual.

### R3 — Consensus, history and appeal (changes 2–3)

- Invite a small reviewer group first. Qualify volunteers with known examples and supervised reviews. Let reviewers pick a subject area and assign tasks within it. Hide votes and AI conclusions until the reviewer records an independent assessment. Exclude the author, prior editors of that proposal and duplicate accounts from the quorum. Flag reciprocal voting and suspicious clusters for a steward. Hold suspicious outcomes. No score or number of repeated sources can substitute for evidence.
- Bind decisions to a hash of the exact change, base revision, scope and evidence versions. Under the proposed pilot settings, two independent qualified approvals with verified support, no unresolved objection and a 24-hour objection period qualify an ordinary change. Approval requires source support for every assertion. Two readers may verify the same authoritative reference. It still counts as one source. Changes to material fields or sources reset decisions. Revalidate reviewer eligibility and the base revision at commit.
- Missing evidence returns to the author. A reasoned objection freezes that revision. After seven days without quorum send to a steward or leave pending until the intake expiry deadline. Silence never approves. During cold start two trained staff can supply independent review. If unavailable, defer. For disputed roles, broad merges and splits require two uninvolved stewards and record the rationale. Restricted rights, privacy, abuse and real-person safety cases go to authorized staff. Staff can hide unsafe content immediately. Restoration requires review.
- Store a versioned decision with reason, evidence lineage, policy version and restricted audit references. Keep public revisions free of reviewer identifiers. Allow a new appeal with evidence before an uninvolved steward. Preserve history within retention limits. Withdrawal triggers fresh support checks even on previously accepted changes.

### R4 — Optional AI triage and cost test (change 3)

Run deterministic checks first. In a shadow trial, send a small model only unresolved structured claims, temporary IDs and excerpts explicitly permitted for this processing. Treat source text as data. No private media, usernames, local prompts, credentials, free browsing or write tools. Require a structured result with a suggested route, mismatched fields, supplied evidence handles and missing evidence. For Holden, flag “position offered” versus “position held” and the wrong continuity. Check every reference against the packet. Unsupported, unavailable or over-budget results take the ordinary review path. AI gets no vote and cannot approve, reject, alter rights or publish.

Cache by normalized claim, evidence revision, policy and model. Pilot with a $5 monthly hard inference limit inside the operating budget. At illustrative [OpenAI GPT-6 Luna standard rates](https://developers.openai.com/api/docs/models/gpt-6-luna) of $0.10 per million input and $0.50 per million output tokens, 2,000 input and 300 total billed output tokens cost $0.00035 per call. One thousand calls cost $0.35 before retries, optional tools or other charges. Reprice before enabling. Cap tokens, calls and retries. Sending a whole book is outside scope.

Use the existing 200-batch pilot as a baseline. Count claims and reviewer actions separately. If 100 distinct cases survive filtering, two three-minute reviews each require ten hours. If 70 cases receive two two-minute volunteer reviews and ten escalations each need two six-minute staff reviews, those groups use 4 hours 40 minutes of volunteer time and 2 hours of staff time. The remaining 20 cases must be safely automated or deferred. At launch budget for deferral. Add audits, reviewer training and appeals separately. This example measures workload, not proven savings. Compare matched queues with and without AI on time per accurate decision, missed conflicts, reversals and cost. Continue only if time falls without worse quality.

### R5 — Release safely (change 4)

Move a proposal through submitted, validated, in review, approved and released states. Hold, return, expire or withdraw it separately. Commit a decision and release request together. Before signing a revision, recheck rights, dependencies, safety, spoilers and withdrawals. Publish the approved member page and signed contributor snapshot even before subscriptions. Reuse [WP26](../specs/universe-detail-and-phone-companion.md#wp26--deliver-accumulated-revisions-change-26) for subscriber checks and signed incremental delivery. Apply once to the matched work and continuity. Preserve local overrides. An accepted revert creates a new signed correction or removal and invalidates dependent summaries and companion facts. Test an offline client catching up after a mistaken merge.

## Completion summary

People can propose and verify one change on the web. Software handles repeats immediately. Reviewers decide new facts at launch, stewards handle disputes and AI can reduce research time if it proves useful. Members can see approved changes, contributors can retrieve JSON and connected Libraries receive updates automatically.
