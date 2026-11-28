# Spec: NFO IDs as match evidence

> **Status:** Built · **Version:** 1 · **Last updated:** 2026-11-28 · **Related docs:** [Product overview](../../product/overview.md) · [Videos](../videos.md) (D5, NFO in the plain Videos kind)

## 1. Goal

People arriving from Kodi, Jellyfin, Emby or Plex often have small NFO files beside their films and shows that name the exact title on TMDB, TheTVDB or IMDb. Library reads those IDs so such libraries match exactly on the first scan, with less guessing and fewer items in Needs Review.

**Background.** An NFO file is a small text file next to a film (`movie.nfo` or `<film file name>.nfo`), a show (`tvshow.nfo`) or an episode (`<episode file name>.nfo`). Today Library reads IDs written in folder and file names (`{tmdb-603}`, `[tvdbid-81189]` and similar) but, for Movies and TV, ignores the IDs inside NFO files. Plex stops fetching TheTVDB data on 3 December 2026, so people who care about TheTVDB's episode orders are looking for a new home; Library's TV matching is TheTVDB only, which is what they want.

## 2. Scope

**In scope**
- Movies and TV libraries read the IDs in NFO files as match evidence. Always on, no setting.

**Out of scope**
- Writing NFO files (separate spec, "Write NFO files", drafted with a mockup; Shy chose reading first on 2026-11-28).
- Using an NFO file's title, description, cast or pictures as what Library shows. Display details keep coming from the chosen sources (Shy, 2026-11-28: IDs only).
- Music, books, audiobooks and comics.
- The plain Videos kind, which already reads NFO text (`videos.md` D5) and stays as it is.
- Changing which source TV uses. TV stays TheTVDB only (Shy, 2026-11-03).
- Showing NFO files as items. They stay hidden supporting files.

## 3. Decisions made

- **D1. IDs only.** From an NFO file Library takes the TMDB, TheTVDB and IMDb IDs, and for an episode its season and episode number. Nothing else is used. Reason: one consistent source for what is shown; the ID alone removes the guessing. (Reliability)
- **D2. Which files are read.** For a film: `<film file name>.nfo`, else `movie.nfo` in the film's own folder (only when that folder holds one film). For a show: `tvshow.nfo` in the show folder, applying to every episode under it. For an episode: `<episode file name>.nfo`.
- **D3. Both common shapes are understood.** The usual structured form (ID entries marked tmdb, tvdb or imdb) and the older form that is just a web address of the title's TMDB, TheTVDB or IMDb page. Library reads the ID out of the address and never opens the address. (Privacy)
- **D4. Same strength as an ID in a folder name.** An NFO ID is treated exactly like `{tmdb-603}` in a folder name: top match evidence that lets Library skip the search. Order when several exist: details inside the media file first, then the folder or file name, then the NFO file. (Reliability)
- **D5. Disagreement is never settled silently.** If the NFO ID and a folder-name or in-file ID point to different titles, neither is trusted as exact: Library runs its normal search and, if still unsure, the item goes to Needs Review. (Reliability)
- **D6. TV with only a TMDB or IMDb ID.** TheTVDB stays the source. Library asks TheTVDB for the show carrying that IMDb or TMDB ID; if TheTVDB has no such link, the normal name search runs. TMDB is not used as a fallback. (Consistency with the 3 Nov decision)
- **D7. Episode numbers from an episode NFO** are used only when the file name does not give a season and episode.
- **D8. Safe reading.** Files over a size cap, unreadable files and files that are not NFO metadata (many old NFO files are plain release notes) are skipped with a log line and never stop ingestion. (Reliability, security)
- **D9. Changing an NFO later** does not rematch a title that is already matched. Matches change only in the editor's Match tab. (Reliability)

## 4. UI behaviour

No new screens.

| Situation | What the person sees |
|---|---|
| Normal | A library with NFO IDs shows its films and shows matched after the first scan, with fewer items in Needs Review |
| NFO ID disagrees with a folder-name or in-file ID | The item is matched by normal search, or sits in Needs Review like any unsure item |
| NFO unreadable or not metadata | Nothing; the item is matched the usual way |
| Editor, Match tab | The NFO file is listed among the local evidence for the title |

## 5. Data / model changes

None beyond the IDs Library already keeps for a title. Existing libraries pick up NFO IDs only for titles that are not yet matched (D9). No reset needed.

## 6. Work packets

### WP1 — NFO ID reader
- **What it does:** A pure reader that, given a media file path and its kind, finds the NFO files of D2 and returns the IDs and episode numbers of D1 and D3, with the safety rules of D8 (same XML settings and size cap as `VideoSidecarReader`).
- **Files likely touched:** `src/MediaEngine.Ingestion/Detection/NfoHintReader.cs` (new), `tests/MediaEngine.Ingestion.Tests/`
- **Depends on:** none
- **Size:** Standard
- **Done when:** tests cover structured IDs, address-only files, `movie.nfo` in a shared folder (ignored), release-note NFOs (ignored) and oversized files (ignored).

### WP2 — Feed NFO IDs into matching
- **What it does:** In the scan step that already adds folder-name IDs (`OrganizationHintParser` use in `IngestionEngine.ProcessingStage.cs`), add NFO IDs in the D4 order and apply D5 and D7. The editor's local-evidence list shows the NFO as a source.
- **Files likely touched:** `src/MediaEngine.Ingestion/IngestionEngine.ProcessingStage.cs`, `src/MediaEngine.Api/Services/Matching/EditorMatchLocalEvidenceReader.cs`, tests
- **Depends on:** WP1
- **Size:** Standard
- **Done when:** an ingestion test with a film named ambiguously plus an NFO TMDB ID matches that exact film with no search request; a conflicting pair falls back to search.

### WP3 — TheTVDB lookup by IMDb or TMDB ID
- **What it does:** Adds a TheTVDB "find by other ID" request for shows (D6), used when the only IDs known are IMDb or TMDB. Whether TheTVDB's service offers this for both ID kinds is to be confirmed first; if only IMDb is supported, TMDB-only shows use the name search.
- **Files likely touched:** `config/providers/tvdb.json`, `src/MediaEngine.Providers/` TheTVDB adapter, tests
- **Depends on:** none
- **Size:** Standard
- **Done when:** a recorded-answer test resolves a show from an IMDb ID to its TheTVDB entry.

### WP4 — Docs
- **What it does:** Public guide "Coming from Plex, Jellyfin, Emby or Kodi" covering folder-name IDs and NFO files, plus the media types reference page.
- **Files likely touched:** tuvima-docs `content/products/library/guides/`, `reference/media-types.md`, `manifest.json`
- **Depends on:** WP2
- **Size:** Mechanical
- **Done when:** the docs site check passes.

## 7. Local checks

- **L1.** Add a small Movies folder with three films whose folder names are deliberately vague, each with an NFO naming its TMDB ID. Pass: all three match the right film straight away. Fail: any lands in Needs Review or on the wrong film.
- **L2.** Add a TV folder with `tvshow.nfo` naming a TheTVDB ID for a show with an unusual season layout. Pass: episodes land in TheTVDB's seasons.
- **L3.** Give one film an NFO ID that disagrees with the ID in its folder name. Pass: it is matched by normal search or waits in Needs Review; it is never matched silently to either ID.

## 8. Risks and open questions

- **Risks:**
  - A wrong ID in someone's NFO makes a confident wrong match. D5 catches disagreements; a lone wrong ID is fixed in the editor's Match tab, the same as a wrong folder-name ID today.
  - TheTVDB may not offer lookup by TMDB ID. WP3 confirms first; if it does not, shows with only a TMDB ID use the name search (D6).
- **Open questions:** none.
