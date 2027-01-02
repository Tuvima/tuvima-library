# Read-only OPDS catalog

## What a reader can do

An authorized client can browse the current profile's shared books and comics, follow the next page and download a file. Downloading leaves reading progress unchanged. Revoking access stops later requests. A reader may still keep a copy it already saved.

Library offers an acquisition feed using [OPDS Catalog 1.2](https://specs.opds.io/opds-1.2) in Atom XML. The ordinary grant covers search and downloads. KOReader or Readest progress exchange is a separate opt-in at pairing. Physical client qualification remains pending.

## Requests

1. For stock reader access, open Settings → Personal → Security → Devices on the HTTPS Dashboard. Under your own account enter the reader's name and grant read access. Use the displayed HTTPS catalog address ending in `/reader-catalog/opds`, username `tuvima` and the one-time-displayed password in the reader. Never use a household password. The grant belongs to the active profile and one device. Sign it out in Devices to revoke it or create a fresh pairing after expiry.
2. The interactive Dashboard calls `POST /api/v1/pairing/reader` with `device_name`. It uses the same secure-account and recent sign-in checks as other pairings. Library uses its mobile user-client application with only `library.read`. It issues a reader credential with the existing 30-day refresh lifetime. Readers get no refresh token. The credential works only via HTTP Basic on the catalog and advertised typed file endpoints. The public edge requires HTTPS, forwards no session cookies and does not follow redirects. The Engine permits the private loopback hop or HTTPS.
3. Existing Engine clients use `GET /read/opds` with profile authorization. A paired app needs the application grant and the person's consent for `library.read`. Send its bearer on every request. Credentials in URLs and service applications alone are unsupported.
4. Follow the relative `search` template with a URL-encoded title or author substring in `q` (maximum 120 characters). Follow the returned `next` link for each page, including the search and GUID `after` cursor. A cursor conveys no access. Use an acquisition link on the same origin. The catalog and files accept GET and HEAD. File GETs support ranges and revalidate access. Reader-password links include a verified format extension. Existing bearers keep the extensionless file path.

The feed is private and marked no-store. Discard in-memory lists on sign-out or profile change. All catalog and file calls use the reader file rate limit.

## Reader shelf

Under Devices, open the paired reader for the active account and profile. Add individual publications, include a hand-picked collection or turn on the next numbered volume. Add `/reader-catalog/opds?shelf=selected` on the reader with its existing credentials. Refresh the shelf to see the current choices and tap a book to download it. The full catalog stays available. Removing a title from the shelf cannot remove a downloaded copy.

- The interactive Dashboard reads and changes `/api/v1/pairing/reader/{deviceId}/shelf`. A POST sets one manual file, one collection or the automatic-next switch. The shelf address never contains a device ID or credential.
- An individual selection tracks the file version. A replacement requires a new selection. Enabled, accessible curated collections contribute their currently visible titles. Overlapping sources show one entry per file.
- Automatic next starts off. A saved completion at 100% for the current file with no open conflict can select the next owned, readable, numbered title in the same series and media type. Use the existing series ordering. Skip inaccessible and supplementary titles and leave ambiguous positions out.
- The catalog timestamp records a GET handled by Library. The progress timestamp records a KOReader or Readest exchange with a supported position. Neither confirms that a reader downloaded a file or accepted a position.

## Readest progress

Create a separate pairing with progress enabled. Add the OPDS address in Readest with Basic authentication. Download the complete publication using that pairing. In [Readest sync settings](https://readest.com/docs/sync) open Integrations → Reading Sync, select KOReader and enter the HTTPS custom server address ending in `/reader-catalog/kosync`. Use the same username and reader password. Choose File Content matching and sign in to the existing server. Never register a new account or use the public sync server with this credential.

Use KOReader Sync in the book menu to push or pull. Automatic timing depends on client settings. Library maps exact block starts, simple inline elements and indexed text runs in supported EPUBs, and one-based pages in supported fixed-page documents. Ambiguous offsets stay unmapped. Review divergent positions in Devices. This channel exchanges progress only. For annotations, choose the separate pairing below.

## KOReader notes and highlights

1. Back up the reader’s book settings. In Devices, create a new pairing with progress and the Library KOReader notes option enabled. Leave enriched copies off. Deletion sync has its own checkbox. Existing progress credentials stay progress-only.
2. Copy the complete [tuvimanotes.koplugin directory](../../tools/tuvimanotes.koplugin) into KOReader’s plugins directory. Restart KOReader. Use the [custom Progress sync setup](#optional-koreader-progress) with binary matching and the HTTPS address shown by Library. The plugin uses that sign-in directly. Keep the stock Progress sync plugin enabled.
3. Select EPUBs for this device and download the full original via its paired OPDS account. Open the book and choose **Sync Library notes** online. Run it again after edits or when prompted for another batch. This is an on-demand exchange for one book. It does not run on page turns or in the background.
4. Review competing edits and removals in Notebook, then sync again. With deletion enabled, remove a previously synced highlight in either app to remove its counterpart. Keep the reader’s per-book settings intact. A reset of sync history can prevent removal confirmations.

The plugin uses the same annotation protocol as Readest with a separate KOReader grant and source label. It keeps per-book fingerprints of synced highlights. A complete inventory and explicit previously synced keys are required to report reader removals. Skipped entries or outstanding uploads suppress removal sync. Page bookmarks, edited quotations and fixed-layout documents are outside this exchange. Library keeps uncertain imported ranges unplaced. KOReader checks incoming text against the open book before applying it. A skipped or oversized selection may need review. Physical verification is pending.

## Readest notes and highlights

1. On the HTTPS Dashboard, create a new Readest pairing with private notes and highlights enabled. Existing progress-only credentials have no annotation access. Select EPUBs in the device shelf and download the complete original through this pairing. Progress can still work for other supported downloads.
2. Use a native Readest build with the [BookOrbit notes connector](https://github.com/readest/readest/blob/main/apps/readest-app/src/services/bookorbit/notesPass.ts). Enter the displayed server ending in `/reader-catalog/readest`, username `tuvima` and this device’s reader password. Leave the API key empty. Enable only notes on this connector. Use the separate KOReader address for progress. Use a direct connection to your Library. Avoid hosted web clients that can [relay credentials and content](https://github.com/readest/readest/blob/main/apps/readest-app/src/services/bookorbit/BookOrbitClient.ts) through another server.
3. Open a selected EPUB. The connector can exchange highlights and attached notes with private Notebook. Library sends mappable native highlights and edits to annotations received from this pairing. Unsupported locations stay unplaced. A removed shelf entry or revoked device loses access on the next request. Neither removes saved copies. When both sides change, open Notebook and compare the Library and Readest versions. Choose the version to keep. The next sync returns the result to Readest. Other highlights can sync during review.
4. Without this connector, use Notebook import for a single [Readest annotations v1 JSON export](https://github.com/readest/readest/blob/main/apps/readest-app/src/services/annotation/providers/readest.ts). File imports remain unplaced until reviewed and do not join automatic sync.

### Deletion and conflict review

Deletion sync is off by default, including on existing pairings. To enable it for a new pairing, choose Readest notes, then also allow deletion sync. Deleting a linked highlight in the reader or confirming deletion in Notebook queues a removal for each enabled pairing. Readest can report a deletion by leaving a previously confirmed key out of its complete inventory. Partial batches and unconfirmed additions never establish a deletion. A failed removal retries until Readest acknowledges it or reports that the entry is gone.

If one side edited a note while the other deleted it, Notebook shows the remaining text and which side deleted it. Confirm deletion or keep the remaining version to restore it on the other side. Entries with tags or collections also require review before a device removal. Library preserves the original local details when applying a note edit. Reopen Notebook if either version changes during review. A note recovered after local deletion uses only what Readest supplied. It cannot recover private local fields that were already deleted. Pending choices are private to the profile and delivery. Device-specific sync receipts and pending reviews are excluded from backups.

The HTTPS edge forwards only the supported login, version, match, annotation exchange and receipt requests under `/reader-catalog/readest/api/v1/koreader`. The Engine checks the grant, active profile, selected shelf, delivery fingerprint, current permissions and Vault exclusion. It takes one document per request, up to 50 changes and 1 MiB. Text and notes each have a 4,000-character limit. Only exact supported text ranges become placements. Receipts are scoped to the pairing and delivery. No external BookOrbit account, API key, bookmark sync, drawing sync or statistics upload is involved. Physical client verification remains separate.

## Native Kobo pairing

An explicit `kobo_sync` pairing uses the reader password over HTTPS. Only the dedicated reader can get and put positions and annotations at `/reader-catalog/{assetId}/kobo/{digest}`. The digest is the full SHA-256 of the generated Kobo copy. Access requires that pairing's selected shelf, a recorded full acquisition, current permissions and a matching unchanged original. GET before acquisition returns 204. PUT accepts one exact chapter and span position, a matching annotation revision acknowledgment, or up to 100 annotation changes within 256 KiB. Explicit deletion IDs require the additional kobo_deletions grant. Review conflicting edits and removals in Notebook. By default, only annotations imported through that device and delivery are returned. With the separate `kobo_highlights` grant, the paired profile also shares verified native Library highlights and attached notes on that EPUB. This requires `kobo_sync` and does not grant deletion rights. See [Kobo wireless](../validation/kobo-wireless.md) for firmware limits.

## Selected shelf to an offline folder

For a local reader import folder, set the reader password in the child process as described in the [Kobo bridge](../validation/kobo-bridge.md). Run `node tools/kobo-shelf.mjs <HTTPS-catalog-address> <existing-private-directory> --folder`. Use a read-only pairing. The folder receives EPUB, PDF and CBZ files under Tuvima and the opaque shelf ID. Refresh by running the command again after a collection or series changes. This can stage files for Readest or manual Kindle delivery. It does not send email, delete withdrawn books or import progress. Keep the destination private. Existing files that differ require review.

## Other clients and file transfer

| Client | Available path | Qualification still needed |
|---|---|---|
| Readest | OPDS downloads and optional two-way progress using the same reader pairing. | Verify a named client build, search, download, push, pull, restart and revocation. |
| Native Kobo | Use the [experimental HTTPS adapter](../validation/kobo-wireless.md) for the selected EPUB shelf. For USB save a compatible unprotected EPUB or PDF under Devices and follow [Kobo's USB instructions](https://help.kobo.com/hc/en-us/articles/360024775093-Add-non-protected-PDF-and-ePub-files-to-your-Kobo-eReader-using-your-computer). | Verify device and firmware. Native sync, collection reconciliation, notes and highlights require separate client evidence. |
| Kindle and email readers | [Personal Kindle delivery](../validation/kindle-delivery.md) or manual file transfer. | Confirm sender approval, conversion and receipt separately. No progress return. |

For local transfer the signed-in Dashboard searches Library's own authorized catalog. Only a validated asset ID and a supported format are used to build the download path. The Engine checks the active viewer, Vault exclusions and extension at download. No external address, SMTP message, stored reader password or new sync grant is involved.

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

## Optional KOReader progress

The default pairing remains read-only. With explicit permission, `koreader_progress: true` adds `progress.read` and `progress.write` for that device. In KOReader, set the custom progress server to the displayed HTTPS address ending in `/reader-catalog/kosync`. Select binary document matching, sign in with the reader credentials, and download the complete file through this pairing. No registration, annotation or filename-based lookup is available.

The [KOReader service definition](https://github.com/koreader/koreader/blob/master/plugins/kosync.koplugin/api.json) and [client](https://github.com/koreader/koreader/blob/master/plugins/kosync.koplugin/KOSyncClient.lua) define three supported actions. The Dashboard forwards the reader headers and bounded JSON only to matching Engine paths under `/read/kosync`. Treat the key as a password. The server stores only its domain-separated hash. Revocation invalidates both the catalog and progress login.

| Request | Behavior |
|---|---|
| GET `/users/auth` | Validate the optional pairing. |
| PUT `/syncs/progress` | Supply document checksum, exact position and fraction from 0 to 1. Ignore device identity from the body. A successful response can include a position held for review in Devices. |
| GET `/syncs/progress/{document}` | Return the current Library position and fraction. An empty record omits the fraction. A pull does not prove the reader accepted a jump. |

The [sparse checksum](https://github.com/koreader/koreader/blob/master/frontend/util.lua) indexes completed full-file downloads by profile and pairing. A partial transfer alone cannot establish delivery. Verify the ingestion fingerprint at delivery and full SHA-256 on every exchange. Return 404 for inaccessible, ambiguous or unknown deliveries, 409 for a changed file and 422 for an unsupported locator. A modified copy on the reader that keeps the same sparse checksum cannot be detected remotely. Use unmodified copies.

- EPUB supports simple text offsets under block elements in linear XHTML documents. Translate the [reader's XPointer](https://github.com/koreader/crengine/blob/master/crengine/src/lvtinydom.cpp) and Library CFI using the spine and sibling indices. Decline ranges, ambiguous siblings, complex text runs and normalized offsets. Never fall back to percentages.
- PDF positions are one-based and bounded by the parsed page count. CBZ requires sequential, equally padded JPEG or PNG page names in archive order, optionally with a common `page_` prefix and ComicInfo.xml. Confirm the page count with the Library comic reader.
- The [stock plugin](https://github.com/koreader/koreader/blob/master/plugins/kosync.koplugin/main.lua) sends no revision or event time. Use receipt time for history, ignore a repeated last point and base changes on the last confirmed push. Independent changes remain available for review. The stock client may skip a jump when the percentages match.

**Physical verification remains pending separately for EPUB, PDF and CBZ.** Record the KOReader version, device, firmware, format, requested passage or page and observed result in both directions. Test repeated text, a different edition, offline divergence, reconnect, revocation and retry. Loopback evidence alone cannot qualify a device.

## Reader acceptance record

Baseline at `17d5c03df`, before adding a reader-specific grant. The prior Linux SDL observation used KOReader v2026.07.1. It did not use a physical device.

| Journey | Existing bearer client | Stock KOReader baseline | Physical qualification |
|---|---|---|---|
| Browse two pages | Loopback fixtures | Captured feed parsed | Pending |
| Sign in with device password | Not applicable | No grant, GET 401 and HEAD 405 | Pending |
| Search by title or author | No interface | Unavailable | Pending |
| Acquire primary EPUB and resume a byte range | Loopback fixtures | Blocked on sign-in | Pending |
| Revoke one pairing and retry the saved link | Loopback fixtures | Blocked on sign-in | Pending |

After pairing and progress changes, local automated OPDS and KOReader tests exercise reader credentials, search, acquisition, range requests, revocation and reading position exchange. Physical sign-in, interrupted downloads, exact resume after a device restart and the return trip to Library still need a client run. A successful server test alone does not qualify firmware.

For each new client run, record application version, platform and firmware, file format, sign-in, query, acquisition, range handling and the result after revocation. Use disposable generated publications. Do not retain credentials, real profile identifiers, file paths or private titles.
