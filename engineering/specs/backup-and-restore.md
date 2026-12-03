# Spec: Backup and restore (settings and personal state)

> **Status:** Locked (Version 11 added, Shy 2026-12-03: show and album fixes, fixes for files already in the Library; D27 to D32, WP12 to WP15; Version 10 added, Shy 2026-12-03; WP1 to WP6 of earlier versions are built, awaiting Local checks) · **Version:** 11 · **Last updated:** 2026-12-03 · **Related docs:** [Library access v3](library-access.md) · [Product overview](../product/overview.md) · [Videos spec](videos.md) D43, D46 (bookmark packs) · [Developer tools spec](developer-tools.md) D-P, WP25, WP26 (destinations, schedule, passphrase) · [Encrypted plugin keys](encrypted-plugin-keys.md) EK2 · [Delete groups](delete-groups.md) · [Safer deleting in View](safer-deleting-in-view.md)

> **Build note (2026-10-22):** Every packet is built and merged: WP1, WP2 (#397), WP2b (#405), WP3 (#421), WP4 (#424), WP5 "File missing" in search (#428) and WP6 export and import of a user (#431, with D20). Backups hold settings, personal state and typed corrections against recognition data, with no encryption; restore loads a fresh Library and re-attaches state automatically; a person can move to another Library with their sign-in, profiles and progress. Local checks L1 to L6 are in `engineering/validation/batch.md`.
>
> **Change note (2026-10-23):** the [Users, profiles and households](users-profiles-households.md) spec (Locked) changes parts of D19 and D20: a user file now holds a profile (or, for a household administrator, a whole household) and its sign-ins; it is imported under a household and email the administrator chooses (an email already used is no longer a reason to refuse; another email can be given); administrator roles are never carried; Read/Watch/Listen/View come along only when the administrator ticks "Keep their access", and library access never does. Users, profiles, roles and access in a full backup follow the profile-held model. Backups and user files from before that change are refused.

> **Change note (2026-10-29):** the Locked [library-access v3](library-access.md) spec (D7, LA5) removes all export and import of people. D10 (export is the same as backup), D19, D20 and WP6 are marked removed below; Backup and restore are unchanged and still rebuild every household.

> **Change note (2026-12-03, Version 10):** structural fixes are now kept (D21 to D26, WP7 to WP11): a locked or rejected match, a locked series placement, which episodes a file covers and an edition moved to another title travel in the backup, tied to the exact file, and win over the Engine's guess after a restore. Restore also asks where a library folder is now when its path is missing. The last two sentences of D14 are replaced by D21. Shy answered every question as recommended (1A, 2A, 3A, 4A, 5A). Planning record: `/plans/backup-restore-fixes/backup-and-restore-v10-proposal.md` in the project files.

> **Change note (2026-12-03, Version 11):** show and album fixes (a locked or rejected match on a whole show or album, recognised by a few of its episodes or tracks) are kept (D27 to D29), and kept fixes are applied at the end of a restore to files already in the Library, a newer current choice winning (D30 to D32). Shy answered A on all three questions. Planning record: `/plans/backup-restore-fixes/backup-and-restore-v11-proposal.md` in the project files.

## 1. Goal

A backup should hold what is hard to recreate: your settings, preferences and your own state (reading and watching positions, bookmarks, favourites). It should not hold your library's catalogue or your files. After a restore and a rescan, your personal state finds its way back to the right titles, even if a file has since changed (different encoding, file type or edition).

## 2. Scope

**In scope**
- What a backup contains and leaves out.
- How personal state is tied to a title so it survives a re-scan.
- What the person is told after a restore.
- The Vault's special case.

**Out of scope**
- Backing up media files, folders or artwork. That is an operating-system job (File History, Time Machine, a NAS), and the app says so.
- Community sharing of bookmark packs (deferred past launch, see Videos spec).
- Cloud backup or any Tuvima-hosted service.

## 3. Decisions made

- **D1. No media in backups (Shy, 2026-10-21).** Files and folders are never copied. They are an OS-level concern.
- **D2. Back up configuration, preferences and personal state only.** Library settings, provider settings (never secrets), profiles and access, preferences, reading and watching positions, bookmarks, favourites, ratings and similar personal choices. Not the catalogue (titles, matches, enrichment results, artwork), which a rescan rebuilds.
- **D3. Personal state is pinned to the canonical title (Shy, 2026-10-21).** Each saved item records how to recognise the title: its external IDs (for example Wikidata QID, IMDb, TMDB, a stash-box id), running time and edition. After a restore, when that title is added again, the state re-attaches even if the file's hash differs.
- **D4. File hash is the fallback.** With no canonical data, state re-attaches only to the exact same file (same fingerprint). Otherwise it cannot be matched and is dropped.
- **D5. Import everything, summarise, keep what is waiting (Shy, 2026-10-21).** Restore imports every saved item. The person is told counts only (matched, waiting for a file), never a list of each one. Items with no file yet are kept as waiting state and come back automatically if the file returns. They are kept for the same period as Missing files (90 days, or the configured setting) and then purged. Nothing is guessed.
- **D5a. Waiting items stay findable.** Search finds waiting items (using the "Missing" filter from Safer deleting) so a person can always locate something that was deleted or not yet re-added. The Recycle bin history shows items deleted before the backup was taken, so it is easy to check whether a gap was a deliberate delete.
- **D5b. No manual matching (Shy, 2026-10-21).** There is no "link to a file" button. Waiting items re-attach only automatically and quietly when the title or exact file returns, with a log entry. Search shows a waiting item with a plain "File missing" note, so someone can ask an administrator where it went.
- **D6. Same matching rules as bookmark packs.** One shared matcher, not two (IDs must agree, running time within the same tolerance, edition and cut handled the same way, "align by chapter" offered for a different cut).
- **D7. Vault.** The Vault's catalogue (titles, performers, studios, tags, matches, artwork, activity) is never in a backup. Vault settings, access and the person's own Vault state are kept, pinned by canonical id or fingerprint as above. After a restore the Vault shows empty until its folders are rescanned. No Vault title appears in a backup file.
- **D8. Same file format and handling as today's backups where they still fit** (one archive, manifest, no secrets, safe-read checks). The manifest says what kind of backup it is and what it leaves out.
- **D10. Export and backup are one thing (Shy, 2026-10-21).** "Export my data" produces the same kind of file as a backup, so there is one format, one matcher and one restore path. Export can be limited to one profile's personal state (to move a person to another Library). Community sharing stays deferred. (Superseded for the one-person export by D19.) *Removed by [library-access v3](library-access.md) D7: there is no "Export my data"; backup is the only export.*
- **D11. Delete and restore agree.** Personal state is kept while an item sits in the Recycle bin (Delete groups, Safer deleting) and the backup includes it, so a restored Library does not lose the progress of items deleted but not yet purged.
- **D12. Other specs' backup work builds on this one.** Scheduled backups, destinations, passphrase encryption (Developer tools WP25, WP26) and "Include keys" (Encrypted keys EK2) keep working unchanged; they wrap whatever the backup contains. Only the *contents* change here, so there is one archive builder, not two.
- **D9. Pre-release: no compatibility shims.** Old whole-data-store backups are not migrated (CLAUDE.md rule). Restoring one shows a plain message that the backup is from an older layout.
- **D13. The waiting period is set here (Shy, 2026-10-22).** This spec adds the one Library setting for how long state waits for a missing file (90 days by default). Safer deleting reuses it for Missing files rather than adding a second one.
- **D14. Your own typed corrections are kept; moves are not (Shy, 2026-10-22).** Fixes a person typed or picked are kept as well as their progress: field edits and locks made in Editing Mode, renamed chapters, corrected universe and character names, face names they gave, a photo's place and description, covers picked from a provider, and the on/off, featured and display choices on collections the Library built. They are stored against the title the same way as personal state, re-applied when the title returns, and still win over provider data. *Structural moves were left out here until Version 10; D21 now keeps them.*
- **D15. Backups are never encrypted (Shy, 2026-10-22; replaces the optional password recorded earlier the same day).** There is no backup password or passphrase anywhere, including copies sent to another folder, a network share, S3 or WebDAV: nothing in a backup is secret enough to justify the extra step, and it raises the barrier to using backups. The file holds what is needed to sign in on any computer, two-step sign-in included, and keeping it safe is the person's job (the Backup screen says so). The sealed-copy encryption built for backup destinations (Developer tools WP25) is removed. Provider and plugin keys stay out of backups; how Encrypted keys EK2 changes is asked separately.
- **D16. Keys travel only when asked, behind a 4-digit PIN (Shy, 2026-10-22).** A backup has an optional "Include keys" choice, off by default. Turning it on asks for a 4-digit PIN; provider and plugin keys are locked with it inside the backup, and nothing else is. Restoring asks for the PIN only if the backup holds keys: the right PIN puts the keys back, no PIN or a wrong one skips just the keys and everything else restores. The PIN is a convenience lock, not strong protection (Shy, 2026-10-22): each guess is made deliberately slow, and the switch says in one line that the PIN only stops casual snooping, so keep the backup safe; providers let keys be reset if a backup is lost. Built as Encrypted keys EK2 with this PIN in place of the backup passphrase.
- **D17. No warning on copies from a destination (Shy, 2026-10-22).** Restoring a backup found at another folder, network share, S3 or WebDAV works like any other restore, whether or not this Library recorded making it; only administrators can restore, and the usual safety checks apply.
- **D18. "File missing" in search is built here (Shy, 2026-10-22).** Because the Safer deleting Missing filter does not exist yet, this spec adds a small search result for a person's own items that are waiting for their file after a restore, with a plain "File missing" note and no link; never for adult-video titles. Safer deleting builds its Missing filter on top of it.
- **D19. Export and import a user, not a profile (Shy, 2026-10-22; replaces the one-profile export in D10).** "Export my data" makes a file that moves one user to another Library: their sign-in (email, password hash, two-step sign-in, outside sign-in links and passkeys, which only work at the same web address; email and password are the fallback), their account settings (household and whether they lead it, dismissed notices), every profile under the account (name, colour and icon, PIN, content limit, preferences, adult-area settings) and each profile's own state (progress, bookmarks, history, likes, My List, activity, and the playlists, collections and View galleries they built), re-attached to titles like a restore. Left out: server settings (a full backup carries them), other users, the catalogue, media and artwork files, typed catalogue corrections, paired devices and active sign-ins. Access rights are not carried (administrator rights, library choices, Read/Watch/Listen/View access): the receiving administrator chooses them on import, and until then the user can sign in but sees nothing. If the receiving Library already has someone with that email, the import is refused with a plain message; nothing is merged. *Removed by [library-access v3](library-access.md) D7: no user file, no "Export my data", no "Import a user".*
- **D20. What a user file carries in practice (Shy, 2026-10-22, with the build and security review).** When an administrator exports someone else, the two-step secret is left out: the person signs in with their email and password (or a passkey) and sets two-step up again, and the import preview says so; a person exporting themselves keeps it. Settled while building, as the most careful option: export and import of other people are for an administrator at the Dashboard only (paired apps cannot); the adult area is switched off and an administrator profile role becomes a standard one on import; collections arrive private and not featured; picture and artwork file locations in the file are cleared (restores refuse them), so a doctored file cannot point at files on the server; the preview names the household being joined and shows each profile's role and content limit, so a changed file can be spotted and fixed in Profile access; View galleries stay behind (each is tied to folders on the old Library), and items still waiting for their files on the old Library do not move. Deleting a user keeps their profiles, so the same file cannot be imported back until those are removed. Shy (2026-10-22): the import file stays held in plain form on disk for at most an hour while it is checked (administrator-only, like a backup; the security scanner's alert on it was traced to a test string). Deleting a person should also delete their profiles; that change is planned separately. *Removed by [library-access v3](library-access.md) D7 together with D19.*
- **D21. Structural fixes are kept (Shy, 2026-12-03).** A backup holds a small "kept fixes" list: for each fixed file its fingerprint and the fix: a locked or rejected match (the target and the rejected IDs), a locked series placement (the Series), the episodes a file covers (show and numbers), or an edition moved to another title (target named by canonical ID). Each fix is about 150 bytes, so even thousands stay well under the 10 MB cloud-backup cap.
- **D22. Fixes are pinned to the exact file (Shy, 2026-12-03).** The key is the file fingerprint (SHA-256, as for D4); the target is named by canonical ID (Wikidata ID first, then other IDs), never by catalogue row id. A file that changed (different fingerprint) is not forced into an old fix: it is guessed fresh and counted in the restore summary.
- **D23. A kept fix wins and is applied before the guess (Shy, 2026-12-03).** It goes in at identification, so nothing is guessed and then corrected, and a quiet log entry records it. When the fix's title no longer exists, the fix is not applied and the file goes to Needs Review with one plain line.
- **D24. The scan after a restore is automatic (Shy, 2026-12-03).** The Engine scans every configured, un-paused folder on each start. Restore guarantees the import finishes before the first scan identifies anything, and the summary says the Library is rebuilding from its folders. A folder paused for its first check stays paused.
- **D25. Folders are re-pointed at restore (Shy, 2026-12-03).** Restore checks each library folder path. Each missing one shows "This folder was D:\Movies. Where is it now?" with a folder picker; picking re-points the whole library (folder paths only). Fixes and state follow because they are keyed by fingerprint, not path. The waiting clock (D13) does not run while a folder is offline.
- **D26. Known differences are told plainly (Shy, 2026-12-03).** What a rescan cannot give back, such as covers a person uploaded themselves (D14 keeps only provider-picked covers) and possibly "recently added" order, is named in one line of the restore summary. Measured in Tuvima Cloud backup CB-WP6.
- **D27. A show or album fix is kept by the files under it (Shy, 2026-12-03).** A parent title has no file of its own, so it cannot use a file fingerprint. The backup stores, for each fixed show or album, the lock (target named by canonical ID, plus any rejected IDs) and the fingerprints of a few of its episodes or tracks (at most five, spread across the first, middle and last). When any one of those files is identified after a restore, the parent's fix is applied to the show or album that file belongs to, before the Engine guesses it. *Why:* it reuses the exact-file recognition D22 already trusts, instead of guessing from a name.
- **D28. Only match locks and rejected matches are kept at show and album level (Shy, 2026-12-03).** Placement does not apply (Series are read-only) and cover choices are already covered by D14.
- **D29. Same rules as D23 (Shy, 2026-12-03).** The fix wins over the guess, a quiet log entry records it, and if the named show or album no longer exists the files go to Needs Review with one plain line. A show or album fix that never sees one of its files return is carried on in later backups, as file fixes already are.
- **D30. Fixes for files already in the Library are applied at the end of the restore (Shy, 2026-12-03).** Once the import commits, every stored fix whose file fingerprint is already in the Library is queued to be applied. Nothing is re-fingerprinted. It uses the same path as D23, so a target the Library has not built yet waits and is retried, and a vanished target goes to Needs Review.
- **D31. Your current choice beats an older backup (Shy, 2026-12-03).** When a file already has its own locked choice in the Library that differs from the backup's, the Library keeps the current one, leaves the fix unapplied and says so in the summary. A file with no locked choice takes the backup's fix.
- **D32. Changes are gentle on the Engine (Shy, 2026-12-03).** Applying a fix to an already-identified file can change its match, which means it is hydrated again. Those jobs go through the normal identity queue with no special priority, so a restore onto a large Library does not freeze the Dashboard; the summary says "N fixes are being applied in the background".

## 4. UI behaviour

| Situation | What the person sees |
|---|---|
| Backup screen | A plain note under the button: "Backups hold your settings and your own progress, bookmarks and favourites. They do not include your media files or folders. Back those up with your computer's own backup tool." |
| Backup screen, keeping it safe | One plain line: "Anyone with this file can see your settings and sign in as you. Keep it somewhere safe." No password option. |
| Backup screen, items matched by file only | A warning bubble with one short line: "38 items are matched by exact file only and may lose progress if the file changes." Hidden when the count is zero. |
| Creating a backup | A short progress state, then the file name and size. |
| Restore, first look | A summary of what the backup holds: profiles, libraries (settings only), number of bookmarks and positions waiting for titles. |
| After restore + rescan | One summary line: "X items got their progress and bookmarks back. Y are waiting for their files; they'll return if the files do, and are cleared after 90 days." No per-item list. |
| Waiting items | They attach automatically when a matching title or file appears, are findable through search's Missing filter, and are purged after the retention period. |
| Error (older layout, damaged file) | One sentence saying what is wrong and what to do. |
| Vault | Nothing about Vault titles anywhere. Vault progress only shows inside NSFW mode. |

**Version 11 wording (D27 to D32):** the Backup screen's "Includes N fixes you made" counts show and album fixes too; the restore summary adds "N more are being applied in the background" and "N files kept the choice you made since the backup"; nothing else changes on any device.

**Version 11 data:** the kept-fixes list gains a parent-fix entry (target, rejected IDs, up to five child fingerprints); old backups restore as before; the table-classification test covers the new source; where a show or album's lock is stored today is to be confirmed by the first packet.

## 5. Data / model changes

- A "waiting personal state" holding area keyed by canonical recognition data (IDs, running time, edition) and optionally a file fingerprint, scoped to the profile.
- Backup export reads personal state and writes it keyed by recognition data instead of copying the whole data store.
- Restore loads configuration, then fills the waiting area. A matcher runs after each ingestion and re-attaches waiting state.
- Pre-release: old backups are not converted; a reset is acceptable.

## 6. Work packets

### WP1 — Define what is kept
- **What it does:** Inventory every table and setting; classify each as configuration, personal state or catalogue. First-pass classification from the current data structure, for Claude Code to confirm: *Configuration and access* (accounts, passkeys, profiles, households, grants, view policies and preferences, provider config without secrets, notification settings, document types, fields and rules, saved collections the person built); *Personal state* (reader bookmarks, highlights and statistics, audiobook bookmarks and listening history, music play stats, consumption history, profile reactions and saved items, taste overrides, personal activity, playback positions); *Catalogue, rebuilt by a rescan* (works, editions, media assets, canonical values, claims, artwork, fingerprints, subtitles, caches, ingestion and job tables, local items and files). Tables that mix kinds are split by column. write the list into the engineering docs and the manifest schema.
- **Files likely touched:** `Api/Services/DatabaseBackupService.cs`, docs, a new classification test that fails when a new table is not classified (to be confirmed by Claude Code)
- **Depends on:** none
- **Size:** Standard
- **Done when:** a test fails if any table is unclassified; the doc lists each group.

### WP2 — Canonical-keyed personal state export
- **What it does:** Export configuration and personal state keyed by recognition data; no catalogue; no Vault catalogue.
- **Depends on:** WP1
- **Size:** Complex
- **Done when:** a backup contains no titles other than the recognition data the person's own state needs; a raw-bytes search finds no Vault title or file name.

### WP2b — Keep your own corrections (D14)
- **What it does:** Adds a person's corrections on catalogue rows to the export, keyed by recognition data like personal state: user-locked and user-entered values from Editing Mode, chapter title overrides, universe and character name overrides, confirmed face names, a photo's place and description, covers picked from a provider, and the switches and display choices on collections the Library built (no structural moves, D14). Sign-in data needed on another computer (two-step) is exported in a form any computer can read (D15).
- **Depends on:** WP2
- **Size:** Complex
- **Done when:** an export of a library with a locked title, a renamed chapter and a hidden built collection holds those choices against the title's recognition data and nothing else from the catalogue; the two-step data in the export reads without this computer's key.

### WP3 — Restore and re-attach
- **What it does:** Restore configuration, fill the waiting area, re-attach after each ingestion using the shared matcher; report matched, waiting and unmatched counts. Re-applies kept corrections (D14). Adds the waiting-period setting (D13). Wires the export into backups and restore, and removes backup encryption and the passphrase from backups and destinations (D15): every copy, local or sent elsewhere, is the same plain backup.
- **Depends on:** WP2, WP2b, bookmark packs matcher (built)
- **Size:** Complex
- **Done when:** a test restores onto an empty library, adds a same-title file with a different hash and sees bookmarks and position return; a file with no canonical data and a different hash does not match; counts are reported.

### WP4 — Backup and restore screens, docs
- **What it does:** The screens in section 4, plain wording, docs and presentation rules updated.
- **Depends on:** WP3
- **Size:** Standard
- **Done when:** phone and desktop widths checked; copy matches section 4.

### WP5 — "File missing" in search (D18)
- **What it does:** Global search also lists the searching profile's own items that wait for their file after a restore: the title, its year and a plain "File missing" note, with no link and no play. Never adult-video titles; never other people's items.
- **Depends on:** WP3
- **Size:** Standard
- **Done when:** after a restore, searching a title whose file has not come back shows it once with "File missing"; once the file returns and the state re-attaches, the note is gone and the normal result shows; a withheld title never appears.

### WP6 — Export and import a user (D19) *(Removed by [library-access v3](library-access.md) LA5.)*
- **What it does:** A person exports themselves (and an administrator any user) as one file holding the sign-in, account settings, profiles and their own state; an administrator imports that file into another Library as a new user, chooses their access, and their state re-attaches to titles as they are found.
- **Depends on:** WP3
- **Size:** Complex
- **Done when:** a user exported from one Library and imported into another signs in with the same email and password (and two-step), sees no libraries until access is given, then finds their profiles, progress and bookmarks on matching titles; an import whose email is already used is refused with one sentence and changes nothing; the file holds nothing from other users or the server settings.

### WP7 — Kept fixes in the backup (D21, D22)
- **What it does:** Exports and imports the kept-fixes list; the table-classification test covers every fix source (match lock and rejected IDs, series placement lock, episode coverage, moved editions).
- **Depends on:** WP2b
- **Size:** Complex
- **Done when:** a library with one of each fix exports them, with no other catalogue rows and no Vault title in the raw bytes; 1,000 fixes add under 300 KB.

### WP8 — Apply fixes at identification (D22, D23)
- **What it does:** Looks up a file's fingerprint in the kept list before the match step; skips changed files; drops to Needs Review when the target no longer exists; logs each application.
- **Depends on:** WP7
- **Size:** Complex (reviewer sign-off: identity pipeline)
- **Done when:** tests that restore onto an empty library show a locked match returning to the same title even when the first guess would differ; a rejected match is not offered again; a locked placement, episode coverage and moved edition return; a changed file is guessed fresh and counted; a vanished target goes to Needs Review.

### WP9 — Import before scan (D24)
- **What it does:** Guarantees the import ends before the first scan identifies anything and adds the "rebuilding from your folders" line to the summary.
- **Depends on:** WP3
- **Size:** Standard
- **Done when:** a test cannot see a scan start before the import ends; the scan starts with no button press.

### WP10 — Folder re-point step (D25)
- **What it does:** Checks each folder path during restore, offers a picker per missing folder, rewrites the library's folder prefix, and pauses the waiting clock while a folder is offline.
- **Depends on:** WP3
- **Size:** Standard
- **Done when:** restoring where a path is missing shows the step on phone and desktop; after picking, files scan and fixes apply with no duplicates.

### WP11 — Summary, screens and docs (D26)
- **What it does:** Backup line ("Includes N fixes you made"), the restore summary (fixes re-applied, fixes that could not be, known differences), the `tuvima-docs` backup page (the drift test reads it), and the cloud-backup spec's section 8.
- **Depends on:** WP7, WP8
- **Size:** Standard
- **Done when:** copy matches D26 and the summary lines; docs updated in the same change.

### WP12 — Export and import show and album fixes (D27, D28)
- **What it does:** Reads locked or rejected matches on parent titles, names them by canonical ID with up to five child fingerprints, writes them into the kept-fixes list, and stores them on restore. Counts them in "Includes N fixes".
- **Files likely touched:** `src/MediaEngine.Storage/Backup/` (`KeptFix*`, `BackupExport`, `BackupRestoreRepository`, `BackupTableClassification`), contracts for the list shape; to be confirmed.
- **Depends on:** none (builds on built WP7)
- **Size:** Complex
- **Done when:** a library with one locked show and one rejected album exports them with no other catalogue rows; 1,000 such fixes add under 500 KB; the classification test passes; an old backup with no parent fixes imports unchanged.

### WP13 — Apply show and album fixes at identification (D27, D29)
- **What it does:** When a file is identified, looks up parent fixes by that file's fingerprint and applies the lock to the file's show or album before the guess. Only the first file to arrive applies it; later ones find it done.
- **Files likely touched:** `KeptFixApplier`, `KeptFixRetryService`, the identity stage that calls the applier; to be confirmed.
- **Depends on:** WP12
- **Size:** Complex (reviewer sign-off: identity pipeline)
- **Done when:** a restore onto an empty library brings back a locked show and a rejected album even when the first guess would differ; two episodes arriving together apply it once; a show that no longer exists sends its files to Needs Review with one line.

### WP14 — Apply fixes to files already in the Library (D30, D31, D32)
- **What it does:** At the end of restore, queues every stored fix (file and parent) whose fingerprint is already present, through the existing apply-and-retry path; skips and counts files that hold a different locked choice.
- **Files likely touched:** `BackupRestoreRepository`, `KeptFixRepository` (it already lists deferred fixes for present files, so marking them waiting may be all that is needed), restore summary contract; to be confirmed.
- **Depends on:** none (can run beside WP12), but the summary line waits on WP15
- **Size:** Standard
- **Done when:** restoring onto a Library that already holds a fixed file applies the fix without a rescan; a file with a different current lock is left alone and counted; applying 500 fixes does not block the Dashboard.

### WP15 — Summary wording and docs
- **What it does:** The summary lines in section 4, the `tuvima-docs` backup page (the drift test reads it) and the cloud-backup spec's restore section, in the same change.
- **Depends on:** WP12, WP13, WP14
- **Size:** Standard
- **Done when:** copy matches section 4; docs updated in the same change; drift test passes.

## 7. Local checks

- **L1.** Back up a small test library with bookmarks and positions, delete it, restore, re-add the files with one re-encoded: progress returns for the re-encoded file when it has canonical IDs, and is reported as unmatched when it has none.
- **L2.** A Vault test folder: after restore the Vault is empty until rescanned, then Vault progress returns.
- **L3.** Restore a backup with no password on a second Windows account or computer: signing in with two-step works; corrections (a locked title, a renamed chapter) come back after a rescan.
- **L4.** A copy sent to another folder or a network share is a plain backup: it restores without any passphrase, and the Backup screen shows no password option.
- **L5.** The waiting period choice and the file-only warning on the Backup screen (WP4).
- **L6.** Move a person between two small test Libraries (WP6): export yourself and, as an administrator, another person; import both on the second Library; they sign in with the same password, see nothing until access is given, then find their progress on matching titles; the person exported by an administrator is told to set up two-step again; a second import of the same email is refused. *(Removed by [library-access v3](library-access.md) LA5; replaced by library-access L6: no export or import for people, and a full restore rebuilds every household.)*
- **L7.** Lock a wrong match, reject another, lock a series placement, split an episode file and move an edition. Back up, wipe, restore on a fresh install pointed at the same small test library: all five fixes come back unchanged.
- **L8.** Restore on a second computer or a different drive letter: the folder step shows, then everything attaches.
- **L9.** Re-encode one fixed file before the rescan: it is guessed fresh and counted in the summary.
- **L10.** Lock a show's match and reject another album's. Back up, wipe, restore on a fresh install pointed at the same small test library: both come back, and no episode or track shows the wrong parent.
- **L11.** Restore a backup onto a Library that already holds a file you fixed after the backup was taken: that file keeps your newer choice and the summary says so; a different fixed file with no newer choice takes the backup's fix.
- **L12.** Restore onto a Library holding a few hundred fixed files: the Dashboard stays usable and the "being applied in the background" line clears when done.

## 8. Risks and open questions

- **Coordination:** WP25 (Developer tools) and EK2 (Encrypted keys) both edit the backup builder. Build WP1 and WP2 here first, or agree one owner; do not let three threads change `DatabaseBackupService.cs` at once. This work is post-launch unless Shy says otherwise.
- **Risks:** a canonical id that changes upstream could orphan state (mitigate with the fingerprint fallback and the waiting list); personal state for titles with no canonical data is lost on a changed file (D4 accepts this and says so).
- **Q1 (answered by Shy 2026-10-21: no).** Backups stay small and light: configuration and personal state only; anything a rescan or the 30-day refresh can rebuild is rebuilt. Original question: ** Should the person be able to keep a backup of the catalogue too (an "include everything" switch for faster restores)? Recommendation: no for launch; a rescan is fast enough and it keeps the rule simple.
- **Q2 (answered: yes, but no per-item list on restore; see D5/D5a).** Keep a name and year in the backup for waiting items so the unmatched list is readable? Recommendation: yes, only for titles the person has personal state on.
- **Q3 (answered: no passphrase at all, D15, Shy 2026-10-22).** Should an optional passphrase be added later for the personal-state part? Recommendation: not now; there are no secrets in it.
- **Q4 (answered: yes).** Shy also wants Export to be the basis for a future cross-Library sync keyed to a Tuvima ID (watch to 40% on one server, continue on another). Not built here; the export format must carry the recognition data and a per-profile scope so it can be. Should Export (D10) also allow a single profile's state only? Recommendation: yes, it is the same code and covers moving a person to another Library.
- **Q5 (answered: yes, Shy 2026-10-21).** Shown as a standard warning bubble on the Backup screen (the app's existing warning style), one short line, no lists. Original question:  Document libraries with no canonical IDs (scans, personal files) match by file hash only (D4). Should the backup warn at creation time how many items are "hash only" so people know what a re-encode would lose? Recommendation: yes, one line on the Backup screen.
- **Version 10 risks:** a kept fix can hide a better later guess (the person can unlock it in the editor); very large files may be fingerprinted from a sample, so the fingerprint is exactly as exact as every other file match in the Library; a Wikidata ID merged upstream redirects, a deleted one goes to Needs Review. Build alongside or after Tuvima Cloud backup CB-WP1: both change the backup archive format, so agree one owner of that file.

## Plain English summary

Backups will keep your settings and your own progress, bookmarks and favourites, never your media files. Your progress is remembered against the title itself, so if you re-add a movie later, even as a different file, the bookmarks come back. If the app cannot be sure which title something belonged to, it tells you instead of guessing. The Vault follows the same rules and never puts its titles in a backup.

Version 10 adds your own fixes: a locked match, a series placement, which episodes a file covers and a moved edition now travel in the backup, tied to the exact file, and win over the Library's guesses after a restore. The rescan starts on its own, and on a new computer the Library asks where each missing folder is now.

Version 11 closes two gaps: a fix you made to a whole show or album now travels in the backup too, and when you restore onto a Library that already holds some of your files, your fixes are applied to them (a newer choice you made since the backup wins).
