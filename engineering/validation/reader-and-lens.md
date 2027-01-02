# Reader and Lens qualification

**Reviewed 2026-12-30** · [Locked plan](../specs/reading-across-devices.md) · [OPDS and KOReader](../contracts/opds.md) · [Metadata comparison](book-provider-quality.md)

Start a separate [manual qualification thread](reading-manual-handoff.md) with the offline stress pack after automated checks finish.

## What can be demonstrated

Use a disposable Library, two profiles and generated media. Pair directly. No Tuvima ID, Social account or paid relay is part of this path. Verify that searching, opening Lens, previewing another version and downloading a file all leave progress unchanged.

| Client | Evidence available | Qualification still needed |
|---|---|---|
| OPDS | Loopback catalog, search, range and revocation checks. The ordinary grant cannot write progress. | Record a stock client version, authentication, pagination, interrupted download and revocation with that client. |
| KOReader | Separate progress grant. Tests cover exact supported EPUB locations, PDF and CBZ pages, changed bytes, duplicate pushes and a divergent offline choice. | Physical firmware sign-in, both directions after restart, partial downloads, cover changes and network interruption. Only a verified full acquisition creates a new sync mapping. |
| Kobo | [Private wireless adapter](kobo-wireless.md) offers a selected EPUB collection, automatic KoboSpan position exchange and private annotations with a separate opt-in pairing. Read-only delivery still supports manual progress review. [Experimental USB bridge](kobo-bridge.md) copies a paired shelf, reads native snapshots, previews manual progress and stages edited notes on a separate copy. | Check native import, collections, locators, notes and restart on firmware. No live database write. Verify stock wireless initialization, shelf refresh, ranges and revocation separately. Never infer a deletion from a missing item. |
| Readest | OPDS, optional two-way progress and a dedicated [Readest notes grant](../contracts/opds.md#readest-notes-and-highlights) for selected EPUBs. Single-book JSON import is separate. | Verify direct connection, exact placement, repeated edits, collisions, receipt retry and revocation against a named native build. |
| Kindle and mail readers | [Personal Kindle email tool](kindle-delivery.md) and manual transfer. | Check actual mail acceptance and Kindle receipt separately. No Kindle progress return. |
| Android mobile | Native CI run [52704198892](https://github.com/Tuvima/tuvima-library/actions/runs/52704198892) on `3272fffb5` passed. Tests cover digest mismatch, journal isolation and retry handling. Offline reader scope is PDF, numbered CBZ and simple EPUB text. | Test airplane mode, process restart, credential revocation, profile switching, interrupted resumes and storage expiry on hardware before promoting support. |
| Apple | iOS Downloads supports simple EPUB text, numbered CBZ and PDF up to 256 MiB. Offline Lens searches earlier EPUB pages. | Check download integrity, expiry, cold restart, account switch, conflict replay, notes and confirmed lookups on iPhone. No device qualification yet. |

Revocation blocks future requests. The paired stream also rechecks the device on first read, after seeks and after each 256 KiB of source data. Bytes already buffered or saved on a reader cannot be recalled. Use a large generated file, revoke during transfer and confirm the client cannot resume or obtain a receipt. Repeat through the public edge. Record device model, version, format and visible outcome only.

## Books without a Wikidata edition ID

Run `LocalEditionsKeepNotebookLensAndPairedProgressWithoutAnEditionQid` in the Debug API tests. It takes every title without an edition ID in `tools/published-editions.json` through a loopback reader using generated EPUBs. The work supplies context for Lens. The local copy and its fingerprint identify the source for saved passages and paired progress. Check search, full download, a device update, private note retrieval, recall at the confirmed position and a return to an earlier location in Library. Opening Lens must leave the saved revision alone.

Repeat with a replaced file and a Kobo snapshot. The original fingerprint must survive import and export. A foreign location stays unplaced until corrected. Only reached passages from the current copy can appear in private Library recall, without the accompanying notes. Verify that changing a placement also removes the passage from its previous location. A work match alone cannot establish that two copies have equivalent locations.

## Character and setting clues in book text

In the Library EPUB reader, select a name or open Lens and choose the earlier-encounter lookup. Test with an exact location on the current copy, then repeat with a confirmed reader position. A coarse manual chapter cannot identify a paragraph. A different file fingerprint, inaccessible title, Vault title, Beacon request or followed session must not open the book for this lookup.

Use `PrivateWorldBookTests` for original test paragraphs associated with the Beloved and Norwegian Wood identifiers. The published ingestion fixtures have no novel text. Check that the selected name appears as a mention with a jump to the paragraph, never as an appearance or recap event. Supported English, French, Spanish, German, Italian and Portuguese speech and location phrases can suggest a possible character or setting. Two different paragraphs must support the same role. In an unrestricted profile, a name in the matched copy's existing description can corroborate one cue. A description alone supplies no placement or role. Verify that changing the reached position removes later clues and that the lookup leaves shared Universe data and progress unchanged.

The local reader accepts plain paragraphs and common inline formatting such as emphasis, bold text and nested spans in a linear, unencrypted XHTML spine with an exact supported text point. It checks the full file hash up to 8 MiB, reads through at most 128 spine entries within an 8 MiB chapter budget, and skips unsupported markup. It sends no text to providers and retains no derived index. Try a selection inside italics, one immediately after them and a name split across spans. Earlier mentions should jump to the first readable text of each paragraph. A word cut by the selection must stay out of the results. A selected name can still earn a clue after the first 128 candidates. Device sync also supports exact indexed text runs, with stricter whitespace checks. Check a licensed copy separately for actual title coverage. Record counts and format limitations without storing excerpts.

## Cross-media checks

1. Repair one field, then undo a group after a concurrent edit. Confirm manual corrections survive. Keep unapproved provider images out of new delivery copies. Compare the original and generated EPUB, including spine order, and repeat the position round trip. No format conversion is qualified by this check.
2. Import identical text at distinct locations twice. Replace the edition and verify that earlier saves retain their original references. Review exported notes as each profile. Avoid collecting excerpts in test logs.
3. Seek backwards in a story with an earlier mention, speaker label and verified appearance. Check that later evidence disappears from counts and labels. Repeat after a single-detail reveal, a file replacement and a profile switch. Recaps use accessible local evidence. The default return prompt interval is seven days and is configurable.
4. Preview a matched sentence and narration in each direction. A reviewed screen comparison requires review privileges and an accessible corresponding passage. Matching scenes may show different times. Missing evidence never establishes an omission. A temporary episode lookup requires the selected episode. In Library, keep a captioned movie or episode scene in adaptation review. With the same administrator profile, open Lens from the corresponding EPUB selection, saved highlight or page and choose Compare with a movie or episode. Check the chapter, scene time, excerpt and caption in both directions. The midpoint of the selected range must fall in a unique kept passage. Verify that changing the review, edition or profile invalidates the jump. With spoiler protection, the book must be finished or past the matched section and a book-to-screen preview also requires reaching the scene end. Use Watch from this scene or Read from this passage to continue explicitly. A different default cut must not receive the jump. For a confirmed omission, there is no jump to the missing side.
5. Follow a series with a missing volume and refresh My List after a date change. Check the wish and private alert against a second profile. The active Dashboard also checks every 15 minutes. A closed Releases button may update its count. An open view keeps its state until refreshed. Coverage depends on available series manifests and credits. No outside acquisition or background notification delivery is implied.
6. Try pace estimates with too few page turns, recorded narration at a gap and language tools without installed voices or translation models. Record a separate paper copy and opt into the private calendar. Confirm the playback position is unchanged. Disabling review stops new manual activity days without deleting existing history.

## Automatic passage and scene matches

Use **Compare** as an administrator without opening the scene editor first. The local Universe graph must link the screen work to the book through a current Wikidata based-on or derivative-work relationship. An episode can inherit a link from its season or show. No title search, new provider request, speech recognition or AI model runs here.

Check the same line from the EPUB and from the paused player after the caption ends. Lens looks for a continuous quotation of 9–40 normalized words in up to three adjacent cues, with at least six distinct words of three or more characters. The phrase must occur once in the book and once in the track, and agree with a specific proposal from the existing caption matcher. An automatic preview says how it was found. It saves no review, omission or progress. Use **Scene matches** to correct, keep or reject the proposal. A kept review takes priority. A rejection, correction or conflicting match must prevent an automatic jump.

Use a second visible edition, repeated dialogue, a profile without review access and a rewind before the last cue as negative checks. Preserve the same spoiler checks as for reviewed scenes. Only the local selected caption track is used. For bounded work, skip automatic lookup above 64 linked screen files or four linked books, and skip EPUBs larger than 32 MiB and tracks above 12,000 cues or one million characters. Manual comparisons remain available.

## Adaptation changes and omissions

Use the same private reviewer on both sides. In the adaptation editor, keep a current pair and compare from Lens. When three words on each side uniquely bracket a short change, Lens shows the words in the passage and caption, including an empty gap on either side. Check a second cut with the same passage. Unmatched beginnings and endings, repeated context and punctuation alone should not produce a change. The comparison describes the available excerpts only.

Review two scenes in reverse order against two distinct, nonoverlapping book spans. Lens should flag the order change on either scene for an unrestricted profile or once both copies are finished. Unreviewed, repeated or overlapping spans are insufficient.

In the editor, select **Mark passage as omitted** or **Mark scene as screen-only** after checking the entire other version. Confirming replaces the decision for that pair. Rejecting a poor match is a separate action. Reset the review to remove the finding. A passage can also be marked after browsing to a corrected location. A screen-only finding requires captions for Lens.

Verify from the side that exists. An omitted passage has no target time. A screen-only scene has no target chapter. A protected profile must finish the version that lacks the material. Change the profile or file and check that the decision no longer appears. A missing caption, pending or rejected match, or a different episode never establishes an omission.

## Evidence boundaries

The integrated Windows build used .NET 10.0.405 with warnings treated as errors. The selected regression run passed 1,170 tests across Storage, Contracts, Application, API, Web, Domain, Ingestion, Processors and Intelligence, with four skips. The full ingestion project separately passed 888 with two link-related skips on a single worker. Its first run encountered a Windows sharing violation in the FLAC tag replacement fixture. No ingestion test was removed or relaxed. The project and selected results overlap.

The 35 JavaScript reader checks passed, including the installed-only language tools. A focused follow-up passed all eight reader-copy, KOReader and offline reading cases, including revocation partway through a stream, original file preservation and exclusion of retailer covers or artwork with a remote URL. These checks do not establish client firmware compatibility.

The paired ingestion sample is small. Two final runs agreed on the same 13 items, including isolation of neighboring volumes. Provider licensing, regional completeness, descriptive quality and coverage of editions without reliable identifiers remain separate gates. The current implementation adds no provider credentials or paid source. Keep the existing defaults until a field-level comparison and permitted delivery rights support a change.
