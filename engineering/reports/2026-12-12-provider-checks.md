# Provider checks and library baseline · 12 December 2026

**Decision.** Keep the working movie, TV, book and audiobook paths. Prioritize local availability, retry behavior, episode order and preservation of good covers before adding more services. The [proposal](../proposals/2026-12-12-metadata-provider-access.md) gives the simple flow for all 14 library types. These checks establish a baseline for that proposal. No provider changes were deployed.

## What people could see in the recent library

At 20:36 UTC, **533 of 534 registered catalogue files linked to a work marked Ready**. That is **268 of 269 distinct linked works**. One video needed media inspection. There was also one failed EPUB with an unreadable archive directory, no asset ID and no other successful log entry for that path. Repair or replace that file before retrying. Neither problem supplies evidence of a failed metadata service.

| Kind | Files linked to Ready works | Distinct Ready works | What we could verify | Decision |
|---|---:|---:|---|---|
| Movies | 6/6 | 6/6 | All six had TMDB IDs and TMDB backgrounds. | Keep TMDB first. Include same-title remakes in the next test. |
| TV | 36/36 | 36/36 | 36 distinct TVDB episode IDs across three show parents. | Keep TheTVDB where approved. Manually verify special, split and absolute orders before trusting another catalogue’s coordinates. |
| Books | 26/26 | 25/25 | Apple supplied claims on all 25 works. The broken EPUB is outside this denominator. | Keep Apple. Try Open Library only for an identified edition when permitted. |
| Audiobooks | 292/292 | 28/28 | Apple supplied claims on all 28. Only 14 had ASINs, though 274 files carried one. | Trial regional Audnexus by known ASIN. An ASIN-only design would leave half the works here without that route. |
| Music | 82/82 | 82/82 | 80 tracks with MusicBrainz claims and 74 with Apple claims, with overlap. All 42 album parents represented by embedded art, widths 600–4,000 px. | Prefer local covers of the right edition. Allow music identification to recover independently of artwork. |
| Other videos | 91/92 | 91/92 | One pending media inspection. | Offer a file-specific action. Skip catalogue searches. |

View stores personal media separately. The Ready counts exclude those files. There was no comparable sample for documents, YouTube, comics, other audio or other reading. Vault was excluded by design. Two music tracks had saved LRCLIB lyrics. No stored subtitle rows were observed in this sample. We cannot infer the number of eligible searches, embedded streams or local files from these rows.

**How measured.** Read-only aggregate SQLite queries on the configured server, with query-only mode and read transactions. Count non-orphaned media assets with a library outside Vault, joined through editions to works. For each kind count files, distinct work IDs and the subset with non-null work `ready_at`. Count parent album and show IDs separately. File presentation timestamps ranged from 19:34:33 to 19:35:57 UTC. Group provider claims by work and check canonical IDs on the assets. Count personal assets separately. No personal titles, paths, secrets or private records are included. This measures saved state, not source-folder completeness, correct editions, playable files or whole-run completion. One scrub preview was still awaiting retry. A timestamp pair for a video was inverted, so these records cannot support a reliable end-to-end timing comparison.

**The earlier generated sample is separate.** Before setup, 22 generated inputs waited for configuration (7 movies, 8 TV, 7 comics). The later real catalogue contains different files. It cannot demonstrate recovery of those 22 or a speedup. The running build predates the final [ingestion reliability changes, section 9](../specs/ingestion-reliability-and-speed.md). No restart, rescan, replay, key change or new library ingestion was performed.

## Public checks

Small sequential HTTPS checks from this machine used public examples, no API credentials and no user library data. Each row tests three **different** cases. Times are rounded elapsed milliseconds for the successful responses including parsing. Public success means the requested fields were present. No artwork, media or subtitle downloads were tested. These samples show feasibility and failure modes. They cannot measure uptime, prove permission to redistribute results or establish the correct edition.

| Request and required evidence | Passed | Successful time | Interpretation |
|---|---:|---:|---|
| Apple US ebook search, expected title and author in first five | 3/3 | 252–497 ms | Useful for candidates. |
| Apple US audiobook search, same test | 3/3 | 264–338 ms | Several narrations can share a title. |
| Open Library ISBN, expected title | 3/3 | 283–383 ms | A targeted lookup looks practical. Current list support is separate. |
| Audnexus US, exact ASIN, title and narrator present | 3/3 | 61–141 ms | Good pilot for known editions. No regional discovery or Audible search tested. |
| MusicBrainz release-group text search, album and artist in first five | 0/3 first, 2/3 on repeat | 450–515 ms | Four HTTP 503s across six calls. Keep local data and retry with backoff. |
| MusicBrainz by release-group ID and title | 2/3 | 458–851 ms | One 503 even with an ID. This endpoint differs from Tuvima’s recording search. |
| Cover Art Archive by release group, approved front with a 1200 thumbnail reference | 2/3 | 1,181–1,475 ms | All three returned image metadata. The third approved front lacked that size. No visual quality or edition guarantee. |
| Apple US album search, album and artist in first five | 3/3 | 158–208 ms | Fallback candidates. Image resolution and usage rights require separate checks. |
| LRCLIB search, track, artist and timed lyrics present | 3/3 | 193–350 ms | Verify duration and version before applying. |
| YouTube oEmbed, title, author and thumbnail referencing requested ID | 3/3 | 75–102 ms | Basic public metadata only. No Data API test. |
| Wikidata entity JSON, expected English label | 2/3 twice | 152–237 ms | All IDs returned HTTP 200. Q42 returned the entity but the check could not read its expected label. This does not exercise reconciliation. |

### Cases for repeat checks

- Apple `itunes.apple.com/search`, country US, limit 5, entities ebook, audiobook and album. Use Pride and Prejudice / Austen, Frankenstein / Shelley and Moby Dick / Melville. Open Library `/isbn/{isbn}.json` used 9780141439518, 9780141439471 and 9780142437247 respectively.
- Audnexus `/books/{asin}?region=us` used Project Hail Mary B08G9PRS1K, [Dune B002V1OF70](https://www.audible.com/pd/Dune-Audiobook/B002V1OF70) and [Harry Potter B017V4IM1G](https://www.audible.com/pd/Harry-Potter-and-the-Sorcerers-Stone-Book-1-Audiobook/B017V4IM1G). An initial exploratory pass had one hit, one unrelated edition and a 404. Two incorrect input IDs were replaced for the scored pass. Always check the returned title.
- MusicBrainz `/ws/2/release-group` searched quoted album and artist pairs. For direct requests to MusicBrainz and Cover Art Archive use Abbey Road / Beatles (`9162580e-5df4-32de-80cc-f45a8d8a9b1d`), Thriller / Michael Jackson (`f32fab67-77dd-3937-addc-9062e28e4c37`) and Rumours / Fleetwood Mac (`416bb5e5-c7d1-3977-8fd7-7c9daf6c2be6`). Use an identifying user agent, space service requests by several seconds and honor retry deadlines.
- LRCLIB `/api/search` used Yellow / Coldplay, Africa / Toto and Dreams / Fleetwood Mac. YouTube `/oembed` used jNQXAC9IVRw, aqz-KE-bpKQ and M7lc1UVf-VE. Wikidata `Special:EntityData` used Q42, Q937 and Q7259.

## Saved connection checks and offline coverage

The Engine recorded valid checks for TMDB, TheTVDB, Comic Vine, SubDL, Apple, MusicBrainz, LRCLIB, Open Library and Wikidata reconciliation. Open Library took 15.5 seconds in that check. The separate YouTube credential check reported invalid credentials. MDBList and Stash-box reported invalid format. Only address those connections if wanted. A connection test does not establish lookup quality or subtitle download rights.

Of 181 saved Wikidata bridge operations, 61 succeeded and 120 recorded no result. **Seven of those 120 also carried a transient failure category.** Treat those as unresolved for analysis. Verify durable retries on the updated build before drawing conclusions about coverage. A successful connection or public entity fetch cannot establish the outcome of an identity search.

The selected offline tests passed **116/116** using existing Debug QA assemblies under `bin/ingestion-qa/Debug/net10.0` with `dotnet vstest`. Reproduce with the following FullyQualifiedName substring filters joined with OR in each suite.

| Suite | Passed | Filters |
|---|---:|---|
| Providers | 93 | ProviderRecording, MusicBrainzRelease, YoutubeVideoLookup, TvdbFlowParity, TmdbSeasonEpisodeCatalogue |
| Ingestion | 23 | NfoHintReader, NfoClaimSeeder, IdentificationSourceGate |

These cover recorded provider responses, text tracks, music and TV handling, video IDs, local hints and source gating. They do not certify a fresh build. No new authenticated comparisons, paid operations, account creation or credential extraction were performed. Comic Vine issue accuracy, SubDL search and download, authenticated TV order comparisons, richer YouTube fields and optional artwork services remain unmeasured. Use the [release checks in WP7](../proposals/2026-12-12-metadata-provider-access.md) after implementation.
