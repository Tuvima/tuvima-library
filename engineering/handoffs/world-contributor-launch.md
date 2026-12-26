# World Builder contributions at Library launch

Product proposal · Companion to [World Builder WP25](../specs/universe-detail-and-phone-companion.md#wp25--free-contribution-pilot-change-25) · No production service assumed

## What people would experience

[Worlds in Social](world-social-app.md) is the member experience. Browse and improve approved Worlds with a persona. Earn manual JSON downloads through accepted contributions. Tuvima+ automates alignment and ongoing delivery for a connected Library.

1. **Choose what to give (C1, C2).** A reader confirms Naomi’s connection to the Canterbury locally. The server owner enables contributions and the author signs in. Show only selected facts and eligible public sources. Before confirmation say “Your approved work may appear on Worlds, in contributor downloads and in paid automatic updates. Contributing is optional.” Cancelling leaves the editor, bookmarks, local AI and phone companion unchanged.
2. **Track the submission (C2, C3).** Thank the reader and give them a receipt. They can see a decision, supply corrected evidence or withdraw. When a second reader contributes Holden’s connection, reviewers can unify the two claims internally. Neither receipt reveals the other submission, merged ship or crew.
3. **Bring it home (C3, C4).** A qualifying contributor downloads the JSON and matches their own titles by hand. An eligible Tuvima+ member can instead authorize their linked Library for direct updates without contributing.
4. **Leave or return (C1–C4).** Withdrawal remains available without payment. Recheck independent support and issue removals where necessary. Explain offline limits before sending. If Tuvima+ ends, stop automatic updates and enforce cache expiry. Preserve independent local work. A prior donation of facts never substitutes for a subscription.

**Pilot passes when** a qualifying acceptance earns three choices, one unrelated selection leaves two and its manual updates cost nothing. Verify replay protection, receipt isolation, withdrawal, paused intake and offline import. Simulate owner delivery separately with no debit or AI requirement.

## Technical work and ownership

### C1 — Tuvima ID and the Library client (changes 1 and 4)

- Reuse [server registration and individual sign-in](../contracts/self-hosted-apps-contract.md#3-linking-a-server). Add a Library Services audience and a contributor authorization flow for a signed-in author on a linked server. Require both local permission and individual consent. Server credentials alone cannot authorize an author. Keep plan proof and unrelated sign-in tokens out of Services.
- Propose short-lived access tokens with audience, issuer, expiry, a service-specific opaque subject and separate permissions for submit, own receipts and assigned review. For Library submissions ID checks linked client, account status and contributor eligibility without a subscription. Verify client binding, expiry and revocation at the service. On unlink or suspension stop renewal and invalidate online access. Preserve a separate proof-based withdrawal route. Test wrong audience, replay, another profile, key rotation and loss of connectivity. Browser contributors sign in directly without a linked server. Social checks assignment and independence for each decision.
- ID never needs title IDs, submission contents or a contribution history. Issue direct server eligibility independently when Tuvima+ launches. Keep moderation credentials separate. No billing changes. Library owns the field preview, encrypted receipt storage, confirmed retries, submission history and local undo.

### C2 — Social Worlds intake (changes 1 and 2)

Use the Social app, its existing worker and dedicated World tables. Keep app features scoped to the Worlds community. Start with a small set of eligible sources and roles. No standalone service is required.

1. Advertise pilot availability, terms, supported evidence and capacity. Use the WP15 submission envelope and idempotency key. Propose one work and continuity, ten facts and 32 KiB per batch, five batches per author per day. Permit reviewed bookmark fields in their own explicit schema. Reject unknown fields, private identifiers, unapproved prose and media. Same retry returns the receipt. Reject changed content under a reused key.
2. Separate authorization and abuse counters from de-identified review records. Issue a random receipt and separate proof. Store a proof digest. Bind receipt control to the author without granting work access. Do not maintain a browseable account-to-library index. Exclude payloads, receipt proofs and title-bearing URLs from logs. Document possible correlation during authenticated use. Sign-out must isolate the next profile.
3. Resolve public work, continuity, subject, predicate, object and qualifiers. Collapse exact repeats, retain independent sources and quarantine ambiguous matches. Merge aliases through reviewed redirects. A contradictory role stays pending alongside the previous version. Compare source revisions, scope and applicability. Never count repeated AI answers as evidence.
4. Reviewers approve, request better evidence, reject or merge. Capture reason, grant, source revision and affected release. Require the [community decision rules](world-community-review.md) for ordinary and disputed changes. Publish signed revisions and removal records only after approval. Test replay of withdrawals after restoring a backup. If the queue exceeds staffed capacity, pause new intake while keeping status and withdrawal open.

### C3 — Separate membership, contribution and direct delivery (changes 2–4)

Allow receipt status, limited reason codes, linked corrections and withdrawal with proof of control. Keep status responses independent of catalog coverage. Never return public mappings, resolved names, source details from other submissions, new relationships, package links or read credentials. A correction starts from the author’s own local copy.

Social owns member browsing, persona-bound grants and manual downloads. Each accepted addition, meaningful correction or new evidence that qualifies, including a submitted bookmark, awards three choices of any published Worlds. No cap or expiry. Manual updates to selections stay free forever. Library Services handles managed distribution using a separate linked-server grant. Keep managed delivery disabled until launch. See [the app contract](world-social-app.md).

Test a pending edit, duplicate, qualifying edit, replay and lapsed plan. Changing personas never transfers choices. Paid automation neither earns nor consumes them. Keep free manual updates, unused choices and receipt withdrawal after lapse.

### C4 — Rollout and operations (changes 3 and 4)

Before launch, exercise synthetic fixtures, then recruit a small invited group. Require a live identity flow, source and contributor terms covering both free and eventual paid reuse, staffed review and appeals, tested restore and withdrawal, and an intake kill switch. Verify that every person sees the exact scope of exchange. Keep the local release independent if any gate slips. Do not silently queue submissions.

Track batch volume, queue age, duplicate rate, review minutes, cost per approved change and aggregate storage growth. Review capacity after four weeks. Keep ingestion and local model runs independent of intake. Require explicit review per batch. No background harvesting or automatic replay after a pause.

## Historical standalone cost comparison and revised launch measurement

The following standalone estimates are comparison figures only. Reuse Social hosting and measure incremental worker load, storage, signing and JSON transfer before committing to a budget. At 1,000 downloads of a 2 MB file, allow about 2 GB of payload plus retries. Illustrative USD per month in Azure Central US, 730 hours, single region, existing shared platform and ID capacity. These are planning estimates. Reprice before provisioning using the [Microsoft retail API](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices), [PostgreSQL pricing](https://azure.microsoft.com/en-us/pricing/details/postgresql/flexible-server/) and [Container Apps pricing](https://azure.microsoft.com/en-us/pricing/details/container-apps/). No assumption of unused subscription free grants.

| Monthly line | Capped pilot | More predictable public capacity |
|---|---:|---:|
| Dedicated PostgreSQL Flexible Server | B2s at $0.07684/h = $56.09 | D2ds v5 at $0.201/h = $146.73 |
| 32 GB provisioned at $0.13/GB | $4.16 | $4.16 |
| API and worker combined active compute and requests | $4.90 | $24.50 |
| Allowance for monitoring, secrets, extra backup, networking and ID load | $15–35 | $25–60 |
| **Rounded infrastructure budget** | **$80–100** | **$200–235** |

Pilot assumption of 150,000 active vCPU seconds, 300,000 GiB seconds and one million requests at $0.000024, $0.000003 and $0.40 per million respectively. Public scenario uses five times these quantities. Allow scale to zero and measure cold starts and CPU credits. No standby, separate paid staging stack, new identity-provider tier, licensed feeds, managed inference, support or legal costs included. Validate the allowances against actual network design, account tiers and retention. Alert at 80% of the selected budget. Avoid paid inference in intake. Treat these as planning envelopes inherited from the earlier estimate. Count manual downloads before subscriptions launch.

**Review capacity drives the decision.** Assume two batches per monthly contributor, half leaving one new case each after validation. Two independent three-minute reviews per case give these illustrative totals at $30 per hour if entirely staffed. Multiply by actual cases per surviving batch. Volunteer time still counts toward review capacity.

| Active contributors | Batches | Review hours | Labor equivalent |
|---:|---:|---:|---:|
| 100 | 200 | 10 | $300 |
| 1,000 | 2,000 | 100 | $3,000 |
| 10,000 | 20,000 | 1,000 | $30,000 |

**Proposed pre-revenue limits.** Start with 100 invited contributors, 200 batches per month across the service and five staff review hours per month. Reserve capacity per claim before accepting each batch. Five hours can cover at most 50 ordinary cases at six minutes each. Require volunteer capacity or reduce intake for the rest. Pause intake when any limit is reached or when projected infrastructure exceeds $100 for the month. Preserve receipt management, withdrawals and required deletion jobs. Limit stored pending data and expire it under WP15. A pause cannot eliminate fixed infrastructure costs. Reprice the shared deployment after a measured pilot. Keep optional AI inside the same spending ceiling. Budget appeals separately.

**Previous one-time engineering allowance** pending re-estimation for Social integration, JSON and automatic alignment, assuming the local editor, evidence records and ordinary sign-in already work. Allow 1–2 engineer-weeks for ID, 4–6 for Services and reviewer tools, 2–3 for Library and 1–2 for cross-system testing and operations. Total 8–13 engineer-weeks, or $32,000–52,000 at an illustrative $100/hour and 40 hours/week. Validate by prototyping intake, withdrawal and earned downloads and direct server access. This excludes building World Builder itself, policy review and production approvals.

## Completion summary

One Social community hosts the project. Members help build Worlds, qualifying contributors download snapshots and eligible Library owners automate updates with Tuvima+.
