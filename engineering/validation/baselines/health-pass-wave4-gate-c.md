# Health pass wave 4, Gate C: the "after wave 4" ingestion and Local checks

Gate C of `engineering/specs/engine-and-dashboard-health-pass.md`. Compared with `engineering/validation/baselines/health-pass-L0-baseline.md`. Run on SHY-DESKTOP by a local Claude session on 2026-12-02. This file records results only. It does not change the spec's Status.

## Verdict in one paragraph

**Ingestion: PASS on speed and counts; two points need a human look.** The run settled in 70 min 34 s against 75 min 34 s before (6.6% faster, limit was no more than 10% slower). Every per-type count that Gate C names is identical to L0, including the TV files that name two episodes and the music albums. The run does show 1,750 small differences against L0 (almost all cover-picture version tags); I believe they come from live providers answering differently, but this run was not a replay, so that is not proven. Peak memory was 23% higher than L0. **Local checks: 18 passed, 2 failed (archive a photo; save a webhook), 2 partly done, 5 could not be checked or verified** (details below).

## Run

| Item | L0 (before) | Gate C (after) |
|---|---|---|
| Save point | `09421b98cc4c` | `ed3e3ef2d6b7` (main after PR 1559; includes wave 4, WP22 to WP24 of wave 5 and the Plex feature merges) |
| Date | 2026-11-30 | 2026-12-02 |
| Method | `tools/Run-IngestionBaseline.ps1`, `-NoBuild`, same media folder, read only, same budget (240 min) | identical |
| Media | `Z:\Development\testing\media\real_media` | same; names, sizes and times unchanged before and after |
| Provider answers | 4,906 recorded, 0 missing | 4,833 recorded, 0 missing |

Caveat: main is not the wave 4 close commit (`648b5b88b`). It also contains later wave 5 work and Plex merges, so the comparison covers all of that, not wave 4 alone.

## Timings

| Measure | L0 | Gate C | Change | Limit | Result |
|---|---|---|---|---|---|
| Settled (3 identical snapshots, no running work) | 75 min 34 s | 70 min 34 s | -6.6% | no more than +10% | **PASS** |
| Whole tool run | 4,563.0 s | 4,264.8 s | -6.5% | no more than +10% | **PASS** |
| Peak Engine working set | 1,142 MB | 1,404 MB | +23% | not set by the brief | **Needs a look** (not a stated pass or fail item; wave 4 added the Plex and View work, and L0 ran with a different library mix of background tasks. Not diagnosed.) |
| Peak private memory (Gate C only) | n/a here | 1,236 MB | | | recorded |
| Engine at the end, idle | | 365 MB working set | | | recorded |

Not extracted for Gate C: time to first idle and median job time (L0 had 15 min 46 s and 743 s). The data is in the saved baseline record; nothing was concluded from it.

## Counts per media type

Same on both runs (the comparison tool printed one table because the numbers match):

| Media type | Assets | Works | With Wikidata ID | With artwork | Review pending |
|---|---|---|---|---|---|
| Audiobooks | 292 | 36 | 22 | 292 | 0 |
| Books | 26 | 27 | 22 | 26 | 0 |
| Movies | 6 | 6 | 6 | 6 | 0 |
| Music | 82 | 124 | 0 | 82 | 0 |
| TV | 36 | 42 | 0 | 36 | 0 |

Items 442 (same), View items 236 (same: 22 photos, 214 videos). **PASS** on the headline counts, including the two-episode TV files and music albums.

One count differs: Music review items already closed went from 2 to 0.

## The 1,750 differences, classified

| What | How many | Class |
|---|---|---|
| Cover picture version tags (`cover_url_s/m/l`) changed for audiobooks | about 1,700 lines over many files | Provider variance (the version tag follows the picture bytes the provider returned) |
| One audiobook set embedded picture hash changed (same address and size) | 21 files | Provider variance |
| Narrative-root label and ID (Tolkien's legendarium) moved from one Lord of the Rings book to another | 2 groups | Provider or Wikidata variance, order dependent |
| Identity jobs: Ready 28 to 33, ReadyWithoutUniverse 153 to 148 | 5 jobs, six Expanse audiobooks moved between the two states | Needs a look |
| Music group "Greatest Showman Reimagined" split once (one song in a "deluxe edition" group) | 1 song | Needs a look |
| Music review items 2 to 0 | 2 | Likely a fix or provider answer (not diagnosed) |

None changes the per-type counts. I did not run a replay (`-ReplayFrom 20261130-104219-health-pass-L0`), which would answer the same provider answers to both builds and so separate code changes from provider variance. **Recommendation: run that one replay before calling the ingestion fully clean.** The L0 recording is kept for it; the Gate C run's own answers are saved too.

## Engine log during the ingestion

0 errors, 285 warnings (L0 had 17 errors and many more MusicBrainz warnings, because MusicBrainz was busy that day). Warnings are mostly MusicBrainz retries (61), Wikidata album rejections (33), people left unmatched because of shared names (16), headshot retries (12) and photos that could not be looked at for faces (12). Nothing new in kind.

## Wave 4 Local checks

Done on a copy of the finished store (no real media touched) with a headless Engine and the Dashboard on ports other than 61495 and 5016, signed in as a throwaway administrator. The Engine and Dashboard were stopped as soon as I finished.

| Check | Result | Evidence and notes |
|---|---|---|
| Settings, server general | PASS | Saved and reloaded |
| Settings, path test | PASS | Good and bad folder both answered correctly |
| Settings, library add | PASS | Added a scratch library; appears in the list |
| Settings, library edit and scan on/off | PASS | Pause scanning shows "Scanning is paused", toggling back on re-watches the folder |
| Settings, Scan now | PASS | Engine log shows the scan within about 2 seconds |
| Settings, organisation template | PASS | Library standard saved with Save changes and kept after reload. Observation: the example line shows "Sample Book.epub" even on a Videos library |
| Settings, sign-in policy | PASS | Changed session lifetime, saved ("Saved"), reload shows the new value |
| Settings, linked providers | PARTIAL | Add provider form opens with all fields; not saved because it needs a real provider account |
| Settings, write schedule | PASS | 60 changed to 45 minutes; kept after reload and the Engine reloaded its write-back setting |
| Settings, Write now | NOT VERIFIED | Button pressed; no message and no log line, "Last run" unchanged. File write-back was off and there was nothing to write, so I cannot tell a working button from a silent one |
| Settings, provider toggle and pipelines | PASS | Turned the Music fallback provider off, Review changes, Save; after reload Music shows only MusicBrainz. Movies, TV and Comics show "Needs setup" because the copy has no provider keys |
| Settings, media types | PARTIAL | The six media types list correctly with their providers; I did not edit each one separately |
| Settings, provider icon upload | NOT CHECKED | I found no icon upload control in the Plugins page in the time given |
| Photos View, scope picker | PASS | Shared Library and the personal scope switch; page text changes |
| Photos View, favourite | PASS | One item favourited; Favorites filter shows exactly one |
| Photos View, trash (Archive) | **FAIL** | Archive of one item shows a confirmation and then "Archived selected items.", but after a full page reload the item is still in All and the Archive filter is empty. Cause not found (no Engine log line). Could be a real fault or a read-only-folder rule that is not explained to the person; needs a fix brief. Archive of 88 selected items was cancelled |
| Photos View, galleries | PASS | New gallery created through Review changes and appears in the list |
| Photos View, shares | NOT CHECKED | No share control on an empty gallery; needs items in the gallery |
| Photos View, capacity line with locked Vault | PASS | "1.2 TB free of 1.8 TB" shows; the page says the Vault is set up but hidden |
| Artwork upload from file | PASS | A generated picture applied at once ("Uploaded, 400 x 600") |
| Artwork upload from URL | PASS | A public picture fetched and applied (800 x 600) |
| Collection create | PASS | New collection with one title created and shown under Curated |
| Collection update | PASS | Description saved through Review changes; reopening the editor shows it. Observation: the collection's Details tab still says "No overview is available yet" (it shows a different field) |
| Passkeys: list, rename, remove | NOT CHECKED | Needs a real authenticator; the page also says passkeys are off until a public address is set. Server side is covered by the 88 connection-point tests in the repository |
| Webhook or plugin event arrives once after Engine restart | **FAIL (could not run)** | Creating a webhook integration pointing at a local test receiver issued the key but then said "the webhook could not be saved", twice; the integration list shows 0 webhooks. No Engine log line explains it. So the restart test never started. Needs a fix brief or an explanation |
| Idle Engine stays quiet | PASS | Over 60 seconds with nothing running: 0.33 CPU seconds (about 0.5% of one core), 0 log lines |
| Requested file move starts within about a second | NOT CHECKED | Needs a Managed folder with a saved match; none on the copy |
| Real phone, TV, cast | NOT APPLICABLE | No device |

Other things noticed (not caused by this work, not diagnosed): the Engine logs "Invalid, expired, or revoked bearer token" about 50 times while pages were loading, twice per page load, none while idle; and Movies and TV libraries show "Folder offline" on the copy (the copy's folder paths may not match this machine's mounted media).

## What could not be checked

Passkeys, provider icon upload, shares, file move timing, Write now's effect, a saved linked sign-in provider, per-type media type edits, and the restart-once webhook test (blocked by the save failure above). Whether the 23% higher memory and the 1,750 ingestion differences are code or provider variance is also not settled.

## Where the evidence is

Run folder `.tmp/ingestion-baseline/20261202-134007-health-pass-wave4-gate-c/` in the main checkout (ignored by git): baseline record, Engine log, memory samples, the comparison file, and the recorded provider answers for a replay. The L0 run is in `.tmp/ingestion-baseline/20261130-104219-health-pass-L0/`.

## Plain English summary

The full real-media run after wave 4 finished faster than before (about 5 minutes quicker) and found the same number of books, audiobooks, films, TV episodes and albums, so nothing was lost. Memory use rose by about a quarter, and a few hundred small picture-tag and grouping differences appeared that are probably just the online services answering differently that day; one replay run would settle that. Most Settings, Photos, artwork and collection checks work. Two things look broken and need fixing: archiving a photo says it worked but the photo stays, and creating a webhook issues its key but then fails to save the webhook. A handful of checks could not be done without a real device or real accounts.
