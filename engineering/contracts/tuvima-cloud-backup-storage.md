# Tuvima Cloud backup storage: contract for Tuvima ID (v0)

> **Status:** v0, 2026-12-03. **Tag: Planned.** Tuvima's side does not exist yet; Library builds against `ITuvimaCloudBackupStore` (its stand-in storage is chosen in `config/tuvima_cloud_backup.json`). Source: spec `tuvima-cloud-backup` (D1, D2, D6, D8 to D10) and the handoff of 2026-12-02. Same section style as the self-hosted apps contract; this note does not change it.

## 1. What this is

Library seals a backup on the owner's computer with a key made from the owner's passphrase, then stores the sealed bytes with Tuvima ID, per account. Tuvima ID cannot read them and must not try. Each blob is a Library settings and personal-state backup, a few megabytes.

## 2. What Tuvima ID stores

Per Tuvima ID account (not per server: a fresh install has no linked server, spec D9), up to **5** blobs. For each blob it keeps only:

| Field | Meaning |
|---|---|
| `name` | A name Library makes, `tuvima-backup-<yyyyMMdd-HHmmss>.tvcloud`, up to 128 characters, letters, digits, `-`, `_`, `.` only. It is the blob's address. |
| `created_at` | The time Library says it was made (UTC). |
| `size_bytes` | The blob's length. |

Nothing else: no contents, no hash Library did not send for transport, no server name, no titles. Log only that an upload, download or delete happened.

## 3. Calls

All calls are for the signed-in account, using Library's own app client (like section 9.2 of the self-hosted apps contract) with a `backup` scope. They must work **before any server is linked** and must not count against the 3-server limit.

| Call | Purpose | Answers |
|---|---|---|
| `GET /backups` | List the account's blobs, newest first: `[{name, created_at, size_bytes}]`. | `200`; `403 plan_required`; `403 plan_lapsed` |
| `PUT /backups/{name}` | Store one blob (raw bytes, `Content-Length` required, `X-Created-At` header). The same name overwrites. It **never removes anything older**: the new blob is held as pending until Library confirms it (next row). The total-size check counts the blobs a confirm would replace as already gone. | `201`; `403 plan_required`; `403 plan_lapsed`; `413 backup_too_large`; `409 account_full` |
| `POST /backups/{name}/confirm` | Library has downloaded the stored copy and checked its size and hash: it is good. **Now** the account keeps its 5, replacing the oldest. The confirmed blob is never one of those removed, even when another blob carries a later `created_at` (a computer clock that ran ahead). A pending blob that is never confirmed is deleted by Library (`DELETE`) or expires after 24 hours; either way no older blob is lost. | `204`; `404`; `403 plan_required`; `403 plan_lapsed` |
| `GET /backups/{name}` | Download one blob's bytes. | `200`; `404`; `403 plan_required`; `403 plan_lapsed` |
| `DELETE /backups/{name}` | Delete one blob. Deleting a missing blob is `204`. | `204`; `403 plan_required`; `403 plan_lapsed` |

Error bodies carry a short code only (above). Library writes the plain words itself. Library treats any network failure, timeout or `5xx` as "Tuvima Cloud can't be reached right now."

## 4. Limits (proposed; Library reads its copies from `config/tuvima_cloud_backup.json` and tunes them in CB-WP6)

| Limit | Proposed value | Who enforces |
|---|---|---|
| Blobs per account | 5 (oldest replaced when a copy is confirmed) | Tuvima ID, at the confirm call |
| Size of one blob | 10 MB | Tuvima ID (`413`); Library checks first and does not send |
| Total per account | 50 MB, counted after the oldest is replaced | Tuvima ID (`409`); Library checks first and does not send |

## 5. Plan check

The account's plan must include the feature **`cloud_backup`**. Tuvima ID checks it on every call above, whatever Library's own copy of the plan proof says (contract section 6). Which Trove levels include it is Tuvima's decision.

## 6. Lapse (spec D10)

If the plan pauses past its grace period: keep the blobs **90 days** (proposed), then delete them. During that time `GET /backups` still answers (so Library can say what exists), but `PUT` and `GET /backups/{name}` answer `403 plan_lapsed`, and Library says so in plain words. Tuvima tells the owner before grace ends (Library also shows its own line).

## 7. Privacy and abuse

- Tuvima ID never sees the passphrase or any key, and never needs the plain bytes. Treat every blob as opaque.
- Wrong-passphrase attempts happen on the owner's computer, offline. No rate limit is needed from Tuvima for that. Normal rate limits on the calls themselves are fine.
- A blob starts with the 8 bytes `TUVSEAL1` (Library's sealed envelope, version 1). Tuvima may check that prefix to refuse junk, and nothing more.

## 8. Open questions for Tuvima

1. Can the `backup` sign-in finish before any server is linked, without using one of the 3 server slots? (It should not use one.)
2. Which Trove levels include `cloud_backup`, and is a per-account cost of 50 MB acceptable?
3. Is 90 days of retention after a lapse acceptable?

## 9. Library's side, for reference

`ITuvimaCloudBackupStore` (list, put, confirm, get, delete) and `ITuvimaPlanFeatures` (`HasFeatureAsync("cloud_backup")`) in `src/MediaEngine.Application/Backups/`. When Tuvima ID ships this, Library adds one implementation of each and a new `store` value in the config; nothing else changes.
