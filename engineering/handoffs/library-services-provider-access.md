# Tuvima Library Services · Provider access handoff

Separate planning track for the team working on provider integration. [World Builder WP19–20](../specs/universe-detail-and-phone-companion.md#wp20--keep-provider-delivery-separate-from-world-builder-changes-18-and-20) defines the integration boundary. This handoff proposes a public contract and test requirements. Keep implementation, partner terms and operational limits in the private service repository.

## Product walkthrough

1. **Connect once (P1).** An owner can keep the existing direct providers. Where approved, the owner can choose Tuvima Library Services as the connection for selected operations. Show each source, permitted operation, route, charging account and attribution. Pass when enabling shared World details alone changes no other provider.
2. **Add a movie (P2–P3).** Library requests supported title metadata once. Several owners adding the same edition can benefit from one refresh if the agreement permits. Another language, account or cut can require a different answer. Pass when a temporary failure leaves the movie available, explains missing information and never charges a second account.
3. **Find subtitles (P1–P3).** The viewer deliberately searches by language and edition. Selecting a result is a separate download action. Direct provider downloads remain the initial path. Show remaining allowance when supplied. Pass when automatic enrichment consumes zero subtitle downloads and nobody receives another account’s link.
4. **Lose access (P3–P4).** If a provider revokes permission, show which operation is unavailable. Continue permitted direct and local use. Pass when expired items disappear across clients, and errors, denials and legitimate empty results have different messages.

## Technical work packages

### P1 — Operation-level policy before implementation

Build a private authorization matrix for each provider and operation. Include direct or hosted use, commercial terms, credentials, pooling, attribution, allowed keys, cache scope, maximum age, refresh, deletion, territory, allowed clients, AI use and termination. Require recorded approval per operation. Begin with direct-only. Keep user-owned keys in Library. Shared service credentials require a corresponding service agreement. Tuvima ID authorizes the connection independently of provider rights. No service credential overrides upstream licensing.

### P2 — One entry point with explicit operations

Propose `POST /v1/providers/resolve` with a version, approved public media identifier and namespace, requested operations, locale, region, edition and relevant format qualifiers. Use typed allowlisted requests. No arbitrary URLs, upstream headers, paths, file hashes, private text or inventories. Keep the separate WP16 shared catalog contract. Return per-operation status, origin, scope, attribution, freshness deadline, retry guidance and permitted result or direct-provider instruction. Use a dedicated authorized action for any future download. Never prefetch it. A failure in one source must not block the others.

- **Library** owns connection selection, prompts, display, local credentials, local expiry, explicit downloads and existing provider adapters.
- **Library Services** owns licensed adapters, policy checks, outbound requests, concurrency, cache partitioning, quotas, invalidation and aggregate operational metrics.
- **Tuvima ID** issues only approved benefit grants. No provider accounts, titles, searches, cache keys or download history go to ID.

### P3 — Reduce duplicate requests within permitted boundaries

Authorize before reading or sharing a result. Partition by provider, operation, API and policy version, allowed entitlement or account scope, media ID, edition, language, region and all response-changing options. Never share across accounts unless explicitly licensed and responses are identical for that scope. Keep provider caches physically or logically separate from durable reviewed metadata. Never use a cached payload as a contribution.

Coalesce identical eligible in-flight reads across workers. Use bounded leases and a single refresh owner. Validate with upstream validators where supported. Derive refresh and hard expiry from the provider policy and response directives, using the stricter limit. If caching is prohibited, bypass storage. If shared retrieval is prohibited, also disable shared coalescing. Use negative caching only for an authorized definitive miss. Never cache a denial, timeout or quota response as missing data.

Reserve capacity before each chargeable attempt. Track account, provider, operation and global allowances across workers. Separate interactive requests from background refresh. Apply fairness, concurrency ceilings, bounded retries with jitter, provider retry instructions, cancellation and an emergency stop. Never replay a potentially billed download blindly, rotate credentials to evade limits or serve stale content beyond permission. If quota is exhausted return the next eligible retry where known. Avoid double charging and request storms after a restart.

### P4 — Proof and handback

Use fake upstreams and synthetic clients first. For 10,000 simultaneous identical requests with a healthy shareable cold cache, require one upstream call per eligible key and refresh window. Repeat with isolated accounts, a different language, a different cut and no-cache rules. Require zero cross-account disclosures and zero unsolicited downloads. Exercise rate limits, a failed refresh owner, expired rights, offline clients, clock drift, revoked keys, retries and a restored backup. Demonstrate purge by source and policy version. Report aggregate calls saved, throttle counts, cost, stale serves and purge delay without title- or person-level logs.

Return the approved matrix, versioned contract, provider-by-provider cost model, test evidence and rollout controls to the World Builder team. A provider lacking adequate authorization remains direct-only or unavailable. No live calls, purchases or service rollout are authorized by this document.

## Plain-English completion summary

This track would let owners use one connection where providers permit it. Existing providers remain the source of their data. World Builder can proceed independently, and nobody spends subtitle credits simply by adding a movie.
