# Reading and Lens manual handoff

Use this brief in a separate thread after the implementation reaches main.

> Qualify the [reader and Lens plan](reader-and-lens.md) on a disposable Library with two test profiles. Record the build, client, OS or firmware, format, steps, expected and actual result, and any blockers. Ask for devices only as each is needed. Keep credentials, databases, personal notes and media local. Leave provider priorities unchanged.

## Generate original media

From the Library root with Node 24 or newer, run `node tools/reading-sample.mjs reading-check` in a clean disposable checkout or supply a fresh absolute directory outside the checkout. The parent must exist. Import only the media folder. Keep expected.json outside the watched path. It contains SHA-256 hashes, character locations and duplicate lines. These are fictional titles with no public provider IDs. Use the [edition comparison](book-provider-quality.md) for catalog accuracy. Do not add the fixtures to the fixed ingestion baseline.

| Area | Exercise | Expected evidence |
|---|---|---|
| Device sync | Pair KOReader and a read-only catalog separately. Transfer the two English EPUBs. Interrupt one download and revoke a grant during a retry. Repeat a complete paired shelf transfer unchanged, then present changed bytes under the same name. | No progress mapping from a partial download. An identical authorized transfer can return 304. The shelf tool retains the old file on a mismatch. A revoked password cannot reuse a validator. |
| Offline reading | On both iPhone and Android download Ledger, Counter.pdf and Counter.cbz. In airplane mode turn through pages 99, 100 and 128, add notes, restart and rewind. Advance the same edition elsewhere and reconnect. Repeat with a closed, unchanged local copy. | Counters agree. Divergent edits require a choice and notes survive independently. An idle clean copy accepts the newer confirmed position. Check expiry, sign-out, process restart and profile isolation. |
| Lens and Notebook | On Ledger search for Élise Morel at entry 120 and then 60. Check the supported speech and place cues in both languages. Associate the editions explicitly in the test library. Compare the key line at entry 60, the repeated lantern sentence and the French version. | Earlier mentions at 120 are 2, 60 and 119. At 60 only 2 remains. No automatic appearance or future reveal. An ambiguous sentence alone cannot justify moving a highlight. Preserve the original when no reliable translation is available. |
| Metadata | Check Registre for the original title and translator Camille Rivière. Compare an enriched copy and its original. | Record evidence per field. Verify manual overrides, protected covers, clean teaser and edition identity separately. A missing edition ID must not disable reading or Lens. |
| Discovery and personal tools | Use an existing series fixture, change a release date, leave the Dashboard active with Releases closed for 15 minutes and switch profiles. Exercise a wish, private export, recap and manual physical progress. | Only the eligible profile sees an alert. No duplicate after refresh, no automatic acquisition or progress change from a preview. Disable statistics and confirm the profile preference. |
| Readest | Follow the [Readest pairing steps](../contracts/opds.md#readest-progress). Push from a paragraph with emphasis, resume in Library, move back and pull in Readest. Try automatic sync after restart, a PDF page, offline divergence, revocation and a separate note import. | Record client version and platform. Confirm the exact text run or page, independent conflict choice and rejection after revocation. |
| Kindle | Follow the [personal delivery checks](kindle-delivery.md) with a permitted sample and approved sender. | Separate SMTP acceptance from Kindle receipt, verify conversion and retry suppression. |
| External clients | On a disposable reader follow the [wireless shelf checks](kobo-wireless.md), including automatic two-way progress, wireless annotations, repeat sync, revocation and the separate read-only mode. Follow the [Kobo USB protocol](kobo-bridge.md) against a disposable snapshot. Verify Apple Beacon lookup and supported offline playback separately. | Record exact client versions and locator round trips. Never write the live Kobo database. Record wireless outcomes separately from USB. Folder staging cannot establish Kindle progress return. |

For a generic folder use the same read-only pairing and password handling as the Kobo guide. Run `node tools/kobo-shelf.mjs <catalog-address> <existing-local-folder> --folder`. Review before forwarding any file.

## Optional evidence and decisions

- If synthetic cases pass, use authorized local copies of a reflowable book, a published translation or revision, and matching recorded narration. For adaptation checks use two episodes and a second cut with known timecodes, including dialogue without matching subtitles. Supply expected locations and cut identifiers separately. The generated files cannot establish recording quality, rights, commercial catalog coverage or firmware compatibility.
- Keep new commercial sources behind the existing rights and cost review. Keep Notebook local to Library. Managed cross-server sync through Tuvima+ and any AI recap change require separate product decisions. No decision is needed for the local checks.
