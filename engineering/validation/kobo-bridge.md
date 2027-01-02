# Kobo native reader bridge

**Experimental · 30 December 2026** · [Reader qualification](reader-and-lens.md) · [Pairing](../contracts/opds.md)

The bridge works with the original Kobo reader software and sideloaded books. It does not require KOReader, a Kobo store proxy or a Tuvima ID. Use a private test profile and generated books. Keep all snapshots local. A device database can contain other people's data, tokens and notes. Never upload it to Library, store it in the repository or include it in a support request.

## Copy the selected Library shelf

1. Create a read-only pairing, select the books or collections in Devices and connect the Kobo by USB. Start with a disposable mount. Use Node 24 or newer.
2. Make the reader password available only to the child process as TUVIMA_READER_PASSWORD using a local secret prompt. Keep it out of command history. Use the HTTPS catalog address ending in /reader-catalog/opds with no query.
3. Run `node tools/kobo-shelf.mjs <catalog-address> <mount-root>`. The tool requests only the selected shelf, follows its pages and writes EPUB and PDF under Tuvima, grouped by the opaque feed ID. On a repeat the bridge offers the SHA-256 of each local file over the authenticated connection. A matching strong ETag and HTTP 304 avoid the file transfer. Older servers can return the whole file for comparison. Exit 2 means the received file differs from the existing copy. Both removal and replacement require separate review. Exit 1 stops the operation and retains prior completed transfers.
4. Eject safely. Let Kobo index the books and add a native highlight and note. Connect again. Observe whether firmware preserves the title, location and annotation after a restart.

A Library collection currently determines which files travel. Native shelf names are read back for diagnosis. The tool never edits native membership or removes books. A different profile folder does not hide books from someone using the same physical reader.

## Review one book

Use a consistent, closed **copy** of the native database and the matching book under its original relative path. The [native bookmark field notes](https://boehs.org/node/kobo-sqlite) describe the observed file URI and container paths. Firmware can differ. Do not use a running database or copy an incomplete SQLite journal.

```text
node tools/kobo-notebook.mjs export <snapshot.sqlite> <relative-path> <book-file> <new.json>
node tools/kobo-notebook.mjs review <fresh-snapshot.sqlite> <relative-path> <book-file> <previous.json> <notebook.json>
node tools/kobo-notebook.mjs stage <fresh-snapshot.sqlite> <relative-path> <book-file> <new-preview.sqlite> <notebook.json>
```

Use forward slashes for the path relative to onboard storage. Only local EPUB and PDF content rows of type 6 are eligible. Choose one workflow for the JSON file.

- **Notebook** → choose the title, import and review the source before confirming. The limit is 500 entries and 2 MB. Foreign locations remain unplaced. Repeat imports retain the original version. A changed note may produce a second version for review. To test the return path, edit a note and export just that entry as Notebook JSON. Stage validates the original book bytes and each annotation revision before updating the new preview copy. A changed, hidden, missing or ambiguous anchor stops the batch. No delete or empty note is sent.
- **My Activity** → add or edit a copy, load the JSON, check the title and save explicitly. An integer percentage is rounded down. Only the native finished flag marks completion. No page or chapter is inferred and digital progress and Lens stay unchanged.

Keep the original export as the comparison point. Before staging, use review with the updated Kobo snapshot and the selected Notebook export. It reports incoming, outgoing, converged, missing and conflicting notes, changed progress and shelf differences. Exit 2 means review is needed. Recheck both versions before selecting individual edits. A missing item never causes a deletion. Neither a cleared note nor a different book can overwrite the original.

Never install the preview database on a reader. It is a test artifact. A verified native write path, wireless authentication, resuming at a precise locator, native shelf changes and a restart round trip remain release gates. Record only model, firmware, format, checks and outcomes. Review the device's actual schema and local synchronization behavior before allowing writes.

## Automated checks

Run `node --test --test-concurrency=1 tests/build/kobo-*.test.mjs` and the NotebookDialogTests and PersonalReviewDialogTests in MediaEngine.Web.Tests. The SQLite and catalog fixtures simulate native rows and selected pages. They cannot verify firmware.
