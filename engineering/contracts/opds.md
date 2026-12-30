# Read-only OPDS catalog

## What a reader can do

An authorized client can browse the current profile's shared books and comics, follow the next page and download a file. Downloading leaves reading progress unchanged. Revoking access stops later requests. A reader may still keep a copy it already saved.

This Engine change implements the single acquisition feed subset of [OPDS Catalog 1.2](https://specs.opds.io/opds-1.2) in Atom XML. There was no OPDS endpoint on the base branch. This document describes source behavior and makes no release or device compatibility claim. OPDS 2.0 JSON, search, navigation feeds, page streaming, progress sync and Kobo integration are outside this contract.

## Requests

1. Send `GET /read/opds` with existing profile authorization. A paired client must have the application grant and the person's consent for `library.read`. Send its bearer in the Authorization header for **every** request. A service application alone cannot browse. No Basic login or URL credentials are supported.
2. Parse `application/atom+xml;profile=opds-catalog;kind=acquisition`. Resolve relative links against the response URL. Follow `rel="next"` until absent. Only a single `after` cursor in the returned GUID format is accepted. Invalid query parameters return 400. A cursor conveys no access.
3. Follow the entry link with `rel="http://opds-spec.org/acquisition"` on the same origin. The existing `GET /read/{assetId}/file` checks current access and accepts byte ranges. Use the link's media type. Do not add a filename extension or pass authorization to another origin.

The feed is private and marked no-store. Discard any in-memory list on sign-out or profile change. Both routes use the reader file rate limit. Only GET is mapped for the feed.

## Selection and limits

- The current shared work list supplies one primary file per work. Skip hidden libraries, disallowed child ratings, Vault and mixed Vault works even while unlocked, missing files and unsupported extensions. Personal View files and alternate editions are outside this feed.
- Pages include up to 20 eligible entries ordered by asset ID. The next link requires another eligible entry. The server reevaluates visibility on every page. Restart from the root after a library change to pick up additions earlier in the order.
- The existing file handler allows EPUB, PDF, CBZ, CBR and CB7. The catalog tests transfer generated EPUB, PDF and CBZ bytes. Archive decoding on an external reader remains a separate check.
- The current implementation sorts the visible projection for each request and checks candidate paths in batches. Large libraries and slow storage need measurements before any throughput claims.

## Verification

With Python 3 and a Debug build, run from the repository root.

```sh
TUVIMA_TEST_OPDS_PROBE=1 dotnet test tests/MediaEngine.Api.Tests --no-build --filter 'FullyQualifiedName~Opds'
```

The tests host the catalog and file routes on ephemeral loopback ports with temporary stores. They cover real paired tokens and revocation, simulated session claims, child and Vault filtering, paging, XML, full files and byte ranges. The optional Python probe receives a disposable fixture token on stdin. Never supply household credentials.

A Linux SDL check with KOReader v2026.07.1 used its bundled parser and catalog browser on captured fixture XML. It recognized both pages and the acquisition links. It also synthesized a second PDF URL ending in `.pdf`, which the Engine does not offer. A direct stock browser request without a bearer got 405 on HEAD and 401 on GET. The username/password dialog does not establish a Tuvima paired session. Native authenticated browsing and downloading remain unverified. A compatible pairing flow and an end-to-end client test are needed before recommending a device.

## Reader acceptance record

Baseline at `17d5c03df`, before adding a reader-specific grant. The prior Linux SDL observation used KOReader v2026.07.1. It did not use a physical device.

| Journey | Existing bearer client | Stock KOReader baseline | Physical qualification |
|---|---|---|---|
| Browse two pages | Loopback fixtures | Captured feed parsed | Pending |
| Sign in with device password | Not applicable | No grant, GET 401 and HEAD 405 | Pending |
| Search by title or author | No interface | Unavailable | Pending |
| Acquire primary EPUB and resume a byte range | Loopback fixtures | Blocked on sign-in | Pending |
| Revoke one pairing and retry the saved link | Loopback fixtures | Blocked on sign-in | Pending |

For each new client run, record application version, platform and firmware, file format, sign-in, query, acquisition, range handling and the result after revocation. Use disposable generated publications. Do not retain credentials, real profile identifiers, file paths or private titles.
