# Spec: Write NFO files

> **Status:** Built · **Version:** 1 · **Last updated:** 2026-11-28 · **Related docs:** [Product overview](../../product/overview.md) · [NFO IDs as match evidence](nfo-ids-as-match-evidence.md) (reading, Locked) · mockups `../design/mockups/write-nfo-files.html`

## 1. Goal

Someone who wants their library to stay usable in Kodi, Jellyfin or Emby can ask Library to write a small NFO file beside each matched film, show and episode. It is an option, off by default.

## 2. Scope

**In scope**
- One new switch, "Write NFO files", on the File handling tab of Movies and TV libraries.
- Writing and updating Library's own NFO files in folders Library may change.

**Out of scope**
- Reading NFO files (spec "NFO IDs as match evidence", already Locked).
- Music, books, audiobooks, comics, the plain Videos kind, photos and documents.
- Pictures beside files (posters, fanart) and any personal data.
- Removing NFO files when the switch is turned off.

## 3. Decisions made

- **D1. Off by default, chosen per library** (Shy, 2026-11-28). Reason: fewer controls and no surprise files in people's folders. (Privacy, ease of use)
- **D2. Only in folders Library may change.** Never in a Read-only folder, the same rule as renaming and writing metadata. (Reliability)
- **D3. What is written.** One file per film and per episode, named after the media file with the ending `.nfo`, and `tvshow.nfo` in each show folder. Each holds: title, year, description, season and episode numbers, and the TMDB, TheTVDB and IMDb IDs, in the layout Kodi, Jellyfin and Emby read. No pictures, no cast, no watch state, ratings, profiles or bookmarks. (Privacy)
- **D4. Another app's NFO is left alone** (Shy, 2026-11-28). Library writes only where no NFO exists, and updates only files it wrote itself, which carry a marker line. (Reliability: prevent, don't patch)
- **D5. Written after a match is saved**, by the existing background file-writing pass, so it never slows the scan. Only matched titles get a file.
- **D6. Turning the switch off** stops new writes and updates. Existing files stay.
- **D7. Saved with Save changes**, like every other choice on the File handling tab. Turning it on for a library that already has titles writes their files on the next regular pass.
- **D8. A library with no folder Library may change** shows the row but it cannot be switched, with the reason in its own line, the same way "Rename or move files automatically" behaves today.

## 4. UI behaviour

Mockups: `design/mockups/write-nfo-files.html` (four screens).

| Situation | What the person sees |
|---|---|
| Normal, off (default) | File handling tab, File changes card: a third row "Write NFO files", off. Help line: "A small text file beside each film or episode, so Kodi, Jellyfin and Emby recognize it, in folders Library may change." |
| Switched on | The note under the rows reads "Writing metadata and NFO files waits for a regular pass over your files. An NFO file that is already there is left alone." The Example line shows what is written |
| No folder Library may change | The row cannot be switched; its line reads "Library writes NFO files only in folders it may change." |
| Books, music and other libraries | No row |
| Phone | The row is shown but cannot be changed, like the rest of the tab |
| Error (cannot write a file) | Reported through the existing file-writing status for the library; the title itself is unaffected |

## 5. Data / model changes

One new on/off setting per library, and a marker inside each NFO file Library writes so it can tell its own files from other apps'. No reset needed.

## 6. Work packets

### WP1 — Setting and wire
- **What it does:** Adds "write NFO files" to a library's file-handling policy, Engine and Dashboard, off by default; refreshes the wire snapshot.
- **Files likely touched:** `src/MediaEngine.Domain/` library organization policy, `src/MediaEngine.Contracts/Settings/`, `config/libraries.json` defaults, Contracts tests and fixtures
- **Depends on:** none
- **Size:** Standard
- **Done when:** the setting round-trips through save and load and the wire snapshot test passes.

### WP2 — NFO writer
- **What it does:** Writes and updates NFO files per D2 to D6 from the file-writing pass. Uses the NFO reader from "NFO IDs as match evidence" to recognize Library's own marker.
- **Files likely touched:** `src/MediaEngine.Api/Services/FileWrites/`, a new writer in `src/MediaEngine.Ingestion/`, tests
- **Depends on:** WP1, and "NFO IDs as match evidence" WP1
- **Size:** Complex
- **Done when:** tests show a file is written only in a folder Library may change, never over a foreign NFO, updated when it is Library's own, and that what Library writes is read back by its own reader with the same IDs.

### WP3 — The switch
- **What it does:** Adds the row, note and Example wording of section 4 to the File handling tab for Movies and TV libraries.
- **Files likely touched:** `src/MediaEngine.Web/Components/Settings/Libraries/LibraryFileHandlingTab.razor`, `LibraryFileHandlingChoices.cs`, `Resources/SharedStrings.resx`, bUnit tests
- **Depends on:** WP1
- **Size:** Standard
- **Done when:** component tests cover off, on, cannot-switch and phone, and the row matches the mockup at 1024, 1280, 1440 and phone width.

### WP4 — Docs
- **What it does:** Adds writing to the "Coming from Plex, Jellyfin, Emby or Kodi" guide and the configuration reference.
- **Files likely touched:** tuvima-docs `content/products/library/guides/`, `reference/configuration.md`
- **Depends on:** WP2, WP3
- **Size:** Mechanical
- **Done when:** the docs site check passes.

## 7. Local checks

- **L1.** Turn on "Write NFO files" for a Movies library in a folder Library may change and wait for the pass. Pass: one NFO per matched film; a film that already had another app's NFO keeps that file untouched.
- **L2.** Same for a TV library. Pass: `tvshow.nfo` in the show folder and one NFO per episode.
- **L3.** Point Jellyfin or Kodi (if available) at the folder. Pass: titles are recognized from the NFO files.
- **L4.** A library with only Read-only folders. Pass: the row cannot be switched and says why.
- **L5.** Look of the row against the mockup at 1024, 1280, 1440 and phone width.

## 8. Risks and open questions

- **Risks:**
  - Other apps reading Library's NFO may show Library's description instead of their own. That is the purpose of the option, and it is off by default.
  - Extra files in a folder could confuse another tool. Files follow the widely used naming, and Library already hides NFO files in its own views.
- **Open questions:** none. Q1 (is the mockup right?) was answered by Shy on 2026-11-28: yes, lock it and build it.
