# World Builder contributions at Library launch

Product proposal · Companion to [World Builder WP25](../specs/universe-detail-and-phone-companion.md#wp25--free-contribution-pilot-change-25) · No production service assumed

## What people would experience

People can choose to help build a common reference library. Tuvima pays to review, store and deliver that work. Local building remains available to everyone. The unified, curated Worlds are a Tuvima+ benefit, including for the people who contributed to them. A subscription never requires a contribution. Volunteers can check individual assignments on the web without receiving a curated World. See [the community review walkthrough](world-community-review.md).

1. **Choose what to give (C1, C2).** A reader confirms Naomi’s connection to the Canterbury locally. The server owner enables contributions and the author signs in. Show only selected facts and eligible public sources. Before confirmation say “Your contribution may appear in paid Tuvima+ Worlds. Contributing is optional and free. Viewing those Worlds requires Tuvima+.” Cancelling leaves the editor, bookmarks, local AI and phone companion unchanged.
2. **Track the submission (C2, C3).** Thank the reader and give them a receipt. They can see a decision, supply corrected evidence or withdraw. When a second reader contributes Holden’s connection, reviewers can unify the two claims internally. Neither receipt reveals the other submission, merged ship or crew.
3. **Open a curated World with Tuvima+ (C3, C4).** After paid launch a third household that contributed nothing can enable World details and see both approved connections for the novel. Keep, skip or undo each change. Preserve personal edits and spoiler boundaries. A crew relationship supplies no timed appearance.
4. **Leave or return (C1–C4).** Withdrawal remains available without payment. Recheck independent support and issue removals where necessary. Explain offline limits before sending. If membership ends, stop hosted reads and enforce cache expiry. Preserve independent local work. A prior donation of facts never substitutes for a subscription.

**Pilot passes when** two unpaid installations submit complementary facts with AI off, each manages only its own receipt and both are denied every catalog route. Test a copied receipt, an approved duplicate, withdrawal, a paused queue and offline restart. Rehearse paid delivery with a simulated subscriber who has never contributed. No real catalog reads at launch.

## Technical work and ownership

### C1 — Tuvima ID and the Library client (changes 1 and 4)

- Reuse [server registration and individual sign-in](../contracts/self-hosted-apps-contract.md#3-linking-a-server). Add a Library Services audience and a contributor authorization flow for a signed-in author on a linked server. Require both local permission and individual consent. Server credentials alone cannot authorize an author. Keep plan proof and unrelated sign-in tokens out of Services.
- Propose short-lived access tokens with audience, issuer, expiry, a service-specific opaque subject and separate permissions for submit, own receipts and assigned review. For Library submissions ID checks linked client, account status and contributor eligibility without a subscription. Verify client binding, expiry and revocation at the service. On unlink or suspension stop renewal and invalidate online access. Preserve a separate proof-based withdrawal route. Test wrong audience, replay, another profile, key rotation and loss of connectivity. Browser contributors sign in directly without a linked server. Services checks assignment and independence for each decision.
- ID never needs title IDs, submission contents or a contribution history. Issue paid read eligibility independently when Tuvima+ launches. Keep moderation credentials separate. No billing changes. Library owns the field preview, encrypted receipt storage, confirmed retries, submission history and local undo.

### C2 — tuvima-library-services intake (changes 1 and 2)

Start with one API, a worker using a transactional database queue, a web proposal editor, scoped volunteer review and private staff tools and a dedicated PostgreSQL database. Keep hosted code in the private service repository. Reuse WP15–19 for the envelope, public IDs, rights, retention and release validation. Launch with one approved public source family and a few predicates such as crew membership and role. Seed a small set of reviewed examples with the same evidence rules.

1. Advertise pilot availability, allowed evidence, terms version and capacity through capabilities. Accept the existing contribution POST with an idempotency key. Start at one work and continuity, ten facts and 32 KiB per batch, five batches per author per day. Reject unexpected fields, private identifiers, prose and media. Reuse the same receipt for identical retries. Reject changed content under a reused key.
2. Separate authorization and abuse counters from de-identified review records. Issue a random receipt and separate proof. Store a proof digest. Bind receipt control to the author without granting work access. Do not maintain a browseable account-to-library index. Exclude payloads, receipt proofs and title-bearing URLs from logs. Document possible correlation during authenticated use. Sign-out must isolate the next profile.
3. Resolve public work, continuity, subject, predicate, object and qualifiers. Collapse exact repeats, retain independent sources and quarantine ambiguous matches. Merge aliases through reviewed redirects. A contradictory role stays pending alongside the previous version. Compare source revisions, scope and applicability. Never count repeated AI answers as evidence.
4. Reviewers approve, request better evidence, reject or merge. Capture reason, grant, source revision and affected release. Require the [community decision rules](world-community-review.md) for ordinary and disputed changes. Publish signed revisions and removal records only after approval. Test replay of withdrawals after restoring a backup. If the queue exceeds staffed capacity, pause new intake while keeping status and withdrawal open.

### C3 — Separate receipt management from paid delivery (changes 2–4)

Allow receipt status, limited reason codes, linked corrections and withdrawal with proof of control. Keep status responses independent of catalog coverage. Never return public mappings, resolved names, source details from other submissions, new relationships, package links or read credentials. A correction starts from the author’s own local copy.

Omit contributor comparison routes, rewards and per-title access records. Keep public catalog delivery disabled before Tuvima+. Later require the paid World read grant on every lookup, preview, comparison, bundle and update, including explicit single-title requests. Check eligibility at the service and again before applying a response. Retain separate reviewer authority for internal moderation.

Test approved, rejected, duplicate and withdrawn submissions with no paid access. Confirm the same denial for each, including on the submitted work. Test a paid non-contributor, a paid contributor and a lapsed contributor against the same work. Preserve reporting and proof-based withdrawal after lapse.

### C4 — Rollout and operations (changes 3 and 4)

Before launch, exercise synthetic fixtures, then recruit a small invited group. Require a live identity flow, source and contributor terms covering both free and eventual paid reuse, staffed review and appeals, tested restore and withdrawal, and an intake kill switch. Verify that every person sees the exact scope of exchange. Keep the local release independent if any gate slips. Do not silently queue submissions.

Track batch volume, queue age, duplicate rate, review minutes, cost per approved change and aggregate storage growth. Review capacity after four weeks. Keep ingestion and local model runs independent of intake. Require explicit review per batch. No background harvesting or automatic replay after a pause.

## What to budget

Illustrative USD per month in Azure Central US, 730 hours, single region, existing shared platform and ID capacity. These are planning estimates. Reprice before provisioning using the [Microsoft retail API](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices), [PostgreSQL pricing](https://azure.microsoft.com/en-us/pricing/details/postgresql/flexible-server/) and [Container Apps pricing](https://azure.microsoft.com/en-us/pricing/details/container-apps/). No assumption of unused subscription free grants.

| Monthly line | Capped pilot | More predictable public capacity |
|---|---:|---:|
| Dedicated PostgreSQL Flexible Server | B2s at $0.07684/h = $56.09 | D2ds v5 at $0.201/h = $146.73 |
| 32 GB provisioned at $0.13/GB | $4.16 | $4.16 |
| API and worker combined active compute and requests | $4.90 | $24.50 |
| Allowance for monitoring, secrets, extra backup, networking and ID load | $15–35 | $25–60 |
| **Rounded infrastructure budget** | **$80–100** | **$200–235** |

Pilot assumption of 150,000 active vCPU seconds, 300,000 GiB seconds and one million requests at $0.000024, $0.000003 and $0.40 per million respectively. Public scenario uses five times these quantities. Allow scale to zero and measure cold starts and CPU credits. No standby, separate paid staging stack, new identity-provider tier, licensed feeds, managed inference, support or legal costs included. Validate the allowances against actual network design, account tiers and retention. Alert at 80% of the selected budget. Avoid paid inference in intake. Treat these as planning envelopes inherited from the earlier estimate. Removing free delivery avoids serving catalog traffic before revenue, but database capacity and review still cost money. Measure intake separately before reducing the estimate.

**Review capacity drives the decision.** Assume two batches per monthly contributor, half leaving one new case each after validation. Two independent three-minute reviews per case give these illustrative totals at $30 per hour if entirely staffed. Multiply by actual cases per surviving batch. Volunteer time still counts toward review capacity.

| Active contributors | Batches | Review hours | Labor equivalent |
|---:|---:|---:|---:|
| 100 | 200 | 10 | $300 |
| 1,000 | 2,000 | 100 | $3,000 |
| 10,000 | 20,000 | 1,000 | $30,000 |

**Proposed pre-revenue limits.** Start with 100 invited contributors, 200 batches per month across the service and five staff review hours per month. Reserve capacity per claim before accepting each batch. Five hours can cover at most 50 ordinary cases at six minutes each. Require volunteer capacity or reduce intake for the rest. Pause intake when any limit is reached or when projected infrastructure exceeds $100 for the month. Preserve receipt management, withdrawals and required deletion jobs. Limit stored pending data and expire it under WP15. A pause cannot eliminate fixed infrastructure costs. At the illustrated rates six months would require about $480–600 for infrastructure and 30 staff review hours. Keep optional AI inside the same spending ceiling. Budget appeals separately.

**Previous one-time engineering allowance** pending re-estimation for web editing, reviewer assignments and optional AI evaluation, assuming the local editor, evidence records and ordinary sign-in already work. Allow 1–2 engineer-weeks for ID, 4–6 for Services and reviewer tools, 2–3 for Library and 1–2 for cross-system testing and operations. Total 8–13 engineer-weeks, or $32,000–52,000 at an illustrative $100/hour and 40 hours/week. Validate by prototyping intake, withdrawal and subscriber-only access. This excludes building World Builder itself, policy review and production approvals.

## Completion summary

Anyone can build locally and volunteer selected facts. Contributors receive thanks and control over their submissions. Volunteers help check evidence. Tuvima+ funds access to curated Worlds. The remaining launch decisions concern approved sources, staffing and budget.
