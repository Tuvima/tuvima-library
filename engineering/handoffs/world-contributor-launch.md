# World Builder contributions at Library launch

Product proposal · Companion to [World Builder WP25](../specs/universe-detail-and-phone-companion.md#wp25--free-contribution-pilot-change-25) · No production service assumed

## What people would experience

The first person researching a ship should benefit when someone else fills in a missing part of its crew. Receipts alone tell people how their own work fared. Add a free, manual **Compare community details** action for the work they helped improve. Keep this benefit after Tuvima+ launches. Reserve unattended discovery, cross-library updates and prepared guides for the later subscription. These are proposed product boundaries.

1. **Choose what to give (C1, C2).** In the existing editor, a reader of *Leviathan Wakes* selects a supported Naomi–Canterbury relationship. The owner enables contributions and the author signs in and confirms the exact facts, public sources and terms, including possible later paid distribution. Private evidence stays home. Cancel sends no facts. With sharing off, everything local still works.
2. **Receive something useful (C2, C3).** Once approved, the reader can check the novel for other reviewed facts. If they are first, say “No other details yet” and keep the option available. Another reader adds a supported Holden relationship. They can immediately compare Naomi’s connection after approval. The first reader can check again and add Holden. Neither learns who the other person is.
3. **Keep editorial control (C3, C4).** Select a relationship to see the evidence, compare an existing role and keep, skip or accept it. Undo restores the prior view. The phone uses the same profile, permissions and spoiler rules. A crew fact never establishes a timed appearance. A TV scene still needs its own confirmation.
4. **Leave or return (C1–C4).** Withdraw a submission from its receipt. If independently supported, the fact can remain with that other evidence. Otherwise issue a removal. Explain offline limits before sending. An outage or a decision to stay free leaves personal work and local AI usable. Subscribing later requires a separate decision to refresh the whole library.

**Pilot passes when** two fresh unpaid installations exchange complementary facts in both directions with AI disabled. A third installation with a different book, a neighboring TV episode or a copied receipt ID receives none of those facts. Verify a declined suggestion, withdrawal and an offline restart. No upload is triggered by ingestion, enabling AI or linking an account.

## Technical work and ownership

### C1 — Tuvima ID and the Library client (changes 1 and 4)

- Reuse [server registration and individual sign-in](../contracts/self-hosted-apps-contract.md#3-linking-a-server). Add a Library Services audience and a contributor authorization flow for a signed-in author on a linked server. Require both local permission and individual consent. Server credentials alone cannot authorize an author. Keep plan proof and unrelated sign-in tokens out of Services.
- Propose short-lived access tokens with audience, issuer, expiry, a service-specific opaque subject and separate permissions for submit, own receipts and contributor comparison. ID checks linked client, account status and contributor eligibility without a subscription. Verify client binding, expiry and revocation at the service. On unlink or suspension stop renewal and invalidate online access. Preserve a separate proof-based withdrawal route. Test wrong audience, replay, another profile, key rotation and loss of connectivity.
- ID never needs title IDs, submission contents or a record of works unlocked. Services owns eligibility for a particular work. Keep moderation credentials separate. No billing changes. Library owns the field preview, encrypted receipt storage, confirmed retries, local comparison and undo.

### C2 — tuvima-library-services intake (changes 1 and 2)

Start with one API, a worker using a transactional database queue, a private reviewer screen and a dedicated PostgreSQL database. Keep hosted code in the private service repository. Reuse WP15–19 for the envelope, public IDs, rights, retention and release validation. Launch with one approved public source family and a few predicates such as crew membership and role. Seed a small set of reviewed examples with the same evidence rules.

1. Advertise pilot availability, allowed evidence, terms version and capacity through capabilities. Accept the existing contribution POST with an idempotency key. Start at one work and continuity, ten facts and 32 KiB per batch, five batches per author per day. Reject unexpected fields, private identifiers, prose and media. Reuse the same receipt for identical retries. Reject changed content under a reused key.
2. Separate authorization and abuse counters from de-identified review records. Issue a random receipt and separate proof. Store a proof digest. Keep work access in a signed, author-bound receipt held by the client. Do not maintain a browseable account-to-library index. Exclude payloads, receipt proofs and title-bearing URLs from logs. Document possible correlation during authenticated use. Sign-out must isolate the next profile.
3. Resolve public work, continuity, subject, predicate, object and qualifiers. Collapse exact repeats, retain independent sources and quarantine ambiguous matches. Merge aliases through reviewed redirects. A contradictory role stays pending alongside the previous version. Compare source revisions, scope and applicability. Never count repeated AI answers as evidence.
4. Reviewers approve, request better evidence, reject or merge. Capture reason, grant, source revision and affected release. Require an independent reviewer for disputed changes. Publish signed revisions and removal records only after approval. Test replay of withdrawals after restoring a backup. If the queue exceeds staffed capacity, pause new intake while keeping status and withdrawal open.

### C3 — A return for contributors (changes 2–4)

Extend the existing receipt status response with a signed comparison authorization for a qualifying decision. Accept a new fact, a material correction or independent evidence that a reviewer finds useful. A duplicate of the same source gets a mapping and explanation. It unlocks no new access. Do not award points per upload.

Propose `POST /v1/metadata/contributions/compare`. Present current contributor authorization, receipt proof and last known revision. Resolve the work from the approved receipt. Never accept arbitrary work IDs. Return only the same work and continuity’s reviewed, redistributable structured facts, source references, required labels and changes since that revision. Exclude whole-World traversal, private positions, other contributors’ receipts and unrelated works. One manual refresh per work per day is enough for the pilot. Apply corrections and rights removals independently of that limit.

No paid plan or additional submission is required to check again. Keep access while at least one qualifying contribution remains valid, including after paid launch. If the last one is withdrawn, stop new comparisons, retain access to removal notices and honor the original terms for already imported facts. Preserve independent local edits. A lost receipt cannot be recovered by querying someone’s reading history. Offer private receipt backup under the existing local backup policy.

### C4 — Rollout and operations (changes 3 and 4)

Before launch, exercise synthetic fixtures, then recruit a small invited group. Require a live identity flow, source and contributor terms covering both free and eventual paid reuse, staffed review and appeals, tested restore and withdrawal, and an intake kill switch. Verify that every person sees the exact scope of exchange. Keep the local release independent if any gate slips. Do not silently queue submissions.

Measure aggregate approval time, pending age, duplicate and conflict rates, distinct works with contributions from multiple people, comparisons served and cost per approved change. Use service-side counts for comparisons served. Actual local acceptance stays unknown unless separately volunteered. After four weeks decide whether to expand the source list and capacity. Check how often contributors actually find something new.

## What to budget

Illustrative USD per month in Azure Central US, 730 hours, single region, existing shared platform and ID capacity. These are planning estimates. Reprice before provisioning using the [Microsoft retail API](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices), [PostgreSQL pricing](https://azure.microsoft.com/en-us/pricing/details/postgresql/flexible-server/) and [Container Apps pricing](https://azure.microsoft.com/en-us/pricing/details/container-apps/). No assumption of unused subscription free grants.

| Monthly line | Capped pilot | More predictable public capacity |
|---|---:|---:|
| Dedicated PostgreSQL Flexible Server | B2s at $0.07684/h = $56.09 | D2ds v5 at $0.201/h = $146.73 |
| 32 GB provisioned at $0.13/GB | $4.16 | $4.16 |
| API and worker combined active compute and requests | $4.90 | $24.50 |
| Allowance for monitoring, secrets, extra backup, networking and ID load | $15–35 | $25–60 |
| **Rounded infrastructure budget** | **$80–100** | **$200–235** |

Pilot assumption of 150,000 active vCPU seconds, 300,000 GiB seconds and one million requests at $0.000024, $0.000003 and $0.40 per million respectively. Public scenario uses five times these quantities. Allow scale to zero and measure cold starts and CPU credits. No standby, separate paid staging stack, new identity-provider tier, licensed feeds, managed inference, support or legal costs included. Validate the allowances against actual network design, account tiers and retention. Alert at 80% of the selected budget. Avoid paid inference in intake.

**Review capacity drives the decision.** Assume two batches per monthly contributor, half require human review after exact repeats and invalid input are removed, and three minutes per reviewed batch. All novel claims require approval. At an illustrative $30 per hour the following is direct review labor alone.

| Active contributors | Batches | Review hours | Labor equivalent |
|---:|---:|---:|---:|
| 100 | 200 | 5 | $150 |
| 1,000 | 2,000 | 50 | $1,500 |
| 10,000 | 20,000 | 500 | $15,000 |

If every batch needs review, double those hours. Budget disputed cases and appeals separately. Begin with 100 active contributors and five reviewer hours per month, then expand based on measured queue age. Infrastructure scenarios describe load assumptions, with no guarantee of contributor capacity.

**One-time engineering estimate** assuming the local editor, evidence records and ordinary sign-in already work. Allow 1–2 engineer-weeks for ID, 4–6 for Services and reviewer tools, 2–3 for Library and 1–2 for cross-system testing and operations. Total 8–13 engineer-weeks, or $32,000–52,000 at an illustrative $100/hour and 40 hours/week. Validate by prototyping the two-reader exchange. This excludes building World Builder itself, policy review and production approvals.

## Completion summary

A reader can give one useful correction and come back for other discoveries about that book. Contributors keep this option when paid automation arrives. Start small enough to review new evidence reliably. The decisions still needed are the free comparison policy, approved sources, staffing and launch budget.
