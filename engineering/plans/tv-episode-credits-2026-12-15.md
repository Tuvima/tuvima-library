# TV episode credits and director coverage

Proposed implementation · 15 December 2026 · [Interactive TV preview](http://127.0.0.1:5120/#overview/desktop)

## Product walkthrough

1. **Open a show.** The Episodes tab opens with the season selector and the owned episode list. Below the desktop rail, the overview and facts sit on the left. The main cast and principal show crew sit on the right. Nobody gets billed as the director of the entire series simply because they directed one episode. Genres sit quietly below the facts. See packages B and C.
2. **Choose an episode.** The title, artwork, synopsis and watch action follow the selection. The list stays in place. Only the director portion of the credit panel changes. The same people, photographs, roles and order remain in the main cast and crew. Show all co-directors. If the next episode has no known director, remove the previous director. Returning to the show removes episode assignments. See A through C.
3. **Explore Credits.** Credits first opens with all known show credits. Each director card shows a portrait, name and seasons. Open Filters to find a name or character, choose roles or directors, and expand a director to see their episodes. Use the episode selector to narrow the credits without changing the watch target. Selecting an episode link inside the expanded list explicitly opens that episode. See B and C.
4. **Browse on a phone.** Episodes stays focused on the list. The three-dot sheet holds the synopsis, facts, genres, website and any verified episode director. Credits has the same season coverage and episode links as desktop. See C.
5. **Find supporting materials.** On desktop, Extras immediately follows the episode rail, before the overview and credits. A season guide follows the season selection while a series guide stays available. In a video collection, homework follows the lesson and the course workbook stays put. Only watchable videos get landscape thumbnails. Other files use square icons. See D.
6. **Narrow a list.** The tabs stay on the left. The active tab's selector and Filters stay on the right of the same line. Episodes offers a season, Credits offers an episode, and books may offer Main series or Supplementary. Changing tabs restores each tab's own choices. Open Filters to reveal more controls. Picking Book and Audiobook shows either format. Adding In progress narrows both formats to unfinished works already started. Clear resets temporary filters. See E.
7. **Choose from a long list.** Open Creator, find a name, select it, then search for a second name. Both selections stay checked. Selected shows just those names for review. Done closes the picker and leaves the count on Creator. The same choices open in a bottom sheet on phones. See E.

The preview uses illustrative episode assignments. The release must use verified credits for accessible library episodes. This work leaves playback history, editorial overrides, series order and other media types unchanged. It does not import missing episodes or infer who directed them.

## Implementation

### A. Collect and refresh credits for matched episodes (2)

- Connect the existing `TmdbRetailClient.FetchEpisodeCreditsAsync` and `ITvEpisodeCreditRepository.ReplaceAsync` to background enrichment after resolving the show, episode work and provider episode identity. Use provider numbering, including season zero, and verify the returned episode ID against the matched ID. Skip ambiguous numbering or mismatches. Never match by title alone.
- Respect enabled providers, configured locale, credentials, cancellation and existing rate limits. Prefer complete episode credits already returned by enrichment. Fetch missing credits once per provider episode and locale, including a bounded repair pass for previously matched titles. Do no provider work on page navigation.
- Persist each returned cast and crew credit, provider person and credit IDs, job, character and billing order in the existing `TvEpisodeCredits` record. Keep guest credits episode-scoped. Deduplicate repeat ingestion and shared files by episode identity. Store multiple directors separately.
- Preserve valid same-identity data on timeouts, rate limits, unavailable responses and malformed payloads. Distinguish a successful empty response from an unsuccessful lookup. On rematch, invalidate stale assignments and reject late writes for the previous match. Record refresh status and retry transient failures through the existing provider queue.

### B. Keep show credits and episode coverage separate (1–3)

- In `DetailCompositionOrchestrator.Collections.cs` and `DetailCompositionOrchestrator.TvCredits.cs`, retain the canonical show roster and show edits independently of episode completeness. Use the same primary roster for show and episode details. Append only the selected episode's explicit Director jobs. Exclude assistants and other directing roles from this slot.
- Extend the credit contract beyond the current list of seasons. Return grouped episode references containing show ID, work ID, season number, episode number, title and authorized detail destination. Group by stable person identity and job. Deduplicate by work, sort numerically and keep gaps. Keep each co-director's links. Distinguish show-only credits from verified episode assignments.
- Scope coverage to normal, non-orphaned, profile-accessible library works through the same authorization checks as the episode list. Resolve portraits in batches. Preserve the show-wide union of credits even when only one episode has been enriched. Never copy a show roster into an episode's verified credits.

### C. Render and navigate (1–4)

- Keep the shared hero, desktop horizontal episode rail, inline synopsis expansion and two-column overview. Use the shared person cards. Update a dedicated director row by episode ID, preserving the principal roster and scroll position. Ignore stale responses after rapid selection. Show at most two subdued linked genres below the facts. Keep the boxed website with the year, language and network.
- Default Credits to All episodes. Reuse the managed portrait cards with initials when needed. Show distinct numeric seasons in order on each director card and keep individual episode links inside the Credits filter panel. Group those links by director, in season and episode order. Selecting a link opens the authorized episode and brings its tile into view. Offer an episode filter only where coverage exists. Filter verified credits by work ID, independently of the hero. Mark partial coverage and never present missing data as proof of no involvement.
- Reuse the same data on mobile. Keep the list free of duplicate overview, credits and extras sections. Put facts and a verified director in More. Keep Trailer available through the hero. Support keyboard activation, accessible episode names, visible focus and return focus on sheet dismissal.

### D. Place extras consistently across media (5)

- Follow the primary list of episodes, lessons, items, books, issues, chapters or tracks. Keep the overview and credits below that row. Omit the entire row and its spacing when no authorized extras exist. Do not pull extras from unrelated works into a person page.
- Resolve attachments by explicit relationships to the selected item, its active group and the container. Show the most specific first, label the owning scope, and deduplicate by asset identity. Clear stale item attachments when the season, lesson or other active group changes. Keep resources separate from ownership totals and progress.
- Use larger 16:9 episode stills with compact captions. Show four full tiles on wide desktops, three or two at narrower widths. Keep inline expansion for longer text. Only watchable extras such as trailers use smaller 16:9 thumbnails. Documents, images, audio and other supporting files use square type icons of the same visual height with readable names beneath. Choose by playback capability, independent of URL or file location.
- Keep the mobile list uncluttered. Open the same scoped resources from Extras or More. Reuse existing authorized viewers and playback actions.

### E. Shared detail filters (6–7)

- Use a single tab row on desktop and mobile. Left-align tab names and right-align the active tab's navigation or sort selector, Filters and any rail arrows. Do not reserve a second toolbar row. Only expanding Filters reveals the panel. On narrow screens use a labelled filter icon, a compact selector and swipe navigation. Preserve keyboard focus and independent tab state, including search, scope and selections.
- Where a series has multiple populated membership scopes, use the canonical scope and series IDs for the selector. Keep the Main series count independent of supplementary titles. Use the actual source ordinals. Omit empty or redundant choices. Put less frequent selectors inside Filters when horizontal space runs short.
- Keep two or three short choices inline on desktop. Use a compact multi-select dropdown for longer labels or four or more options. On phones use compact triggers and a bottom sheet for multi-selects. The preview adds search inside a picker at eight choices, independent of the main list's search threshold. Search narrows only the available options. Selections persist across queries and apply immediately. Keep Selected, Clear for this category and Done available while scrolling. Escape closes the picker and returns focus to its trigger.
- Base choices on authorized items in the current scope. Hide categories with no meaningful alternatives and controls with no effect. Keep selected values available to remove, even with zero results. Build season, disc and issue-range options from eligible data, preserving actual ordinals. Hide navigation selectors with fewer than two available groups.
- Allow several media types, progress states, roles, release years, genres, creators and verified directors. Match any selected value within a category and require every active category to match. Use stable IDs for people and normalize years consistently. Keep season, disc, issue range and sort order single-select. Ownership has three mutually exclusive choices of Owned only, Missing only and All items. Missing only clears and hides progress. Music uses Favorites only.
- The preview uses a threshold of more than 12 entries for text search. Measure before search and paging so the field remains available as matches narrow. Support titles and applicable creator names or original numbers. Keep short lists free of search fields. A show with one matching episode needs no redundant Filters button.
- Show an active count, a readable summary and Clear. Preserve sort and profile preferences when clearing temporary filters. Recalculate paging and arrow visibility after filtering. Empty states must offer a way back. No filter changes ownership, membership, playback or the saved collection rules.

## Acceptance checks

- **A** — Test existing and newly ingested episodes, duplicate files, partial responses, a failed refresh, a rematch during an outstanding request and a provider-disabled library. Confirm a second unchanged run creates no duplicate records.
- **B** — Use two seasons, repeated episode numbers, a gap, co-directors, a guest actor, an inaccessible work and an episode without director data. Check exact links, identities, ordering and absence of restricted episode data in the API response.
- **C** — Open the show, select two episodes with different directors, then an unknown one. Compare principal names and order at every step. Verify a filter leaves the hero unchanged, a coverage link selects the right season and episode, and the mobile sheet and desktop panel agree.
- **D** — Verify the order and aspect ratios with a trailer and PDF together. Switch seasons and lessons, check both specific and shared attachments, and confirm an empty result leaves no heading. Repeat on phone using the resource sheet.
- **E** — Check 12 and 13 entries, a single eligible group, two media types with a year and role, an exact issue number, missing-only books, favorite tracks, progress and director combinations, no matches and Clear. Verify desktop, phone and keyboard navigation.
- **E** — Check three and four short choices, seven and eight choices, long labels and separate searches for two creators. Confirm Selected shows both names, clearing one category keeps other filters active and the summary does not overlap results.

## Completion summary

The mock demonstrates the intended navigation and director coverage. Production ingestion, contracts, Dashboard integration and regression checks remain implementation work. The current test library has show-level credits and zero stored episode-credit rows.
