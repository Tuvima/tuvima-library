# View and Listen implementation plan

**Draft · Version 1 · 16 December 2026**

Reviewed against Tuvima Library `8ecae7088` and the [interactive mock](../design/mockups/view-browser/index.html). Related work includes the [design system](../design/design-system.md), [View section](view-section.md), [Photos and Documents editor](photos-documents-editor.md) and [Documents in View](archive/documents-in-view.md).

## 1. Goal

Make a file easy to find, a date easy to reach and a collection easy to build. Give Galleries and Playlists the same navigation and creation experience. Preserve existing libraries, access rules, readers, recognition settings and playback.

**Recommended sequence.** Establish shared controls and test the hardest data assumptions first. Deliver navigation and creation together across both sections. Follow with Documents, timeline continuity, discovery, and import improvements in independently testable increments. The three mock passes describe the product scope. The build order below follows dependencies.

## Product walkthrough

The numbered changes below are also acceptance scenarios. Each names the work packets that deliver it.

1. **Find a list without managing shortcuts — WP1–2.** Open View and expand Galleries. Every available photo gallery is reachable, including the thirteenth and last. Scroll just that list while the rest of navigation stays available. Collapse it, visit Listen and open a playlist. Playlists remembers its own state across browse and detail. A new list appears automatically. No gallery or playlist requires pinning.
2. **Make a collection — WP2–4.** Choose New Gallery or New Playlist, type a name, then choose Hand-picked or Smart. Enter creates a named hand-picked list. Smart carries the name into the rule editor. For “Tokyo with Sam,” require Location is Tokyo and People is Sam. Compare All with Any, preview the count and examples, save and reopen. New matching photos join automatically. The same steps work for a Jazz playlist with music-specific fields.
3. **Organize without duplicating — WP2, WP5–6.** Drag a selection to a hand-picked list, or drop on New Gallery to name one. The original files stay in place. Drag a list by its handle to reorder it. A smart or read-only target explains why it cannot accept an item. On a phone, use Select and Add to Gallery or Playlist. Deleting a list leaves its contents in the library.
4. **Bring in files — WP6.** Drop a mixed batch on Photos, an eligible gallery or Documents, or choose Add Media or Add Files. The destination appears before release. Continue browsing while progress remains visible. See which files were added, already present, rejected or failed. Retry recoverable failures. A missing Managed folder offers a remedy to someone who can configure one. A read-only folder stays untouched.
5. **Find a document — WP1, WP7–8.** Start in Details. Choose Insurance and Invoice, then PDF. Results contain PDFs of either type. Remove just Invoice with its chip. At a wide width every filter fits. Shrink the window and only displaced controls move under More filters, which expands in place. No selection disappears and no filter appears twice. Search inside files, identify a highlighted match and open the correct row.
6. **Compare, file and revisit — WP8–9.** Resize a column and the preview pane, compare two pages, then return from the reader to the same row. Switch to Grid for visual browsing. Save the query and its presentation. In Mine, review Inbox suggestions, bulk-edit metadata and inspect partial failures. In Shared, filter by contributor. No private Inbox, settings or previous results appear. Similar titles are a review aid and never trigger automatic deletion.
7. **Travel through years — WP10–11.** Scroll beyond 600 photos and reverse without a restart. The active year expands with its available months. Drag the date marker, preview a month and release once. The gallery stays put during the drag. Open a photo, change density, and return with the same photo in sight. Recently added follows import dates. A phone can jump straight to a year and month.
8. **Discover and act — WP5, WP10–12.** Combine people, place, year, folder and media type with smart search. Select a day, a range or individual photos. Only eligible actions appear. Inspect location, metadata, gallery membership, tags and recognized text in the viewer. Search a person or choose a map marker, open matching photos, then return to the previous person or map view.
9. **Recover safely — WP1, WP6–13.** Changing profile or library immediately dismisses private previews, counts, suggestions and selections. A delayed response cannot restore them. An expired grant, server error or failed save has a visible recovery path. Keyboard, touch, reduced motion and accessibility checks cover each journey.

## 2. Scope and boundaries

| Area | Include | Preserve or defer |
|---|---|---|
| View and Listen | Compact collapsible lists, creation, rules, previews, reorder, find, manage and add to lists | Keep existing routes, other navigation, system playlists, queue, playback, album artwork, soundtrack and share controls. No player redesign. |
| Documents | Details, compact and grid layouts, responsive filters, date ranges, preview, saved views, Inbox, bulk work, export and title review | Keep filing rules, custom fields, reader and trash recovery. No disk moves, new folder tree, versioning or automatic deduplication. |
| Personal media | Photos, videos, galleries, timeline, viewer, People, Places and local uploads | Keep Live Photos, video playback, On This Day, existing contribution and share workflows. No new recognition model, external geocoder or cloud analysis. |
| Device support | Desktop, phone, tablet and existing TV browsing | Honor current item-edit, settings and profile permissions. A mock control does not grant permission. Maintain existing native client contracts. |

**Priority.** Correctness, scope isolation, shared navigation, usable multi-select and continuous travel are release requirements. Expose a rule, action or result count only once the Engine can evaluate it faithfully. Advanced suggestions at the end are future work.

## 3. Decisions and remaining gaps

| Decision | Evidence from review | Production behavior |
|---|---|---|
| D1. One scrolling collection section | The mock has 26 lists in each section. View and Listen browse cap shortcuts at 12. Listen detail has its own expandable list. | Remove the sidebar cap and See all workaround. Keep the dedicated index, system entries and limited landing-page shelf. Use a compact 13 px name and approximately 29–32 px mouse row. Touch controls keep at least 44 px targets. |
| D2. Order without mandatory pins | Listen currently favors pinned playlists. The mock no longer has gallery or playlist pins. | Retire pin actions for these lists. Preserve the current visible order during transition. Keep optional saved-document-view shortcuts separate. No changes to unrelated favorites or global pins. |
| D3. One rule experience | Both domains already have rule support. The mock uses a local evaluator, synthetic names and counts. | Share the name prompt, rule controls and preview presentation. Evaluate with each domain’s real, authorized query. Preserve existing advanced playlist settings, artwork and metadata. |
| D4. One responsive filter row | The mock copies styles, measures browser widths, and has separate photo and document implementations. Photos can still scroll filters horizontally. | One measured overflow behavior for both. Try all controls first. Reserve More filters only if needed. Place each control once. Equal height within each row. Apply immediately, including checkboxes in overflow. |
| D5. Consistent results | The mock uses any value within a field. Production tags require all values and several fields allow only one choice. | New browsing uses OR within a field and AND across fields. Retain explicit Match all tags for saved queries and power users. Dates remain one preset or one inclusive range. Legacy searches retain their meaning. |
| D6. Real Details | Current List is still a card with a 72 px thumbnail. Mock tables use one in-memory array. | A true table, desktop default 40 px rows, optional 32 px compact, 18–20 px glyphs. Grid around 144–168 px with a 24 px fallback. Sort the entire result set. Preserve existing selected layout where available. |
| D7. Stable date travel | The mock holds every tile in memory. Its delay setting fades tiles. Production replaces a bounded window, uses different loaded and distant jumps, and can change the active month when content is appended. | Keep bounded memory and natural scroll. Use exact bidirectional paging, fixed tracking line, local drag preview and consistent anchors. Preserve month access without moving targets mid-gesture. |
| D8. Trustworthy data | The prototype uses browser storage, generated metadata and repeated thumbnails. People uses initials, Places a static map, imports temporary local URLs. | Real profile storage, grants, authorized thumbnails, face groups, map results and upload outcomes remain authoritative. Never infer product permissions from the mock. |

### Smart Gallery rule catalog

| Category | First release behavior | Example and caveat |
|---|---|---|
| People and places | Approved named people, named location, known or missing values | Sam AND Tokyo. A coordinate without a label is located, but cannot satisfy a named-place equality by itself. Hide private people choices outside their allowed context. |
| Capture | Date taken, before, after, between, device where known | A trip between two dates. Show the date basis. Never treat the import date as a known capture date. |
| Media | Photo or video, actual file format, orientation, duration | Portrait photos or clips under 60 seconds. Missing duration is different from zero. |
| My library | Favorite, tags, folder source, owner and separately supported contributor | Travel favorites. Use stable identities, including same-named folders. Owner and Added by can differ. |
| Content | Recognized photo text only when the profile has enabled processing and the query supports it | “Lisboa” must match actual indexed words. Distinguish pending processing from no matches. |
| Documents | Document type, correspondent, dates including rolling presets, filing status, words and supported custom fields | Keep these in Documents saved views. Preserve legacy mixed galleries and their access checks. |
| Listen | Existing song fields, advanced groups, order, limits and additional sorts | Jazz AND a chosen artist. Keep the full existing catalog even where the sample shows fewer fields. |

A group uses **All** or **Any**. Combine groups in displayed order. For example, *(Sam OR Maya) AND (Tokyo OR Lisbon)*. Show that grouping explicitly. An empty rule cannot silently include an entire library. Provide matching, nonmatching, unknown and missing-value tests for every exposed operator.

## 4. UI behavior and recovery

| Situation | Required result |
|---|---|
| Normal | Always show current scope, active destination and permitted actions. Keep the list header and create affordance reachable during long scrolls. Use art, count and text to distinguish lists, with a meaningful accessible name for Smart. |
| No lists or no results | Offer creation only where available. A filtered empty state offers Clear filters while retaining text and scope. Clear search separately. Preview and batch actions are disabled with no target. |
| Loading or changing query | Reserve space, expose busy status, ignore old responses. Retain a usable grid during a same-scope date request. Invalidate immediately when authority changes. |
| Partly ready | Missing preview, OCR in progress, unnamed faces, no location, unavailable map tiles or unknown count have distinct labels. Fall back to file metadata, built-in map or list as appropriate. |
| Failure | Retry the failed page, preview or batch entries. Keep draft rules and entered names. Roll back failed reorder. An unavailable preview never claims zero matches. |
| Keyboard and phone | Enter opens, Space toggles selection, Shift extends, Escape returns focus. Provide move buttons, visible selection and overflow menus in place of drag-only actions. At narrow widths use a two-line list and full-screen preview. |
| TV or restricted profile | Keep permitted navigation, viewing and date selection. Suppress unsupported file, rule and editing controls. A denial mid-action clears sensitive state and explains the failure. |

## 5. Data and compatibility

- Store collection order and expanded state per profile and section. Separate presentation preferences such as density, widths and layout by device class. Scope stored filters to the library that produced them. Keep private query text out of general browser storage and logs.
- Preserve original source files, gallery IDs, rule definitions, playlist membership and existing document views. No library reset, mandatory re-ingestion or blanket rewrite of saved rules.
- Keep document search conditions separate from layout. Opening an older view uses sensible display defaults. An unavailable source or unsupported condition is shown explicitly. Never silently widen a saved search.
- Use server results for counts, joins, selection scope, search and previews. Loaded item count is labeled as loaded until an authorized total is available. Revalidate access on every mutation, export, download and media grant.
- Maintain a rollback path through additive data changes, old-client reads and reversible presentation switches. Existing uploads that succeeded remain in the library if a later gallery membership operation fails.


## 6. Work packets

### Code baseline and shared-control ownership

The linked HTML is a behavioral reference. Its embedded CSS, custom popups, local storage, sample lists and browser rule evaluator stay in the prototype. Project paths below are relative to `src/MediaEngine.Web/Components` unless another project or directory is named. New component names are proposals.

| Shared responsibility | Existing implementation to reuse | Change once, then consume |
|---|---|---|
| Sidebar and list behavior | [MediaSectionShell](../../src/MediaEngine.Web/Components/MediaHub/MediaSectionShell.razor), [navigation models](../../src/MediaEngine.Web/Models/ViewDTOs/MediaSectionNavigationModels.cs), [Listen detail](../../src/MediaEngine.Web/Components/Pages/ListenPage.razor) | Extract one compact group and row renderer for desktop and mobile. Use typed IDs, capabilities, render slots and command callbacks. Keep routes, fetching and writes in the hosts. |
| Name and kind | [NewPlaylistDialog](../../src/MediaEngine.Web/Components/Listen/NewPlaylistDialog.razor), `AppDialogShell`, `AppTextField`, `AppButton`, `AppActionBar` | Parameterize the existing prompt and localize gallery and playlist nouns. Share validation, keyboard behavior and phone sheet layout. |
| Smart membership | [SharedRuleBuilder](../../src/MediaEngine.Web/Components/Rules/SharedRuleBuilder.razor), `ViewRuleBuilder`, `CollectionRuleBuilder`, `ViewRuleCatalog`, `CollectionRuleCatalog` | One group editor, field picker, operator and value validation, preview lifecycle. Adapters own catalogs, ordering, preview service and save permissions. Keep Vault and mobile-version rules isolated. |
| Search and filters | [MediaBrowseShell](../../src/MediaEngine.Web/Components/Browse/MediaBrowseShell.razor), `AppDiscoveryFilterBar`, `BrowseMultiSelect`, `AppActiveFilterSummary`, `BrowseFilterSheet`, `AppPopover` | Extract a measured control row from browse patterns. Retain smart search as a slot. Reuse the same selectors in primary and expanded regions. Keep the existing sheet available where separate Apply is intentional. |
| Details and resizing | `AppBrowserFrame`, `AppBrowserColumn`, `AppBrowserItemRow`, `AppBrowserRowDetail`, `AppTable`, `Listen/SongTable`, `wwwroot/js/song-table.js` | Prefer browser row and header slots with opt-in density. Extract pointer and keyboard sizing logic from the song table. Avoid a second sidebar in Documents and preserve editor browser defaults. |
| Timeline and viewer | `AppTimelineNavigator`, `ViewTimelineScrubber`, `ViewPhotoTimeline`, `JustifiedGalleryLayout`, `ViewImmersiveViewer` | Add date-specific interaction as an opt-in navigator mode. Share paging, selection and anchor behavior between Photos and gallery detail. Protect other catalog navigators. |
| Actions and feedback | `AppRowMenu`, `AppOverflowMenu`, `AppPageState`, `AppErrorState`, `ViewSelectionToolbar`, `ViewActionPolicy`, `ViewRibbonState` | Share presentation and keyboard mechanics. Route commands through existing View, document and playlist policies. Never give a song action photo semantics or reuse a View grant for music. |

### WP0 — Establish the baseline and prove the hard cases

**Complex · No dependency · Journeys 1–9**

- Capture the exact [mock snapshot](../design/mockups/view-browser/index.html) and `trips.png` as a pair in the review change. At review time the directory was present locally and untracked. Keep the standalone offline artifact separate. Do not treat generated media or sample fixture counts as product data.
- Freeze representative tests for 0, 1, 12, 13, 26 and 200 lists, expired permissions, regular and restricted profiles, a date split over multiple pages, absent dates and an old saved document view. Record before screenshots and timing on the same machines.
- Run three short investigations before committing to layouts. Verify reverse cursor feasibility and indexes, show an unsaved View rule preview through the authorized query path and prove that a shared list row works in both Listen hosts without breaking queue or touch reorder. Record measured constraints and update affected packets before merging.
- **Exit.** Reproducible failing cases and baselines exist for the rail cap, multi-value query, missing preview and timeline discontinuity. Snapshot tests identify the existing actions, focus paths and accessible labels that must survive.

### WP1 — Shared layout, filter and accessibility foundations

**Standard · Depends on WP0 · Journeys 1, 5, 7, 9**

- Use [design tokens](../../src/MediaEngine.Web/wwwroot/tuvima.tokens.css), native App controls, the shared icon set and localized shared strings. Add density variants only where tokens are missing. Keep text readable at 200% zoom and avoid reducing touch targets to match compact desktop rows.
- Define a filter descriptor carrying a stable key, localized name, visibility, selection summary, capabilities and a selector fragment. Measure intrinsic widths, gaps and available width after search, view toggle, sort and count. If all fit, render no overflow button. Otherwise reserve its actual width, put fitting controls in priority order, then render the rest inline beneath. Keep the same key and one state instance per field.
- Use a single browser-side resize observer for layout, recalculate on font readiness, translation and toolbar changes, and dispose on navigation. Report changed placements only. Restore focus when a control moves. Checkboxes update immediately, Done closes, long lists are searchable, active chips remove one value and Clear filters leaves the current scope, mode, text and sort intact.
- **Exit.** Component tests assert no duplicated or hidden active filter and no unnecessary overflow trigger. Validate at 320, 390, 741, 941, 1101, 1280, 1366 and 1440 px, with both short and tall viewports. Recheck existing Browse surfaces and long translations.

### WP2 — One collection sidebar in three hosts

**Complex · Depends on WP1 · Journeys 1–3, 9**

- [ViewSectionShell](../../src/MediaEngine.Web/Components/Pages/ViewSectionShell.razor) builds `GalleryShortcuts` from owned items with `Take(12)`. [ListenBrowsePage](../../src/MediaEngine.Web/Components/Pages/ListenBrowsePage.razor) has a similar cap and See all item. Remove those navigation limits. Preserve the separate capped landing tile shelf. [ListenPage](../../src/MediaEngine.Web/Components/Pages/ListenPage.razor) loops through `PlaylistCollections` and owns separate expand, drag and selection markup. Route all three through the shared compact group. Include system playlist detail, the mobile drawer and scope switches.
- Supply stable group keys, separate create and expand buttons, a bounded scroll region, visible current row, counts, overflow names and pointer, keyboard and touch reorder handles. Keep Browse and Library groups intact. Restore the group scroll anchor by ID after navigation, reveal the active item only when needed and respect an explicit collapse. For large collections load counts in one authorized response or bounded batches, never one request per row.
- Use `ViewWorkspaceService.OwnedGalleries` and `SharedGalleries`, distinguish shared read-only entries and filter saved Documents views using `ViewSmartGalleryRules.IsDocumentView`. Preserve accessible legacy mixed galleries. Keep Favorites and other system lists separate from user ordering. Do not reproduce the prototype’s duplicate per-scope catalogs for galleries that the Engine treats as profile-owned.
- [ListenPlaylistOrderState](../../src/MediaEngine.Web/Services/Navigation/ListenPlaylistOrderState.cs) currently sorts pinned lists first and constrains moves across that boundary. Snapshot the effective visible order before retiring pin-first sorting, remove pin commands from `PlaylistMenuRules` and callers, then persist a single order. Retain legacy flag data for rollback. Preserve unrelated navigation settings and account for conflicting edits by older clients. Never persist denied items as visible shortcuts.
- View currently updates each gallery separately when reordering. Replace that loop with an authorized, version-checked ordered-ID write in a transaction, or one profile preference update if order is display-only. Keep shared and system rows outside owned mutation requests. On failure restore the prior order and report it. Persist separate collapse preferences and test cross-profile isolation.
- **Exit.** Reach every item in both sections without a pin. Jump from Listen browse to playlist and back without changing order. Drag and Move up/down agree, including across former pin boundaries. Revoke a share and verify its row, count, menu and cover disappear.

### WP3 — Creation, index and management

**Standard · Depends on WP2 · Journeys 1–3**

- Replace divergent entry paths in `ViewGalleriesPage`, `ViewSectionShell`, `PlaylistTilesView`, `ListenBrowsePage` and `ListenPage.Playlists.cs` with the shared prompt. Preserve existing direct Smart links and prefilled names. Hand-picked requires a trimmed name. A drop starts a hand-picked draft with staged IDs. Cancel clears staged data. Smart launches the appropriate editor and restores focus on return.
- Wire `GalleryEditorLauncherService`, `ViewGalleryDetailsPanel` and `CollectionEditorLauncherService` to real name, description, artwork, sharing and rules. Keep existing playlist duplication, built-ins, editor order and limits. Preserve current device and permission checks in handlers. Use scoped tabs for All, Hand-picked, Smart and Shared with me as applicable, plus name search, sort and density. Keep search, selected tab and position on return.
- Reuse existing artwork and tile composition. The mock’s generic travel covers and fake track rows are placeholders. Empty manual collections should offer Add Items. Deleting a collection confirms its name and preserves originals. Keep document-view shortcuts inside Documents.
- **Exit.** Each entry point produces one item with the same ID on the index, sidebar and detail page. Test duplicate submissions, cancel, stale edits, restricted access, empty results and cover failure.

### WP4 — Authorized rule previews and matching semantics

**Complex · Depends on WP0–1 · Integrates with WP3 · Journey 2**

- [ViewGalleryDetailsPanel](../../src/MediaEngine.Web/Components/Editor/ViewGalleryDetailsPanel.razor) instantiates `ViewRuleBuilder` without a preview loader. Follow `CollectionRuleBuilder.PreviewRulesAsync` and the existing `SharedRuleBuilder.PreviewLoader` debounce and cancellation pattern. Add a bounded, read-only View preview operation for an unsaved definition. Return authorized count, a small sample of stable IDs and eligible thumbnail references. Do not create a temporary gallery.
- Reuse `ViewGalleryService`, `ViewAccessChecks`, `ViewSmartGalleryQueryService`, [ViewSmartGalleryRules](../../src/MediaEngine.Domain/PersonalMedia/ViewSmartGalleryRules.cs) and [LocalAssetSmartRuleSqlCompiler](../../src/MediaEngine.Storage/LocalAssetSmartRuleSqlCompiler.cs). Compile draft and saved rules identically under the same profile, scope, media-kind, lifecycle, hidden-item and share restrictions. Parenthesize groups left-to-right. Respect current limits of 20 groups, 30 conditions per group, 50 values per condition and 64 KiB per definition. Do not broaden the Vault field allowlist.
- Validate each catalog against the compiler and available value providers. The mock offers generic operators even where the real schema only allows a subset. Show valid operations by field. Resolve people from permitted reviewed identities, including rename and merge aliases. Current people predicates also handle names. Preserve older names safely, disambiguate collisions and never match a different person after an ID disappears.
- Source can target an ID. Use that over a mutable label. `owner` reads `owner_profile_id` while Added by reads `added_by_profile_id`. Add an explicit contributor predicate if required. `text_contains` reads `document_text` and the View catalog currently labels it as document text. Verify photo OCR indexing, preference and authorization end to end before exposing photo text. Keep known-location and named-location semantics distinct. Unknown metadata must not satisfy an exclusion accidentally.
- Use versioned contract additions for missing fields, update validation, SQL, catalog, lookup and tests together. Treat disabled capabilities as explicit unavailable conditions on edit. Preserve valid existing rules, custom fields and presentation sorts. Prevent stale preview results winning after an edit or profile change.
- **Exit.** Preview count and sample match the reopened collection on the same data. Verify nested combinations, missing data, no results, opt-out, changed favorite, membership after import and loss of access. A smart collection never accepts a manual membership drop.

### WP5 — Selection, list actions and drag routing

**Standard · Depends on WP2–3 · Journeys 3, 8**

- Keep typed navigation targets in `MediaSectionNavigationModels` and distinguish external files, existing asset IDs, song IDs and list reorder. Use `ViewAssetDragService`, `SongDragDropService` and existing playlist touch handlers. Resolve the closest allowed target before any page-wide overlay. A denied or smart target must not silently fall through to an upload.
- Share drop highlights, scroll-edge behavior, explanation text, cancel and focus restoration. Keep membership commands in domain services. Validate ownership, source scope, editability and current membership again at commit. Never copy a shared-library asset into a personal gallery implicitly. Preserve Add via menu for offscreen and collapsed lists.
- Extend `ViewSelectionToolbar` and reuse existing song selection controls. Include whole-day, keyboard range, long press, add, remove from manual collection, favorite, archive, trash and restore where allowed. Downloads and sharing use existing grants and real share or contribution flows. Resolve a day across unloaded pages. Label loaded-only selection explicitly elsewhere. Clear selection on scope change.
- **Exit.** One gesture causes one command. Test duplicate IDs, cancel, invalid targets, denied actions, day spanning pages, mixed permissions, touch scrolling and reorder without changing playback.

### WP6 — Batch imports and destination feedback

**Complex · Depends on WP5 · Journeys 3–4, 9**

- Reuse `ViewDropTarget`, `wwwroot/js/view-dropzone.js`, `Services/Editing/ViewEdit/ViewDropUploader.cs`, `ViewUploadRequestService`, `ViewFolderGate` and the existing ribbon. Photos and Documents already accept files, and `ViewGalleryDetailPage.DropFilesAsync` adds to an owned manual gallery. Extend destination resolution to eligible sidebar and index rows plus New Gallery. Preserve the document picture-routing dialog, Mine Inbox, no Shared Inbox and managed-folder checks.
- Keep the file input and work queue alive above page navigation for the active authorized session. Capture profile, destination and batch identity once. Cancel or safely detach on profile change and never retarget. Provide item and byte limits before reading streams, per-item cancellation, bounded concurrency, retry and an accessible aggregate report. The current picker and default drop path allow 200 files. Handle oversize batches visibly. Resuming after browser close is outside this release.
- Track imported, duplicate, rejected, failed, cancelled and membership outcomes separately. Use Engine-returned IDs, including permitted duplicate IDs. If membership fails after import, retry membership only. Never trust extension alone or treat a duplicate without an ID as added. Refresh affected views without losing the visible anchor.
- **Exit.** Test external drop and picker with mixed files, concurrent navigation, empty drop, duplicate import into another gallery, a lost connection and a removed destination. Confirm no double ingestion and that successful files remain findable.


### WP7 — Unified query and saved-view contracts

**Complex · Depends on WP0, WP4 for rule translations · Journeys 5–8**

- Trace one request through `Models/ViewDTOs/ViewDocumentFilterState.cs`, `Services/Integration/IEngineApiClient.View.cs`, `EngineApiClient.View.cs`, `MediaEngine.Contracts/LocalAssets`, `MediaEngine.Api/Endpoints/ViewEndpoints.cs` and `ViewClientEndpoints.cs`, [ViewAssetListingService](../../src/MediaEngine.Application/View/ViewAssetListingService.cs), `ViewDocumentFilterBuilder` and [LocalAssetRepository](../../src/MediaEngine.Storage/LocalAssetRepository.cs). Preserve signed active-profile context in both endpoint families. Use a single normalized query for results, counts, facets, index, export and selection.
- Current `ViewDocumentFilterDto` has scalar correspondent and type. Add bounded plural IDs, permitted formats and explicit tag combination mode. Reuse existing `Sources` and `AddedBy` lists, and extend person and location selection beyond the singular `PersonKey`. Deduplicate, validate limits and reject contradictory singular and plural values. Legacy tag requests retain the current every-tag behavior. An invalid or unauthorized ID must never be dropped to produce a broader query.
- Bind values through parameters. Define format from the primary file, distinguish document category from MIME or extension, and count each item once across files and tags. Make empty versus absent lists explicit. Add reversible sort for supported visible columns, including type. Define deterministic null placement and ID tie-breakers. For multi-valued columns, omit the sort affordance until a stable server sort exists. Preserve the distinction between date taken, document date and date added.
- [ViewDocumentSavedViews](../../src/MediaEngine.Web/Models/ViewDTOs/ViewDocumentSavedViews.cs) currently builds a Smart Gallery rule. Preserve the single all-group document guard used by `IsDocumentView`. Encode OR within one field with a supported multi-value predicate, not an OR group escaping the document guard. Preserve legacy `all` tags, relative presets, custom fields and existing view IDs. Round-trip ID and name representations without ambiguity. If a filter cannot be saved, disclose it before save or prevent the save.
- **Exit.** Prove with real repository queries that Insurance or Invoice plus PDF returns the same authorized IDs across all pages, saved view, reopening, export and bulk selection. Add fixtures for repeated sources, missing dates, hidden documents, old clients and equal sort values. Test query size and indexes before raising limits.

### WP8 — Documents results and reading

**Complex · Depends on WP1, WP7 · Journeys 5–6**

- [ViewDocumentsPage](../../src/MediaEngine.Web/Components/Pages/ViewDocumentsPage.razor) currently supplies search but no desktop quick controls to `AppDiscoveryFilterBar`. Replace the permanent `ViewDocumentFilterRail` with All, Inbox count, Trash and Saved Views, then the shared filter row. Put Type, Correspondent, Tags, Date, Folders, File format and eligible Added by in order. Include custom choice and yes/no fields. Hide inapplicable controls. Keep source handling labels, date presets, inclusive bounds, current sort and existing rules/export entry points.
- Use the shared browser grid semantics, a keyboard-focused row separate from checkbox selection, sticky sortable headers with `aria-sort`, a visible view toggle and one preview command. Default columns are title, correspondent, type and date. Offer added date, tags, source and format where data exists. Use an explicit Added label for fallback dates. Show one safe highlighted match line only when relevant.
- Extract the reusable sizing interaction from `SongTable.razor.cs` and `song-table.js` with minimum widths, keyboard increments, reset and saved widths. Keep the table header aligned during scroll. Bound preview around a 320 px starting width, reduce optional columns before clipping the title and switch to a sheet or full reader on narrow screens. Avoid conflicting scroll regions.
- Keep `ViewDocumentViewer` as reader, using the same permitted preview and content grants. Support preview unavailable, protected file, absent OCR, slow page and failed picture states. Show recognized text only with permission. Open, navigate, close and restore by item ID and offset after paging. Restore focus to a surviving neighbor if the item left the result set.
- **Exit.** At 1280 × 720 show at least ten ordinary rows with filters closed. Verify widths, zoom, long titles, compact mode, grid, shortcuts, right-click, touch actions and preview after crossing the 60-item document page. Confirm the song table and existing file browser still resize correctly.

### WP9 — Filing, bulk operations and saved layouts

**Standard · Depends on WP7–8 · Journey 6**

- Preserve `ViewDocumentInboxCard`, filing suggestions, picture routing, `ViewDocumentRulesPage`, `ViewDocumentSavedViewsPanel`, CSV export, restore and existing confirmation flows. Keep Inbox entirely absent in Shared. Use the same row actions from overflow, context menu and the keyboard.
- Reuse `ViewDocumentBulkService` and `ViewDocumentBulkContracts` for add/remove tags, correspondent, type, date and filing. Distinguish Keep current, Clear and Set. A multi-field form must give per-item and per-operation outcomes when the underlying operations are separate. Do not replace other tags accidentally. Reconcile selection and cursors after mutation and offer retry for failed items only.
- Associate sort, direction, visible columns, widths, density and layout with saved-view ID and profile, applying responsive fallback on other devices. Support create, apply, rename, edit, delete and document-only shortcuts. A temporary additional filter must not overwrite stored rules. Clear stale preferences when a view is removed.
- Similar titles must use the authorized query across the full result set or explicitly say “among loaded documents.” Show dates and file identities side by side. Never report title equality as proof of duplicate bytes.
- **Exit.** Round-trip an older view and a new multi-filter layout on two device sizes. Verify mixed bulk success, one failed metadata operation, empty Inbox and zero inaccessible data after a profile switch.

### WP10 — Timeline data and window management

**Complex · Depends on WP0 and the shared query shape from WP7 · Journeys 7–8**

- [ViewPage](../../src/MediaEngine.Web/Components/Pages/ViewPage.razor) stops observer loading at `MaximumWindowItems = 600`. Continuing replaces the window. `ViewAssetTimelinePageDto` supplies only a next cursor and `AnchorBefore` cannot recover an exact previous row. Gallery detail has independent paging. Introduce one reusable window controller holding query generation, ordered pages, stable IDs, current anchor, adjacent cursors and cancellation. Include gallery detail and viewer navigation.
- Add optional newer and older cursors or an equivalent reversible seek contract. Base seeks on the same effective timestamp and stable item ID used by the repository, with distinct added-date ordering. Bind cursors to the authorized filter and sort. Resume around an ID when a cursor expires. Reject stale or incompatible cursors without leaking previous content. Test identical timestamps, missing capture dates, month boundaries, time zones and live insertions.
- Unify the index with the listing query. The current index request carries fewer predicates, including no equivalent person or date bounds in its application query assembly. Require matching buckets, counts and range on every supported filter. Reuse `ViewTimelineBucketDto` for counts. Load an authorized representative thumbnail on demand or add an optional representative ID. No original media in the date index.
- Maintain measured spacers above and below rendered rows, prefetch in both directions, keep the visible asset and offset when trimming, and bound a single very busy month by rows. Pin focused and selected IDs independently of DOM membership. Do not retain whole pages solely for selection. Retain manual recovery if automatic loading fails. Fetch list and index independently so an index failure leaves browsing available.
- **Exit.** Traverse more than 600 items forward and backward, including a 2,040-item month, with exact ID coverage and no manual restart. Confirm bounded rendered elements after repeated reversals. Include retry, deletion, changed capture date, renewed grants and mixed new uploads.

### WP11 — Scrolling, month rail and date picker

**Complex · Depends on WP1, WP10 · Journey 7**

- Use `ViewTimelineScrubber` as domain adapter and `AppTimelineNavigator` for shared rendering. Separate the geometry in [timeline-scroll.js](../../src/MediaEngine.Web/wwwroot/js/timeline-scroll.js) from [view-timeline.js](../../src/MediaEngine.Web/wwwroot/js/view-timeline.js). The current tracking line changes with total height and final-section height. Add a fixed line under the sticky heading and explicit true-end handling, opt-in for View. Handle short desktop scroll-root changes and shell resize.
- Cache measured row or section offsets after layout and decode. Read scroll position once per frame, update only the local marker and avoid a Blazor rerender per pointer move. Recalculate labels on resize, index or active-year change. The current occupied-year exemption defeats thinning when all years have items. Preserve first, current and last labels plus evenly spaced others. Render available month names within the active year, thinning labels only when physically necessary. Every populated month remains reachable through the picker.
- Freeze hit positions during drag. Use pointer capture, touch cancel, Escape, keyboard arrows, Page Up/Down by calendar year, Home/End and accessible month announcements. Hover previews the eligible thumbnail, date and count. Release commits one jump. A loaded destination and a distant one use the same alignment. Honor reduced motion and avoid sweeping animation over years. Hide capture-date navigation in Recently added until an added-date index is correct.
- Add the stationary append regression. At 800 px viewport height and scroll position 1,100 px, use consecutive section heights 800, 800, 300 and 100 px, then append 1,000 px. The same visible month must remain active. Test tiny final sections, skipped years, clipped previews and the toolbar collision caught during mock review.
- **Exit.** Under delayed replies, the last committed jump wins. No request per drag movement, no scroll snap on append and no obscured selection actions. Verify viewer return and density changes against the same asset. Run other catalog navigator tests unchanged.

### WP12 — Photos, People, Places and viewer integration

**Complex · Depends on WP1, WP5, WP7, WP10–11 · Journeys 7–9**

- Combine `ViewSmartSearch`, `ViewSearchChips` and the shared filter row for people, place, year, source, media type, tags and eligible contributors. Preserve Videos, Favorites, Recently added, Archive, Hidden, Trash, missing metadata and day shortcuts under the appropriate existing policies. Do not show memories for unrelated focused results. Merge duplicate restrictions consistently and provide one way to remove each.
- Keep `ViewPeoplePage`, its recognition opt-in, progress, unnamed review, rename, cover, merge, hide, unhide and removal flows. Match real visibility policy, never copy the mock’s synthetic grouping or infer a new ban on all shared metadata. Invalidate affected results, previews and rules after changes. Use stable person keys for navigation.
- Keep `ViewPlacesPage`, `ViewMap`, the atlas query, favorites, date and media filters, grouped markers, unmapped items and built-in map preference. Use hotspot IDs and permitted coordinates. Keep map center, zoom, selected hotspot and result position on viewer return. Recheck zero results, replacement maps and disposal while loading. Avoid disclosing location through external tiles when built-in-only is selected.
- Extend `ViewImmersiveViewer` and existing details and editor panels. Reuse metadata, tags, date, file, gallery, face and place controls and the existing save lifecycle. Present missing EXIF, unavailable text or protected source gracefully. Do not invent camera values or expose raw paths. Preserve original downloading, video, Live Photo, sharing and contribution affordances.
- **Exit.** A person, location or search chip reaches the same authorized item set as its filtered timeline. Recognition off, unavailable tools, revoked grants, unmapped photos, video-only and Shared scenarios have explicit outcomes. Back restores the prior context.

### WP13 — Release checks and rollout

**Standard · Depends on WP2–12 · All journeys**

| Wave | Deliverable and dependencies | Merge gate |
|---|---|---|
| A | WP0, WP1 foundations | Baselines, shared component tests, accessibility and capability matrix agreed |
| B | WP2 → WP3, WP4 alongside once foundations are stable | Three hosts render the same list. Both editors use the same builder. Preview and saved results agree. |
| C | WP5 → WP6 and WP7 query work | Drop and permission matrix, partial failures and old API contracts pass |
| D | WP8 → WP9 alongside WP10 → WP11 | Documents and timeline can be enabled separately. Real query and navigation evidence available. |
| E | WP12 → WP13 | Cross-surface, privacy, performance and local checks closed or explicitly tracked |

**Regression suites.** Extend `ListenNavigationTests`, `ListenPlaylistOrderStateTests`, `ListenPlaylistsPageTests`, `ListenPlaylistPageTests`, `PlaylistMenuAndSortRulesTests`, `BrowserFrameGuardrailTests`, `BrowseFilterSheetTests`, `ViewDocumentsPageTests`, `ViewDocumentBulkUiTests`, `ViewDropUploaderTests`, `ViewActionPolicyTests` and `ViewTimelineScrubberTests`. Update assertions that deliberately encoded the old 12-item cap, pin groups or layout. Keep permission and accessibility assertions. Cover `ViewSmartGalleryRulesTests`, `ViewSmartGalleryQueryTests`, `DocumentSavedViewAndBulkTests`, `ViewSourceFilterRepositoryTests` and endpoint parity. Add cross-host integration tests where the current tests only inspect markup.

**Verification commands for implementation.** Run from the Library root with its pinned SDK. Stop running Engine and Dashboard processes before development builds as directed by the repository. Use the existing fixture refresh tools only for reviewed contract changes.

```sh
dotnet restore MediaEngine.slnx
dotnet build MediaEngine.slnx --no-restore
dotnet test MediaEngine.slnx --no-build
node --test tests/view-timeline.test.mjs tests/catalogue-timeline.test.mjs tests/justified-gallery.test.mjs tests/view-map-refresh.test.mjs tests/MediaEngine.Web.Tests/JavaScript/view-map-dispose.test.mjs tests/MediaEngine.Web.Tests/JavaScript/song-table-{drag,resize,touch-reorder}.test.mjs
```

**Performance gates proposed for baseline review.** On a documented 60 Hz desktop, aim for a 95th-percentile scroll frame under 20 ms and no main-thread task over 100 ms during warmed steady scrolling. Record cold load, decode, server round trips, queries per page, live tile count and retained heap separately. In the stationary append fixture allow at most 2 px anchor movement. Verify no unbounded growth after ten forward and reverse passes. Under 300 ms simulated response delay the marker must continue to track locally, with no main asset-list fetch until release. Adjust numeric targets only against recorded device baselines. Treat wrong items, lost selection, cross-scope exposure and discontinuous paging as failures regardless of speed.

**Deployment.** Ship additive Engine reads first, then compatible Dashboard controls, then enable new writes when all readers support them. Guard unsupported operations on mixed versions. Use the repository’s numbered storage upgrades only when persistent schema changes are necessary. Test a copy of an existing library before enabling migration. Roll back the affected surface independently while preserving newer data, ordering and successful imports. Update localized strings, [shared design guidance](../design/design-system.md), relevant public help, contract evidence and the internal validation log with the corresponding implementation change.

## 7. Local checks

- **L1.** With real libraries and two profiles, open View, Listen browse and playlist detail. Reach the final list, collapse and reorder, restart and verify the intended order per profile. Play music while moving between pages. No interruption, lost queue or personal list in the wrong profile.
- **L2.** Use a mouse and touch device. Drop real photos, a short video, a duplicate, an unsupported file and documents into eligible destinations. Navigate while uploading. Cancel, retry, then test read-only folders and lost permissions. Confirm exact library and membership results.
- **L3.** On an older library, compare a multi-tag saved view before and after upgrade. File a document, use custom fields, compare similar titles, export and reopen a saved layout. Check real scanned PDFs, missing OCR, long names and a phone reader.
- **L4.** Try a large, sparse photo history and a busy event with identical capture times. Use wheel, touchpad, touch and keyboard to cross years, reverse direction and open a viewer. Record frame timing and report any wrong month, jump, blank area or lost anchor.
- **L5.** With recognition off, on and still processing, review people, rename a group and revisit a smart gallery. Exercise the built-in map offline, unknown locations and scoped shares. Confirm preview counts and thumbnails do not leak private metadata.
- **L6.** Check phone portrait and landscape, tablet, keyboard-only desktop, 200% zoom, reduced motion and TV remote navigation. Confirm no hidden actions, clipped filters or accidental drag.

## 8. Risks and open questions

| Decision before locking | Recommended answer | Impact |
|---|---|---|
| Q1. How should existing pinned playlists migrate? | Seed the effective order once, keep legacy flag values dormant, remove pin-first behavior in the new UI. | Preserves familiar ordering while allowing free moves. Requires an old-client compatibility test. |
| Q2. Which smart fields can ship immediately? | Ship only fields verified through preview, saved evaluation and access tests. Gate photo OCR, contributor and identity-backed matching separately until verified. | Prevents misleading counts and private-data exposure. |
| Q3. How long should imports survive? | Continue across in-app navigation within the same authorized session. Stop safely on sign-out. Defer browser-restart resumption. | Avoids a new background transfer service and persistent storage of personal files. |
| Q4. Should document shortcuts follow the removal of gallery pins? | Keep optional shortcuts in Documents only, as in the latest mock. Keep them outside the gallery and playlist groups. | Maintains a fast path to frequent searches without crowding other sections. |

**Later opportunities.** Rolling capture and import dates, anniversary rules, country and radius searches, gallery inclusion or exclusion, people counts, camera lens, resolution, screenshots, RAW pairs and local scene recognition need separate capability and performance review. They do not block the current release.

## 9. Review evidence and completion summary

At the reviewed revision, 58 existing JavaScript tests passed across the timeline, justified layout, map refresh/disposal and song-table drag, resize and touch suites. The standalone Chromium checks also passed for grouped smart rules, editing, list collapse, drag and reorder, a real PNG drop, date travel, document resizing and the eight responsive widths in WP1. In the sample, Tokyo and Sam yielded 30 matches. The larger prototype fixture reported 5,002 items including 2,040 in one month during the earlier interaction review.

Those checks cover browser behavior and isolated helpers. They do not establish production throughput, database parity, real recognition, OCR or upload reliability. The .NET SDK was unavailable in this planning workspace. No production build, migration, runtime profile or full integration suite was executed for this draft.

### First implementation checkpoint

- **WP0 and WP2.** The shared `CollectionRailGroup` now handles the compact scroll region and disclosure in View, Listen browse and Listen playlist detail. The existing host-specific row actions remain in place. View shares are read-only in navigation. Documents retains the full owned gallery response for its saved views. The Listen home shelf keeps its independent limit.
- **Ordering.** The initial manual order follows the visible playlist order, including prior pins. The first successful move writes the new order and a manual-order marker in one profile update. This avoids a profile write when someone only browses. Existing pin flags remain untouched. Before that first move another client can still change the initial order. Collapse state is local to a browser and profile. The scroll anchor lasts for the browser tab.
- **Verification.** A temporary .NET 10 SDK built the Web project. The focused Web suite passed 430 checks, including the 0, 1, 12, 13, 26 and 200 row cases. The JavaScript selection passed 67 checks. A Chromium fixture using compiled scoped styles and the production rail script verified 34 px desktop and 44 px touch rows, keyboard disclosure, matching responsive copies, profile isolation, anchor restoration and active row reveal. A full signed-in browser walkthrough remains open.
- **Timeline investigation.** In an in-memory SQLite fixture with 30,000 rows and the schema's owner timeline index, ten forward and reverse comparisons matched the expected 137-row windows or shorter boundary pages. Each day had 1,000 equal timestamps and every fourth capture date fell back to creation time. Reverse paging used a greater-than comparison on effective date and ID, ordered both ascending, then reversed the window for display. SQLite used the covering index for the owner and state prefix. Confirm the range-seek cost and authorization joins in the real repository before shipping WP10.
- **Remaining work.** The View editor has no authorized draft gallery preview client method. The catalogue preview posts to `/collections/preview` and cannot establish View access. Complete the View preview contract and shared filter layout, then verify concurrent reorders, atomic gallery ordering, permission revocation, and end-to-end navigation before closing WP0–WP2.

### Second implementation checkpoint

- **Shared controls (WP1–2, WP7–8).** Documents and the Listen music and audiobook browsers use `AppAdaptiveFilters` on desktop. It measures the rendered controls and reveals overflow inline. Phones retain the options sheet. Documents defaults to a compact list. New multi-select filters match any selected value within a field and require a match across fields. Existing all-tag queries retain their meaning.
- **Collections (WP2–4).** The shared sidebar submits one reorder. Listen writes the profile once. View checks the owner's original gallery order and saves the complete change in a transaction. Gallery links refresh on navigation and scope changes. Smart gallery drafts use the shared rule builder and show an authorized match count without saving.
- **Photos (WP10–11).** The desktop timeline displays populated months under each year. Month jumps respect reduced motion and the index follows the active date and missing-metadata filters.
- **Verification.** The Web build completed without warnings. Focused suites passed 713 Web, 68 API and 71 JavaScript tests. Chromium fixtures verified 48 px filter buttons from 320 to 1440 px, inline overflow and Escape, plus desktop and touch rail behavior with 200 links.
- **Next checks.** Exercise both sections in a signed-in browser, including permission changes from a second session. Check the draft count against saved results with a large library. Add sample thumbnails and verify backward paging across the 600-photo window before closing timeline work.

### Third implementation checkpoint

- **Timeline.** The Engine can seek toward newer photos as well as older ones, using the item ID to break ties. Photos retains up to 600 items, drops pages from the opposite end and restores the first visible tile. The desktop month groups and mobile date picker both use the shared navigator's parent-aware selection.
- **Gallery previews.** A single query returns the authorized count and up to six sample IDs. The editor requests short-lived thumbnail grants for those IDs. Vault galleries remain separate.
- **Imports.** Photos, Documents and owned manual galleries show the drop destination. The drop target protects the current batch and reports excess files. Profile changes cancel the active upload. The gallery page can retry adding uploaded IDs without sending the files again.
- **Browser evidence.** A signed-in Chromium run with a disposable library reached all 725 synthetic images, including groups of 125 with identical dates. No window exceeded 600 items or repeated an ID. Reverse paging returned to the starting item. The smart editor displayed six decoded samples. Dropping a PNG and text file on Photos added one image and explained the rejection.
- **Limits.** The retry stays on the gallery page. A durable import queue across page changes or disconnects, cross-device revocation notifications and the broader reader and filing enhancements remain separate work.

### Fourth implementation checkpoint

- **View and Listen integration.** Photos and its month index default to images and videos. Documents remain accessible through the explicit filter. A mixed library with 727 images and 29 documents returned exactly 727 timeline items in both directions. On playlist detail, the action menu shares the playlist row and Escape returns focus to its trigger.

- **Uploads.** The signed-in Dashboard session owns one batch. It retains browser file handles across page navigation and streams one file at a time. The report supports cancellation and retry, including retrying gallery membership without resending completed files. Profile changes discard the batch. A browser reload, tab close or expired server circuit ends recovery. In Chromium, a 12-document drop finished after navigation to Photos. Interrupting the connection during a separate 16-document upload and choosing Retry after reconnect added exactly 16 documents.
- **Permission changes.** After a successful access change, the Engine sends an invalidation signal without account or item identifiers. Each Dashboard reloads authorized data. Reconnecting also refreshes View. In a two-session smoke test, revoking Documents closed an open PDF and removed the results. Restoring permission returned the results without reopening the reader.
- **Reader and list.** The list shares width calculations with Listen. Columns, density, sort direction and preview width can be saved per profile and saved view in this browser. Narrow layouts hide optional columns. The PDF reader can show a spread or switch to available recognized text. Similar titles compares only loaded documents.
- **Filing.** The shared dialog controls collect field and tag changes. The existing bulk API applies each operation separately and reports individual failures. A failed metadata change defers filing that document until retry. Successful changes are retained.

**What completion looks like.** A person can reach any gallery or playlist, create either kind with familiar controls, find and compare a document, import files without losing context and browse years of photos in both directions. The same decisions about access, selection and filtering hold across navigation, previews, saved results and bulk actions. This draft defines the work and verification needed to reach that point.
