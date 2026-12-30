# Read-only OPDS catalog

## What a reader can do

An authorized client can browse the current profile's shared books and comics, follow the next page and download a file. Downloading leaves reading progress unchanged. Revoking access stops later requests. A reader may still keep a copy it already saved.

Library offers an acquisition feed using [OPDS Catalog 1.2](https://specs.opds.io/opds-1.2) in Atom XML. Physical client qualification remains pending. There is no progress grant, automatic collection delivery or native Kobo integration in this contract.

## Requests

1. For stock reader access, open Settings → Personal → Security → Devices on the HTTPS Dashboard. Under your own account enter the reader's name and grant read access. Use the displayed HTTPS catalog address ending in `/reader-catalog/opds`, username `tuvima` and the one-time-displayed password in the reader. Never use a household password. The grant belongs to the active profile and one device. Sign it out in Devices to revoke it or create a fresh pairing after expiry.
2. The interactive Dashboard calls `POST /api/v1/pairing/reader` with `device_name`. It uses the same secure-account and recent sign-in checks as other pairings. Library uses its mobile user-client application with only `library.read`. It issues a reader credential with the existing 30-day refresh lifetime. Readers get no refresh token. The credential works only via HTTP Basic on the catalog and advertised typed file endpoints. The public edge requires HTTPS, forwards no session cookies and does not follow redirects. The Engine permits the private loopback hop or HTTPS.
3. Existing Engine clients use `GET /read/opds` with profile authorization. A paired app needs the application grant and the person's consent for `library.read`. Send its bearer on every request. Credentials in URLs and service applications alone are unsupported.
4. Follow the relative `search` template with a URL-encoded title or author substring in `q` (maximum 120 characters). Follow the returned `next` link for each page, including the search and GUID `after` cursor. A cursor conveys no access. Use an acquisition link on the same origin. The catalog and files accept GET and HEAD. File GETs support ranges and revalidate access. Reader-password links include a verified format extension. Existing bearers keep the extensionless file path.

The feed is private and marked no-store. Discard in-memory lists on sign-out or profile change. All catalog and file calls use the reader file rate limit.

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

The earlier stock browser limitation is recorded below. The new adapter has loopback tests for sign-in, search, file checks, restrictions, range delivery and revocation. Native authenticated browsing and downloading still need an end-to-end test before recommending a device.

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
