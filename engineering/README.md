# Tuvima documentation index

> **Status:** Current · **Last updated:** 2026-12-25 · Maintained by Claude Code: update this file whenever a doc is added, moved, or changes status.

Every documentation file in the repository, one line each, with its status. Two homes:

- **`engineering/`** (this folder) — internal planning: product and architecture overviews, decisions, design system, specs. Not published.
- **Public documentation** — https://docs.tuvima.com/, built from the separate `tuvima-docs` repository (this repository keeps only `docs/reference/approved-plugins.json` and `plugin-host-v1.openapi.json`).

**Statuses.** Specs: Draft → Locked → In progress → Built. Other internal docs: Current (kept up to date) or Historical (a record; not maintained). Public pages use the site's own values: current, early-access, target-state.

## Start here (planning anchors)

| Doc | Status |
|---|---|
| [Audio reliability and discovery](specs/archive/audio-reliability.md) | Built · Physical and listener checks in [shared acceptance](validation/device-and-listening.md) |
| [Recording fingerprint calibration](specs/audio-calibration.md) | Current |
| [Concert fingerprint validation](specs/audio-concert-validation.md) | Current |
| [Shared device and listening acceptance](validation/device-and-listening.md) | Current · Pending physical and listener evidence |
| [Spec: Settings alignment (one home for every option, no breadcrumb, one save rule, graphics card on Tools, households on one tab, one paired-devices list, one email setup, wording bugs fixed, every Settings page on a phone)](specs/archive/settings-alignment.md) | Built, awaiting your Local checks (v1, built 2026-11-20 in PRs 1220, 1222, 1224, 1225 and the Developer Tools phone PR, docs PR tuvima-docs 188; WP1 to WP8; Local checks L1 to L6 are rows in validation/batch.md) |
| [Spec: Review mock-ups of 2026-11-18 (Tools capacity, video Artwork, Activity list, group and Continue tiles, shared lookup dialog, home network)](specs/review-mockups-2026-11-18.md) | Built, awaiting your Local checks (v1, Locked 2026-11-18; PRs 1143, 1145, 1146, 1147, 1148, 1149, 1150, 1151; Local checks L1 to L7 in validation/batch.md) |
| [Tuvima Library — product overview](product/overview.md) | Current |
| [How Tuvima is built](architecture/overview.md) | Current |
| [Tuvima design system](design/design-system.md) | Current |
| [Spec template](specs/_template.md) | Current |
| [The Tuvima planning project (claude.ai)](planning-project.md) | Current |

## Specs

| Spec | Status |
|---|---|
| [World Builder, collections and the phone companion](specs/universe-detail-and-phone-companion.md) | [v19 implementation record and handoffs](specs/universe-detail-and-phone-companion.md#implementation-record-and-handoffs). Local review and Companion merged. Planned work includes [Worlds in Social](handoffs/world-social-app.md), contributor JSON and automatic Library alignment. [Social mockup](design/mockups/worlds-social/README.md) · [Community review](handoffs/world-community-review.md) · [Contributor launch and budget](handoffs/world-contributor-launch.md) · [Editor preview](design/mockups/world-builder/README.md) · [Provider handoff](handoffs/library-services-provider-access.md) |
| [Spec: View and Listen implementation plan (Documents, Photos, People, Places, galleries, playlists and shared controls)](specs/view-listen-browser.md) | Draft (v1, 2026-12-16) |
| [Settings review and server activity plan](specs/settings-and-server-activity-review.md) | Implemented (v4, 2026-12-13). Personal and household settings, live sessions, usage and performance. Field checks pending. [Guided mocks](../design/mockups/settings-and-server-activity.html) |
| [Ingestion reliability and speed across Tuvima Library and Tuvima.Wikidata](specs/ingestion-reliability-and-speed.md) | In progress (v3, 2026-12-12). Wikidata 3.14.0 published. Includes implementation models, measured lookup timings and remaining Library acceptance checks. |
| [Spec: Details page bottom (chips, Your copy row with File details panel, quiet Sources, Show missing removed, video folder dropdown)](specs/archive/details-page-bottom.md) | Built, awaiting Local checks (v4.2 revision, 2026-11-14; issues #981, #982, #984, #985, #998; amends the Locked editor and details page v4.1; mockups `design/mockups/details-page-bottom.html`) |
| [Spec: Setup, settings menu and Activity fixes (setup Continue, same-height Activity tiles, folder picker layout, red dot menus)](specs/setup-settings-activity-fixes.md) | Built, awaiting your Local checks (v1, 2026-11-17; batch rows L1 to L4; issues #1038, #1039, #1041, #1060, #1066, #1067; D1 to D11, WP1 to WP4) |
| [Spec: Details page and tile fixes (quadrant group and person tiles, Pick up tiles, Continue page, collection page, episode frames)](specs/archive/details-and-tile-fixes.md) | Built, awaiting your Local checks (PR 1093, 2026-11-17; v1, D1 to D11, WP1 to WP8; #1052 parked for a screenshot; mockups `design/mockups/details-and-tile-fixes.html`) |
| [Spec: Group pages and tiles refresh (playlists as square album tiles, playlist details with a song list, Series and collection page hero, reading order layout, Home Collections and series row, phone tile parity)](specs/archive/group-pages-and-tiles.md) | Built, awaiting your Local checks (2026-11-22; PRs 1289, 1290, 1292, 1293, 1294; issues 1247, 1251, 1252, 1254, 1260) |
| [Spec: One tile design (one tile size app-wide, no size slider, "..." always visible, no text under tiles, flush labels, no-art video tile, Home roll-up)](specs/one-tile-design.md) | In progress (built 2026-11-06, awaiting Local checks; v1, D1 to D17, WP1 to WP6; replaces the tile hover, size and caption decisions of the Home, detail page and tile spec; mockups `design/mockups/one-tile-design.html`) |
| [Spec: Home, detail page and tile redesign (bigger portrait tiles, landscape Continue, shorter hero, short menus, People)](specs/home-detail-and-tiles.md) | Built, awaiting your Local checks (v1, 2026-11-03: look, hero rotation, Continue tile, menus, detail stack, music collage slide, person kind label, and the cover-level "+" and "..." buttons; Download in the icon row moved to the native-app pass; Local checks in validation/batch.md) |
| [Spec: Collections and lists (easy builder, imported lists, lanes on Home, one tile family)](specs/archive/collections-and-lists.md) | Built, awaiting your Local checks (v3, built 2026-11-01; PRs 592 to 604, docs tuvima-docs PR 38; Local checks and open follow-ups in validation/batch.md) |
| [Spec: One Tuvima documentation hub (docs.tuvima.com: Products, Libraries, Legal; Library and Tuvima.Wikidata docs move into tuvima-docs)](specs/docs-hub.md) | Built, awaiting Local checks (v2; hub live at docs.tuvima.com, Library re-pointed 2026-10-28; checks L1-L3 in validation/batch.md) |
| [Spec: Links to outside sources (TheTVDB links, linked people, person-page links)](specs/outside-source-links.md) | In progress (2026-10-28; cloud build done, WP1 live-address check parked as Local checks) |
| [Spec: One shared look for pages (tabs, cards, filter bar, pills; F76, F84)](specs/one-shared-look.md) | Built, awaiting your Local checks (v1, built 2026-10-29; packets 1-5: one flat tab, equal-height cards, one amber badge, paging only above 24, shared by Plugins, Integrations, Libraries; checks in [the batch list](validation/batch.md); add-folder flow is a separate spec) |
| [Spec: Plugins and Integrations screens (one look, Upload plugin, new-integration wizard)](specs/plugins-and-integrations-screens.md) | Built, awaiting your Local checks (v2, 2026-10-27; PRs #458, #459, #461, #463, #464, #466; community plugins, directory installs and code-running uploads stay parked) |
| [Spec: Plugins and Integrations screens v3 (providers as tiles, own pages, list view, one shared look)](specs/archive/plugins-and-integrations-screens-v3.md) | Built, awaiting your Local checks (v3, 2026-10-30; PR #553, docs tuvima-docs #26) |
| [Spec: Settings and first-run setup, simplified (three groups, one job per page, Advanced last)](specs/archive/settings-and-setup-simplified.md) | Built, awaiting Local checks (v1, archived 2026-11-01; D1 to D20, WP1 to WP15 in four waves; mockups in design/mockups/settings-and-setup-simplified.html and https://claude.ai/artifact/4p3Af5hNcgH3tSBoNDamMW; built in PRs 613, 614, 616, 618 to 622 and tuvima-docs; Local checks L1 to L10 are rows in validation/batch.md; folds in local-check-2026-11-01 items 1, 2, 3, 5 to 9, 20, 21) |
| [Spec: Plugins and Integrations screens v4 (dumb plugins: status dot, one button, three categories, Needs Local AI, removal safety, no-source import hold)](specs/plugins-and-integrations-screens-v4.md) | Built, awaiting your Local checks (v4, 2026-11-01; D29 to D42, WP14 to WP21; mockups https://claude.ai/artifact/5X8AkwbXFzX4vfXDhhYavh) |
| [Spec: Plugins and Integrations screens v5 (every plugin page drawn from the plugin's JSON, gear and tick tiles, plugin file editor, Restore official plugins, timeline Activity)](specs/plugins-and-integrations-screens-v5.md) | Built, awaiting your Local checks (v5, 2026-11-03; D43 to D59, WP22 to WP31; mockups `design/mockups/plugins-v5.html`) |
| [Spec: Plugin and Integration pages v6 (one page frame, Connect dialog, calm tiles with larger icons, File tab and editor window, Integrations in the same look)](specs/plugins-and-integrations-screens-v6.md) | Built, awaiting your Local checks (v6, 2026-11-04; D60 to D72, WP32 to WP41; mockups `design/mockups/plugins-and-integrations-v6.html`) |
| [Spec: Plugin architecture (audience, libraries, Vault rule, dependencies, clean removal, display slots, per-profile connections, one pass over every plugin)](specs/plugin-architecture.md) | Built, awaiting Local checks (v1, locked 2026-10-27; PA1-PA7 built and merged; left over: per-profile Plugin actions switches, the Comskip source check, the chapter-name detector; community plugins stay parked) |
| [Spec: Music player, queue, lyrics and Songs list (song lengths, queue layout, lyrics origin and lookup, plugin audience)](specs/music-player-and-queue.md) | Built, awaiting your Local checks (v2; built 2026-10-28; checks in [the batch list](validation/batch.md); Songs list header sort menu and filter button not built, see the batch row) |
| [Spec: Book reader pictures load reliably (new reader becomes the only reader)](specs/book-reader-images.md) | In progress (v1, 2026-10-27; built in the cloud, awaiting Local checks L1 iPhone and L2 real books in `validation/batch.md`) |
| [Spec: Developer tools as one family (Local AI, Plugins, Integrations, Developer Tools)](specs/developer-tools.md) | Built, awaiting your Local checks (v3; all waves built 2026-10-21; WP8 waits for the first community plugin; checks in [the batch list](validation/batch.md); handoff: [waves 4–8](handoffs/2026-10-20-developer-tools-waves-4-to-8.md)) |
| [Spec: Universes (page, Series grouping, companion, clean-up)](specs/universe.md) | In progress (v4; U-WP0 to U-WP3 built 2026-10-19; U-WP3b, U-WP4 to U-WP8, U-WP9 part 1, U-WP10 to U-WP12 built 2026-10-20, and U-WP9 part 2, U-WP13 (Dashboard) and U-WP14 built 2026-10-21, awaiting Local checks; rest in the [2026-10-20 Universes handoff](handoffs/2026-10-20-universe-remaining.md)) |
| [Spec: Universes v6 (one Series across books and audiobooks, films from two, show joins its books' Universe)](specs/universe-v6-shared-series.md) | Locked 2026-11-25 (built 2026-11-24 per decisions 227A and 228A, PR 1383; awaiting Local checks) |
| [Spec: Universe contents (seven kinds, pictures and logos, Timeline)](specs/universe-contents.md) | In progress (v2): contents rails, Timeline, thing page, related things, belongs-to/hide and Species fetch settings built; adding and deleting hand-added things waits for the editor overhaul, real Wikidata results are Local checks |
| [Spec: Universe entry points (galaxy icon on titles, one-Series Universes, Collections row)](specs/universe-entry-points.md) | In progress (built 2026-11-04: icon, one-Series Universes, Collections row; awaiting Local checks; helper-app button and tile-menu item still to do) |
| [Spec: One look for the whole app (look pass: dialogs, buttons, menus, tiles, icon colors, central rules, clean-up)](specs/look-pass.md) | Superseded by Look v3 (2026-11-04 v1; WP1-5 merged, the rest folded into Look v3, built 2026-11-07) |
| [Spec: One look, version 2 (near-black surfaces app-wide, type, icon, chip, tab and phone-sheet standards, one tooltip)](specs/look-pass-v2.md) | Superseded by Look v3 (v1, 2026-11-06; Look v3 owns all shared styling, built 2026-11-07) |
| [Look pass v2: who owns what (ownership map for the shared look)](specs/look-pass-v2-ownership.md) | Superseded by Look v3 where they conflict (v1, 2026-11-06) |
| [Spec: Look v3, one coherent UI system (colour roles, one Settings page, one UI font, tooltips with a reason, icon, window and alignment rules)](specs/look-pass-v3.md) | Built, awaiting your Local checks (v1.3, merged 2026-11-07 in PRs 764 to 776; Local checks "Look v3 L1" to "L8" in `validation/batch.md`; amends Look v2 D1/A7/A11, extends Settings D19 to no redirects anywhere; WP0 to WP14; mockups `design/mockups/look-pass-v3/`; cleanup audit `design/look-pass-v3-cleanup-audit.md`) |
| [Spec: Look v3.2, phone and tablet standards (device sizes, 48 px touch area, automatic phone check, two-layer phone header, one shelf header and action row, sheets by default, one tokens file for web, Android and iOS, Settings admin on phones)](specs/archive/look-pass-v3-2-phone-and-tablet-standards.md) | Built, awaiting your Local checks (v1, locked 2026-11-20; WP1 to WP6 merged in PRs 1219, 1221 and the Settings-on-phone PR; checks L1 to L8 are in validation/batch.md) |
| [Spec: Look v3.1, shared controls and one type scale (dropdown lists, dialogs, tab rows, menus, the floating details window, tooltips on top, whole-app colors, text sizes, phone equal to desktop)](specs/archive/look-pass-v3-1-controls-and-type.md) | Built, awaiting your Local checks (built 2026-11-12, PRs 917, 921, 933, 937 and 954, docs tuvima-docs PR 133; Local checks "Look v3.1" L1 to L8 in validation/batch.md, Review issue 943; Locked v1, Shy 2026-11-12; issues 900, 901, 896, 875, 859, 903 and the text sizes from 870; WP1 to WP11 in 5 waves; [mockups](design/mockups/look-pass-v3-1/look-v3-1-mockups.html); the shared form row and the editor's own screens belong to Universal editor v6) |
| [Spec: View folders behave like every other library row (rows by kind, Edit button, optional friendly name, Read-only or Managed on add, Folders filter, uploads need a Managed folder; issue #680)](specs/archive/view-folders-in-libraries.md) | Built, awaiting your Local checks (v4; built 2026-11-10 in the cloud; checks in `validation/batch.md`) |
| [Spec: Editor v6, Match view and aligned rows (amends v5 and v3.1)](specs/archive/universal-editor-v6-match-and-aligned-rows.md) | Built, awaiting your Local checks (v1, locked by Shy 2026-11-12, built 2026-11-12 in PRs 915 to 951; Local checks "Editor v6 L1 to L14" in `validation/batch.md`; issues 870, 871, 876, 877, 878, 879, the editor part of 881 and the alignment part of 899; WP1 to WP17 in 9 waves; [mockups](design/mockups/editor-v6/editor-v6-mockups.html)) | Match redrawn (one-line header, source selector, one search row, your-file bar, results and card with compare table); one shared form row; ISBN search; a series change moves the file in Managed folders; the whole editor on phones and tablets |
| [Spec: Editor v7, one header, a plain Match view, artwork that applies at once (amends v6, v5, v2)](specs/archive/universal-editor-v7-bug-review.md) | Built, awaiting your Local checks (v1, Shy 2026-11-14; issues 989 to 995; mockups in `design/mockups/editor-v7/`) |
| [Spec: Editor v8, a match badge, a simpler Artwork tab, editable collections (amends v7, v6, v5)](specs/archive/universal-editor-v8-badge-artwork-collections.md) | Built, awaiting your Local checks (v1, built 2026-11-17; checks L1 to L6 in validation/batch.md; Shy 2026-11-17; issues 1045 to 1048, 1062, 1064, 1065; mockups in `design/mockups/editor-v8/`) |
| [Spec: Editor v9, correct who a title's cast and crew point to (People tab, Change person from the cast tile, only that title changes; issue #1244; mockups `design/mockups/editor-v9/`)](specs/universal-editor-v9-cast-match.md) | Locked (v1, Shy 2026-11-22; all questions Q120 to Q125 answered as recommended; not yet built) |
| [Spec: Editor v9 version 2, People inside Match (no tile door, titles with no Wikidata page, Wikidata and Wikipedia links; issue #1244; amends v1; mockups `design/mockups/editor-v9/people-in-match.html`)](specs/universal-editor-v9-cast-match-v2.md) | Locked (v2, Shy 2026-11-22; not yet built) |
| [Spec: Profile and Household (My profile one press from your picture with Preferences as a tab; Manage Profiles becomes Household; questions 220 to 224; mockups `design/mockups/profile-and-household.html`)](specs/archive/profile-and-household.md) | Built, awaiting your Local checks (v1, 2026-11-24; branch claude/project-thread-v6hyzh; eight checks L1 to L8 in validation/batch.md) |
| [Spec: Film cuts and qualities as Editions of one film (decision 231A; issue #1362)](specs/film-cuts-as-editions.md) | Locked (v1, 2026-11-25; built and merged in PR 1380, awaiting your Local check in validation/batch.md) |
| [Spec: Look up people as a group (background cast, crew, author and artist work done once per show, album or Series, bundled Wikidata questions, each person saved once; no screen changes; issue #1360)](specs/look-up-people-as-a-group.md) | Locked (v1.1, Shy 2026-11-29; not yet built) |
| [Spec: Engine and Dashboard health pass (stuck background work recovers, unused Engine code, tables, messages and actions removed, shared Dashboard parts cataloged and trimmed, Engine logic moved out of the shell module into the Application module; 30 packets in 6 waves; validation gates and a final verification run; lists in `specs/engine-and-dashboard-health-pass-lists/`)](specs/engine-and-dashboard-health-pass.md) | In progress (v2 Locked by Shy 2026-11-29; v3 adds three small items approved by Shy 2026-11-30; waves 1 to 3 merged 2026-11-30, wave 4 next) |
| [Spec: Safe intake and recovery (an interrupted Import move finishes without removing anything unchecked; a moved file keeps its record; an offline drive changes nothing; changed and held files are picked up by themselves; Activity tells waiting from failed; no screen changes)](specs/archive/safe-intake-and-recovery.md) | Built, awaiting your Local checks (v1, Shy 2026-11-29; WP1 to WP5; Local checks L1 to L4 are rows in validation/batch.md) |
| [Spec: NFO IDs as match evidence (Movies and TV read the TMDB, TheTVDB and IMDb IDs in NFO files like an ID in a folder name; IDs only; no screens)](specs/archive/nfo-ids-as-match-evidence.md) | Built, awaiting your Local checks (v1, built 2026-11-28; checks in [the batch list](validation/batch.md)) |
| [Spec: Write NFO files (one switch per Movies or TV library, off by default; only in folders Library may change; never over another app's NFO; mockups `design/mockups/write-nfo-files.html`)](specs/archive/write-nfo-files.md) | Built, awaiting your Local checks (v1, built 2026-11-28; checks in [the batch list](validation/batch.md)) |
| [Spec: Honest waiting messages (empty Home, Watch, Read and Listen state the real reason and the fix; unfinished setup says scanning is on hold; mockup screen 7 of `design/mockups/profile-and-household.html`)](specs/honest-waiting-messages.md) | Built, awaiting your Local checks (v1, 2026-11-24; branch claude/project-thread-tjqn35; seven checks L1 to L7 in validation/batch.md) |
| [Spec: Live TV and DVR (network and USB tuners, IPTV playlists and guide files, optional VPN per source, free guide first, recordings become TV; phone and TV parity)](specs/live-tv-and-dvr.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: Watch Together (shared sessions at home and away for people with a profile on the same server; no chat; anyone may pause)](specs/watch-together.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: Automatic mobile versions of films (a Mobile copy of every film made automatically after the computer is measured, optional High copy for 4K, kept beside the film in managed folders, active hours and pause, clean-up with warnings, device-aware streaming; mock-ups `design/mockups/mobile-versions-of-films.html`)](specs/mobile-versions-of-films.md) | Locked 2026-12-02 (version 13); built in PRs 1565 to 1572 and the follow-up wave, awaiting your Local checks (batch list). Editor tab list note: a film's editor also has a Versions tab after History (root `CLAUDE.md` "Never" 1 updated); the editor specs that name the tab list (v4, v4.1, v5, v6, v8) are left untouched, so read their tab lists with this tab added |
| [Spec: Tools become a tab of System (Tools sit beside Health; one This computer card with one test button, Programs and Features sections, one Check again, same in setup; Restore official plugins moves to Plugins; Mobile versions settings stay at Playback > Mobile versions; mock-ups `design/mockups/tools-review.html`)](specs/archive/system-tools-tab.md) | Built 2026-12-02, awaiting Local checks (batch.md) |
| [Spec: Watch Together version 2 (announcements to Discord and webhooks now; chat and reactions powered by Tuvima Social later; Tuvima ID accounts link by verified email; direct connections only; adds to version 1; mock-ups `design/mockups/watch-together-chat-and-reactions.html`)](specs/watch-together-v2.md) | Built, awaiting Local checks (v2, Shy 2026-12-01); Version 3 below amends it |
| [Spec: Watch Together version 3 (chat through Tuvima ID and Tuvima Social as agreed with the Tuvima team; kids chat when a parent allows; amends version 2)](specs/watch-together-v3.md) | Locked (v3, Shy 2026-12-02) |
| [Spec: Watch Together version 4 (chat as built by Tuvima Social: chat pass, seat tickets, one seat per profile, away-ready fix; amends version 3)](specs/watch-together-v4.md) | In progress (v4, Locked by Shy 2026-12-05) |
| [Tuvima+ implementation review](handoffs/2026-12-18-tuvima-plus-review.md) | Proposed. Verify plan access, linked servers and restoration on a replacement machine. |
| [Watch Together chat moderation](handoffs/2026-12-09-tuvima-self-policed-chat.md) | The [current contract](contracts/self-hosted-apps-contract.md) supersedes reporting and retention in earlier chat specs. Only the server owner moderates. |
| [Spec: Watch Together version 5 (chat in the Android, Apple and TV web apps with native sessions first; privacy card kept once per profile on the Engine; chat only with an eligible Tuvima+ plan and a Tuvima ID sign-in; amends version 4)](specs/archive/watch-together-v5.md) | Built (v5, Locked by Shy 2026-12-10; wave 1 built) |
| [Spec: Away connection through Tuvima ID, feasibility test](specs/away-connection-spike.md) | Locked (v1, Shy 2026-12-02) |
| [Spec: Away connection by open port and Tuvima address (port first; WebRTC parked)](specs/away-connection-port-first.md) | Built, awaiting Local checks (v2 amendments C1 to C9; Locked v1 Shy 2026-12-03; WP1 and WP3 delivered by the spec below; WP2, WP4 to WP7 built against a fake Tuvima ID and switch on when Tuvima's wave 4 ships; Shy reviews WP1, WP2, WP5) |
| [Spec: Built-in HTTPS and router door](specs/built-in-https-and-router-door.md) | Built, awaiting Local checks (v2; was Locked v1, Shy 2026-12-03; WP1 to WP4; first half of port first; Tuvima provides the certificate, so owners get the secure connection when the away spec ships; Shy reviews before merge) |
| [Spec: Tuvima Cloud backup (sealed backups for eligible Tuvima+ members; setup Restore offers local or Tuvima Cloud; mock-up `design/mockups/tuvima-cloud-backup.html`)](specs/tuvima-cloud-backup.md) | Locked (v1, Shy 2026-12-02); built 2026-12-03 against a stand-in store, awaiting your Local checks |
| [Handoff: Tuvima Cloud backup, asks for the Tuvima ID team](handoffs/2026-12-02-tuvima-cloud-backup.md) | Ready to send (2026-12-02) |
| [Handoff: Tuvima certificates for the Library address, asks for the Tuvima ID team](handoffs/2026-12-03-tuvima-certificates.md) | Ready to send (2026-12-03) |
| [Handoff: Library's follow-up to the Tuvima ID / Social team's answers (random hidden server address)](handoffs/2026-12-02-library-reply-to-tuvima-answers.md) | Ready to send (2026-12-02) |
| [Spec: Player conveniences (per-show language, subtitle style and timing, auto-skip, skip lengths, track names, external audio)](specs/player-conveniences.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: Music: similar songs and radio (local similarity, endless radio, multiple artists, CUE sheets, optional internet radio)](specs/music-similar-songs-and-radio.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: Small extras (household messages, expiring share link, theme music, weekly digest, app icon)](specs/small-extras.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: TV speed budget and remote navigation (a launch gate on the weakest and typical TVs; one set of remote rules)](specs/tv-speed-and-remote-navigation.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: HDR and surround (device plays HDR; Engine converts only when needed; surround kept; frame-rate matching)](specs/hdr-and-surround.md) | Built, awaiting Local checks (v1, Shy 2026-12-01; build after the finishing cycle) |
| [Spec: Editor v5, header navigation and supporting files (amends v4 and v4.1)](specs/archive/universal-editor-v5-header-navigation-and-supporting-files.md) | Built, awaiting your Local checks (v1, locked 2026-11-07, built 2026-11-10; mockups `design/mockups/editor-v5/`; Local checks in `validation/batch.md`) | Header with home, Season and item dropdowns; supporting files (group, role, placement); two-sided Match (providers or Wikidata); group editing; administrator Bookmarks tab; shared browser frame with the folder picker; cleaning rules in config |
| [Spec: Needs Review shows books missing canonical information, with a filter (replaces D10 for books and audiobooks)](specs/needs-review-canonical-filter.md) | In progress (Shy decision 2026-11-24) |
| [Spec: Needs Review redesign (four plain groups, choices in the row, one row per show or album, tick boxes, full phone parity)](specs/archive/needs-review-redesign.md) | Built, awaiting your Local checks (v1, locked and built 2026-11-12; PRs 918, 924, 938, docs tuvima-docs PR 131; Local checks L1 to L7 in [validation/batch.md](validation/batch.md); comparison notes in [validation/needs-review-comparison.md](validation/needs-review-comparison.md); mockups in [design/mockups](design/mockups/needs-review-redesign.html)) |
| [Spec: Editor and details page revision (v4.1; amends Universal editor v4)](specs/universal-editor-v4-1-details-page.md) | Locked (v1, 2026-11-06; mockups `design/mockups/editor-details-revision/`) |
| [Spec: Photos, videos and documents editor (one editor for View)](specs/photos-documents-editor.md) | Built, awaiting Local checks (v1, 2026-11-04; cloud build merged; Local checks in the batch list) | Photos, videos, documents and galleries use the v4 editor; group editing, Galleries field, read-only viewer panel, instant delete |
| [Spec: Details overlay and page-based Editing Mode](specs/details-overlay-and-edit-mode.md) | Built, superseded by the universal editor (v2): Waves 1–5 merged; WP8 dropped by Shy 2026-11-10 |
| [Spec: Universal editor v4 (the editor overhaul)](specs/universal-editor-v4.md) | Built, awaiting your Local checks (Locked 2026-11-04; WP1 to WP13 built and reviewed; Local checks L1 to L6 and the mockup comparison pending) | Rail of dropdowns, Contents, Quick Facts, new Artwork and Match, "What is this file?", instant delete, Universes; fixes Edit opening the wrong title |
| [Spec: Universal editor v3 (the pop-over editor returns)](specs/universal-editor-v3.md) | Built, partly superseded by Editor v5 (Locked 2026-11-03; WP1-4, 6, 7 built; WP5 dropped by Shy 2026-11-10 because the bar, pencils and edit mode are gone; header navigation replaced the family tree; WP7 one Needs Review list awaiting Local checks) | Pop-over opens at once from Edit anywhere; family tree; re-match; Needs Review decision |
| [Spec: Universal editor v3.1 (video series, order and rename-to-order)](specs/universal-editor-v3-1-video-series-and-order.md) | Built, awaiting Local checks (Locked 2026-11-03; drag and drop, sections, sort, marks, multi-select in scope) | Puts series, order and optional rename back into the pop-over's Match tool |
| [Spec: First-run setup rework (Welcome, step order, Libraries table, compact picker, metadata tiles)](specs/first-run-setup-rework.md) | Built, awaiting Local checks (2026-11-03, v1; D1 to D11, WP1 to WP7 in four waves; mockups in design/mockups/first-run-setup-rework.html; replaces the setup area cards of the simplified-settings spec) | Intro with tagline, Vault before Libraries, one Libraries table shared with Settings, four-step Add library, instant folder picker with a check after add, equal metadata tiles, one test-then-save key dialog, launch splash |
| [Spec: Documents in View (no Shared Inbox, books stay books)](specs/archive/documents-in-view.md) | Built (2026-11-03, v1; WP1 and WP2 merged; awaiting Local checks L1 and L2 in the batch list; mockup `design/mockups/documents-in-view.html`) |
| [Spec: Universal editor v2 (the editor window)](specs/archive/universal-editor-v2.md) | Built, awaiting Local checks (v2, Locked 2026-10-30, waves 1-5 merged; some items not built, listed in validation/batch.md; replaces v1 after Shy's review: Editor window, Show › Season › Episode matching, TV saves that show on the page; mockups in design/mockups/universal-editor-v2/) |
| [Spec: Universal editor (Details, Artwork, Match)](specs/universal-editor.md) | Superseded by v2 (2026-10-30); was: Built, awaiting your Local checks (v1, Waves 1-7 merged by 2026-10-28; open: item switching in the bar (D7) and the Universe explorer's old editor; replaces the Editing Mode banner, pop-up editors and track multi-select) |
| [Spec: One look for the whole app (popups, menus, lists, icons, profile pictures)](specs/archive/one-look-shared-styles.md) | Built (v2, archived 2026-10-28; awaiting Local checks L1-L6) |
| [Spec: PDF and comic reader (one page reader for CBZ, CBR, CB7 and PDF with the book reader's top line and panels: layouts, zoom, right to left, page slider, Pages grid, PDF search and contents, saved page, Next issue, page bookmarks; finishes Global bookmarks stage 3)](specs/archive/pdf-and-comic-reader.md) | Built, awaiting your Local checks (v2, locked and built 2026-11-10; WP1 to WP10 in seven waves; mockups in [design/mockups](design/mockups/pdf-comic-reader.html); Local checks L1 to L10 in [validation/batch.md](validation/batch.md); docs tuvima-docs PR 115) |
| [Spec: Music player and Listen fixes (lyrics that are found, the player bar in front of an open details window and the same height as the video bar, Now playing to the mock, column resize, Add to playlist and drag to a playlist, Favorites as a playlist, selecting several songs on a phone)](specs/archive/music-player-and-listen-fixes.md) | Built, awaiting your Local checks (v1, built 2026-11-12; PRs 914 and 940; issues 886, 887, 893, 894, 895; Local checks L1 to L7 in the batch list) |
| [Spec: Listen playlists (a Playlists page of tiles, one add picker, playlist header and menu, Sort, touch reorder, Save queue as playlist)](specs/archive/listen-playlists.md) | Built, awaiting your Local checks (v1, built 2026-11-19; issues 1200 to 1205; Local checks L1 to L5 in the batch list) |
| [Spec: One song table and one reader frame (one shared table for Songs, Albums, album pages and playlists; one shared frame for the book, PDF and comic readers with Close at the top right; phone song lists as plain Apple Music style lists with search, sort and filter in the header)](specs/archive/music-table-and-reader-frame.md) | Built, awaiting your Local checks (v8, built 2026-11-11; PRs 840 to 851; Local checks L1 to L7 in validation/batch.md; mockups in [design/mockups](design/mockups/music-table-and-reader-frame.html)) |
| [Spec: My List (My Library and My List become one personal page called My List: Continue, then the saved covers with kind chips, Sort, Select and Remove finished with Undo; one plus and tick button on every title; a My List row on Home; phone equal to desktop)](specs/archive/my-list.md) | Built, awaiting your Local checks (v2, built 2026-11-12; PR 925, docs tuvima-docs PR 129; Local checks L1 to L8 in [validation/batch.md](validation/batch.md); mockups in [design/mockups](design/mockups/my-list.html)) |
| [Spec: Global bookmarks (promote in the player, Find bookmarks with side-by-side compare, every media type, closeness in config/bookmarks.json)](specs/global-bookmarks.md) | In progress (v4, 2026-11-03; stages 1 and 2 built; stage 3 PDFs and comics built with the PDF and comic reader, 2026-11-10); mockups in [design/mockups](design/mockups/global-bookmarks.html); supersedes bookmark packs (Videos D46) and changes player ticks and Share/Export wording |
| [Spec: Video player controls and bookmarks (control bar like the reference, one-click bookmarks with bubbles on the rail, Subtitles & Audio panel; fixes for personal bookmarks and the Speed panel)](specs/video-player-controls-and-bookmarks.md) | Built, awaiting Local checks (v2, 2026-10-30; PRs #555, #557); mockups in [design/mockups](design/mockups/video-player-controls-and-bookmarks.html) |
| [Spec: Player controls v3 (bigger controls, one gear Settings menu, vertical volume, per-media control sets, Mine/Global bookmark filter)](specs/player-controls-v3.md) | Built, awaiting Local checks (2026-11-03) |
| [Spec: Video player follow-ups (bigger control row, portrait movie cover, paused rating, bookmark dots on the timeline, vertical volume, one-line Audio & subtitles rows, subtitle style tiles, Find subtitles list with plain reasons, Playback information with Copy details)](specs/archive/video-player-followups.md) | Built, awaiting your Local checks (v1, built 2026-11-12; issues 882, 883, 884, 888; checks in [the batch list](validation/batch.md)); mockups in [design/mockups/video-player-followups.html](design/mockups/video-player-followups.html) |
| [Spec: Unified player (one bar, hover, panels, volume, chapter selector, paused details, Now Playing page and subtitle style for video, audiobook and music)](specs/archive/unified-player.md) | Superseded by Unified player v2 (2026-11-07); archived with it |
| [Spec: Unified player v2 (one player system for music, audiobooks, TV and movies: three-zone bar, one panel system, Audio & subtitles, Playback settings and Speed, Sleep timer, Lyrics, Queue, Episodes, Chapters, Everyone | Mine bookmarks with frames, scrub previews, Now playing, video overlay, phone, lock screen, Play on another device, TV and car player contract)](specs/archive/unified-player-v2.md) | Built, awaiting your Local checks (2026-11-07; PRs 766 to 796; Local checks L1 to L14 in validation/batch.md); mockups in [design/mockups](design/mockups/unified-player-v2.html); supersedes Unified player v1 and amends Player controls v3, Video player v2, Music player v2 and Global bookmarks v4 where stated |
| [Spec: Videos in Watch and the Vault](specs/videos.md) | Built (v31; Waves 1 to 3 merged 2026-10-22, Vault in #374; awaiting Local checks in `validation/batch.md`). Open follow-ups: Vault tile in the Add folder wizard (library setup WP6), per-section Vault permissions and a Vault per media type (D54), PHASH licence check, StashDB terms check (D55d). Stays here until they are done. |
| [Spec: First-run setup, redesigned (seven honest steps, one shared UI)](specs/archive/first-run-setup-flow.md) | Built, awaiting your Local checks (PRs 562, 563; v3: seven steps matching the Engine's list, inline sign-in, a Tools step reusing the Settings tool rows, Libraries, Vault and Metadata steps from the shared Libraries table and plugin cards with a Cards / List switch, an All set summary). v2 (setup hand-off, honest tools summary, calm AI log; bugs F1, F2, F5) Built, awaiting your Local checks |
| [Spec: Simpler access (areas, ratings, untick a library, folder checkbox)](specs/simpler-access.md) | Built, awaiting your Local checks (v5, 2026-10-29, revised by Library access v3; v4 added Selected profiles WP7; v3 packets all merged; access now on profiles per Users, profiles and households) |
| [Spec: Home page redesign (hero, pick-up row, Recently Added, hover, details opening)](specs/archive/home-page-redesign.md) | Built (v1, archived 2026-10-28; awaiting Local checks L1-L9) |
| [Spec: TV artwork, cast and matching](specs/tv-artwork-cast-and-matching.md) | In progress (v1; WP1, WP4, WP5 built; WP2, WP3, WP6 parked until Local check L1 is run) |
| [Spec: TV episode stand-in pictures](specs/archive/tv-episode-stand-in-pictures.md) | Built, awaiting your Local checks (v1, 2026-11-03; TheTVDB only, marked show-backdrop stand-in where an episode has no still, retried every 90 days; Local checks in validation/batch.md; docs in tuvima-docs architecture/artwork) |
| [Spec: Vault sections and Move to Vault](specs/vault-sections-and-move.md) | Built, awaiting your Local checks (v6, 2026-10-29: a PIN is strongly suggested, never required (D44); v5; folder-level moves, see batch.md) |
| [Spec: Delete a show, season, album or Series, and the Recycle bin](specs/archive/delete-groups.md) | Built, awaiting your Local checks (v7; photo grid D16 dropped) |
| [Spec: Safer deleting in View](specs/archive/safer-deleting-in-view.md) | Built, awaiting your Local checks (v2, archived 2026-10-30; tuvima-docs companion PR) |
| [Spec: Simpler library setup (Watch, Listen, Read, View, Vault)](specs/library-setup-groups.md) | Built, awaiting your Local checks (v33, 2026-10-27, partly superseded by Library pages; every packet merged, WP7b-3 and WP10 last) |
| [Spec: Library and folder management pages (one Libraries experience)](specs/library-pages.md) | Built, awaiting your Local checks (v15, 2026-10-29, revised by Library access v3 (no Access tab); v14, 2026-10-27; replaces the front-door cards, three-step Add folder wizard and Vault card of the library setup spec; docs written; follow-ups listed at the end of the spec) |
| [Spec: Simpler library access, Plex style (ticks on the person, Kid's profile, no per-library access)](specs/library-access.md) | Built, awaiting your Local checks (v3, 2026-10-29: Vault is a fifth area, Adult content only there; LA1 to LA6 built, Local checks L1 to L6 in the batch). Revises Simpler access, Library pages and Users, profiles and households; removes export and import of people (F82, F83). |
| [Spec: Away-from-home access (guided Remote access, Tailscale, own domain, friends through the native apps)](specs/remote-access.md) | Built, awaiting your Local checks (v1, 2026-11-20; D1 to D16, WP1 to WP8 incl. detailed public docs; mockups in design/mockups/remote-access/mockups.html; Local checks in the spec) |
| [Spec: Find another, clearer lyrics and subtitle results](specs/archive/find-another-results-v2.md) | Built, awaiting your Local checks (v1, 2026-11-21; D1 to D12, WP1 to WP6; list plus words pane on desktop, tablet and TV, no album art or source name) |
| [Spec: Find another on TV](specs/archive/find-another-on-tv.md) | Built, awaiting Local checks (v1, 2026-11-22; Find subtitles and Find lyrics on the TV web app, Android TV, Roku and the Android phone app, a small Audio & subtitles panel and a TV Lyrics panel, shared Apple groundwork with no screens; WP1 to WP8) |
| [Spec: Away-from-home access (guided Remote access, Tailscale, own domain, friends through the native apps)](specs/remote-access.md) | Locked (v1, 2026-11-20; D1 to D16, WP1 to WP8 incl. detailed public docs; mockups in design/mockups/remote-access/mockups.html; Local checks in the spec) |
| [Spec: Native apps (TVs, phones and tablets, cars)](specs/native-apps.md) | In progress (v1, 2026-11-22; Waves 0 to 4 built (WP1 to WP13, WP17 to WP19); Apple (WP14 to WP16) waits on the Mac decision and Android store submission waits on Shy; D1 to D21, WP1 to WP17 in six waves; Local checks L1 to L11 in the spec) |
| [Spec: iPhone, iPad, CarPlay and Apple TV apps](specs/ios-apps.md) | Built, awaiting Local checks (2026-11-29; v2, Locked 2026-11-28; revises native-apps wave 5; WP-A1 to WP-A8; mock-up `design/mockups/ios-differences.html`; Local checks L1 to L4) |
| [Apple: TestFlight and App Store, by-hand steps](validation/native-apple-testflight-2026-11.md) | Current (2026-11-29; WP-A8; waits on the account conversion) |
| [Apple: App Store listing text and privacy answers](validation/native-apple-store-listing-2026-11.md) | Current (2026-11-29; text ready, not entered) |
| [Spec: Sign in to Library with Tuvima ID (premium tier)](specs/tuvima-id-sign-in.md) | Built, awaiting your Local checks (WP1 to WP6; WP7 later; Local checks in [the batch list](validation/batch.md); v3, 2026-12-02 amendments from the Tuvima team's reply; v2 2026-11-20; D1 to D11, WP1 to WP7; built disabled "Coming soon" until Tuvima ID is ready; includes hand-off for the Tuvima ID team) |
| [Spec: Notifications and delivery (mail server form, add-a-channel, push, Discord, webhooks)](specs/notifications-and-delivery.md) | Built, awaiting your Local checks (v1, 2026-11-20; WP1 to WP6, listed in validation/batch.md; mockups in design/mockups/notifications-and-delivery.html; Local checks in the spec) |
| [Spec: Library setup and add-folder flow](specs/library-setup-add-folder.md) | In progress (v2, 2026-10-29; packets 7 to 10 Built, awaiting Local checks; packet 6 waits on a local check). v1 Built, awaiting Local checks. v2 adds View and an optional Vault step (PIN strongly suggested, never required; Vault hidden from the menu until turned on; no default access for new profiles) to first-run setup; needs a matching new version of Vault sections D25. |
| [Spec: Libraries redesign (two-pane Libraries, honest status, one folder pop-up)](specs/libraries-redesign.md) | Built, awaiting your Local checks (v1, 2026-10-30; mockups in design/mockups/libraries-redesign.html). Persistent rail of areas and libraries, one table grouped by area, Unidentified files tab, Advanced removed, Add library in two steps with the folder pop-up as step 2, View as a fourth tab, faster picker, setup mode; library access becomes on/off per household (Library access v4 note). Supersedes parts of Library pages v15 and Library setup and add-folder v2. |
| [Spec: Libraries page v2 and the folder picker](specs/libraries-and-folder-picker.md) | Built, awaiting your Local checks (v2, PR #669; mockups in design/mockups/libraries-and-folder-picker.html). Area chips (replace libraries-redesign D2), collection card, folder count and Edit with folders, wide plain folder picker that checks only on choose, Photos and Videos as one View choice, Import folder as a pinned row, setup polish and Region removed, Home chips. |
| [Spec: Library activity](specs/library-activity.md) | Built (v3, 2026-11-14, awaiting Local checks L10 to L16: Activity page cleanup for issues 862, 863, 864, 866, 868 and 880: one need-review number, one rule for working, one batch per import, chips narrow the whole page, slimmer card and batch rows, Working now fits the width, phone equals desktop). Versions 1 and 2 are built and await Local checks (v2, 2026-11-10: simple card with the ring, truthful percent, one-row Working now, one entry per scan, first-import rule, stuck files; v1 2026-11-06; mockups in design/mockups/library-activity.html). One administrator-only Activity page: Working now (progress card, tiles, Background line) over a vertical History timeline of recorded runs with collapsible months, in-place batches stacked by show, album and folder, instant search, and the rule that "New" never marks a library's first import. Photos, videos and documents stay out. |
| [Spec: Playing now and General tabs (Server > General becomes General, Notifications, Library activity and Playing now; live list of everyone's playback and encodes with Stop and automatic stop after leaving; Right now snapshot; Libraries becomes manage-only)](specs/playing-now-and-general-tabs.md) | Built, awaiting your Local checks (v1, 2026-11-14); issue 1005; Playback path merged first |
| [Spec: Jump anywhere in a film that is being converted (a jump or resume past the prepared part restarts the conversion at that point; full length shown from the start)](specs/archive/seek-past-prepared-stream.md) | Built (v1, 2026-11-19); issue 1053; awaiting Local checks (batch.md) |
| [Spec: Playback path (play directly, repackage, convert sound only, then encode the picture on the graphics card first; measured player abilities, hardware check in setup, Video quality and devices options in every app)](specs/playback-path.md) | Built 2026-11-14, awaiting Local checks (batch.md rows Playback path L1 to L12); issue 1004 |
| [Spec: Libraries v3, fixed names and one folder picker](specs/libraries-fixed-names.md) | Built, awaiting your Local checks (v3, mockups in design/mockups/libraries-fixed-names.html; WP9 tooltips and pop-ups ride with the local-check fix build). Library names fixed by kind, folders get a default friendly name (Folders filter with 2+), Read-only/Managed labels and choice, switch to Managed from Edit, one fixed-size folder picker, three-step Add library with square tiles and hover cards, Libraries page left panel removed. |
| [Spec: Setup and Libraries fixes (local check 2026-11-11)](specs/setup-and-libraries-fixes.md) | Built, awaiting Local checks (v1, locked 2026-11-11, built 2026-11-12, L1 to L8 in the batch list; mockups in design/mockups/setup-and-libraries-fixes.html; issues #854 to #861, #865, #696, #867). Folder window gives its height to the list, Add library as full-width rows, Vault step reachable with Back, one Photos and videos row, libraries with no folders not listed, collection card as equal cells with kind colors, folder status icons, review count beside Libraries in the Settings menu. |
| [Spec: Photo and video filing (Engine side of Photos and Personal videos)](specs/photo-video-filing.md) | Built, awaiting your Local checks (v2, 2026-10-28; Import and Rejected areas outside library folders, date filing, duplicates and cleanup report, Tidy this folder in place, Needs Review library filter; overrides the import-subfolder part of Library pages D25) |
| [Spec: Extras (guidebooks, homework, pictures and clips with their show, film, book, album, comic or course)](specs/archive/extras.md) | Built, awaiting your Local checks (v2, 2026-10-31; four waves, six packets WP1 to WP6; Local checks L1 to L5 in validation/batch.md) |
| [Spec: Batched write-back (all files, on a schedule, with ExifTool)](specs/batched-writeback.md) | Built, awaiting Local checks (v2; #416, #419, #420, #422, BW5 docs) |
| [Spec: Encrypted plugin and integration keys](specs/encrypted-plugin-keys.md) | Built, awaiting Local checks (PR 814; v1, 2026-10-21, change note 2026-10-22; EK1 and EK3 before plugin install WP19, EK2 with a 4-digit PIN after Backup and restore WP3) |
| [Spec: Backup and restore (settings and personal state)](specs/backup-and-restore.md) | Locked, v11 added 2026-12-03 (show and album fixes, fixes for files already in the Library: D27 to D32, WP12 to WP15; keeps structural fixes, re-points folders at restore: D21 to D26, WP7 to WP11, built 2026-12-03, checks L7 to L9 in the batch list; earlier packets built, awaiting your Local checks) (v9, 2026-10-29, D10, D19, D20 and WP6 removed by Library access v3; v8, 2026-10-22; [handoff](handoffs/2026-10-21-backup-and-restore.md) done; WP1 to WP6 built: #397, #405, #421, #424, #428, #431; checks L1 to L6 in [the batch list](validation/batch.md)) |
| [Spec: Users, profiles and households](specs/users-profiles-households.md) | Built, awaiting your Local checks (v6, 2026-10-29, export and import of people removed by Library access v3; v5, 2026-10-23; the profile holds the person and its access, a user is a sign-in; combined with Simpler access (D19); checks L0 to L4 in [the batch list](validation/batch.md); decision [0015](architecture/decisions/0015-profiles-hold-the-person.md)) |
| [Spec: Sign in without email](specs/archive/sign-in-without-email.md) | Built, awaiting your Local checks (v1, 2026-12-05): no email sign-ins; Tuvima ID covers a household with a linked profile; own-port access by password or passkey; the sign-in limiter is on; security alerts never emailed; all packets merged (PRs 1616 to 1622, 1619 last); Local checks in [the batch list](validation/batch.md); Tuvima confirmed household linking (contract amendments 28 and 29) |
| [Spec: Settings as a flat menu with page tabs](specs/archive/settings-flat-menu.md) | Built, awaiting Local checks (v1, archived 2026-10-29; flat menu with page tabs, profile order drag handle, Scheduled Tasks history; checks in [the batch list](validation/batch.md)) |
| [Spec: Settings and top navigation fixes](specs/settings-and-top-navigation.md) | Built, awaiting your Local checks (v2; built 2026-10-27: Settings no longer bounces you back from the top bar, Households under Users and Sign-in, one My List at the top right, Companion explained and phone/tablet only; checks in [the batch list](validation/batch.md)) |
| [Spec: Language-aware app wording](specs/language-aware-wording.md) | Built, awaiting Local checks (v1, 2026-10-31; household-level language and regional spelling, one glossary, per-profile subtitle/lyrics/audio languages, plugins language-aware, translations in batches) |
| [Spec: Profile Overview, Taste and Activity redesign](specs/archive/profile-overview-taste-activity.md) | Built, awaiting Local checks L1-L4 (v1, 2026-10-29; rolling 30-day stats, no-AI taste page, Activity restyle, Kids see their own pages; nothing invented) |
| [Spec: Provider settings on plugin pages and editable Ingestion Flow](specs/archive/provider-settings-and-editable-ingestion.md) | Built, awaiting Local checks (2026-10-29; listed in validation/batch.md) |
| [Spec: Profile menu and Who's watching](specs/archive/profile-menu-and-whos-watching.md) | Built, awaiting Local checks (v2, 2026-10-29; Netflix-style top-bar profile menu and open round-picture Who's watching screen, household profile order; follow-ups F87, F88) |
| [Spec: Library area pages (Read, Listen, Watch), people tiles and details-page fixes](specs/library-area-pages.md) | In progress (v1, locked 2026-10-27; WP1 to WP5 built, Local checks in validation/batch.md; WP6 one layout for Read, Listen and Watch not confirmed built; one shared layout and a scrolling Continue row for all library areas, one people tile, person-page sort, movie spacing and book scroll-jump fixes) |
| [Spec: Right-sized pictures on every screen](specs/archive/right-sized-pictures.md) | Built (v1, archived 2026-10-22; awaiting Local checks L1-L4; features to consider later (WebP, F1-F3) in its section 13) |
| [Spec: Person credits and series search without the whole-library credit list](specs/archive/person-credits-and-series-search-speed.md) | Built (v2, archived 2026-10-21; follow-ups R1 and R2 in its section 8) |
| [Archive](specs/archive/README.md) | Built specs |
| [Spec: The live ingestion page and when items appear](specs/archive/ingestion-and-readiness.md) | Built (v4, archived 2026-10-20; bug 13 still needs the log line from that moment) |
| [Spec: Audiobook year on the remaining screens](specs/archive/audiobook-year-other-reads.md) | Built (v3, archived 2026-10-20; follow-ups: series search and person credits read the whole credit list) |
| [Spec: Home and item detail speed](specs/archive/home-and-detail-speed.md) | Built (v2, archived 2026-10-20; the seven other reads were moved by the audiobook year spec) |
| [Spec: Library list speed](specs/archive/library-list-speed.md) | Built (v2, archived 2026-10-19; Home, detail and the audiobook year look-up done in the Home and detail speed spec) |
| [Spec: Settings revamp (one look, one menu, one attention banner)](specs/archive/settings-revamp.md) | Built (v1.1, archived 2026-10-19; Logs > Events is filled by the ingestion spec's WP12) |
| [Spec: Editing Mode on the item page (as built)](specs/archive/editing-mode.md) | Built (v1, archived 2026-10-19) |
| [Spec: Profiles and setup (as built)](specs/archive/profiles-setup-redesign.md) | Built (v2, archived 2026-10-19) |
| [Spec: First run and prerequisites](specs/archive/first-run-prerequisites.md) | Built (v1, archived 2026-10-18) |
| [Plan: First-run ingestion fixes (2026-10-10)](specs/archive/first-run-ingestion-fixes.md) | Built (archived 2026-10-17) |
| [Spec: One file covering several TV episodes](specs/archive/multi-episode-files.md) | Built (v2, archived 2026-10-17) |
| [Spec: Item Detail page](specs/archive/item-detail.md) | Built (v5, archived 2026-10-17) |
| [Spec: Registry retirement — Needs Review is the home for exceptions](specs/archive/registry-retirement.md) | Built (v5, archived 2026-10-17) |
| [Spec: Delete from library](specs/archive/delete-from-library.md) | Built (v5, archived 2026-10-20) |
| [Spec: Deleting personal files in View](specs/archive/view-personal-file-deletion.md) | Built (v3, archived 2026-10-20) |
| [Spec: Open from the start — retire "Who can connect"](specs/archive/open-from-the-start.md) | Built (v3, archived 2026-10-18) |
| [Spec: Numbered data store upgrades and contributor guide](specs/archive/data-store-upgrade-scripts.md) | Built (v2, archived 2026-10-18) |
| [Spec: View polish, smart search bar and automatic People](specs/archive/view-people-search.md) | Built, awaiting your Local checks (v1.1, all waves built 2026-11-19; see batch.md) | Photos search with chips, words in photos, local face grouping with confirm-first naming, new People pages |
| [Spec: View section (cleanup, Viewing switch, one action list, Recently added, On this day, drag and drop)](specs/view-section.md) | Built, awaiting your Local checks (v1, 2026-11-06; merged in PRs 726 to 733) | Photos, Galleries, Documents, People and Places follow the app rules; one whose-library switch; new Photos pill and memories strip |

## Handoffs

| Doc | Status |
|---|---|
| [Codex handoff: remaining build work (2026-10-17, refreshed)](handoffs/2026-10-17-codex.md) | Current |
| [Handoff: the remaining work (2026-11-10)](handoffs/2026-11-10-remaining-work.md) | Current: fix rounds A to K, housekeeping, then one Local check, then new features (PDF and comic reader first) |
| [Handoff: Dashboard remediation after the frontend review (2026-11-11)](handoffs/2026-11-11-dashboard-remediation.md) | Built, awaiting Local checks (all 7 threads): mock-match fixes, one feedback rule, speed wins, unification, Editor and Player folders, the five largest screens split. Left for Shy to decide: one editor for photos and media, one music table, one reader frame |
| [Handoff: finish the outstanding work, end to end (2026-10-19)](handoffs/2026-10-19-finish-outstanding-work.md) | Current |
| [Handoff: docs hub local checks (2026-10-28)](handoffs/2026-10-28-docs-hub-local-checks.md) | Current: three checks (Help links, phone, light and dark) for the docs.tuvima.com move |
| [Handoff: finish the Details overlay and Editing Mode spec (2026-10-21)](handoffs/2026-10-21-details-overlay-finish.md) | Superseded: WP8 dropped by Shy 2026-11-10 (the Details overlay is replaced by the universal editor) |
| [Handoff: Developer tools waves 4 to 8 and wave 3 follow-ups (2026-10-20)](handoffs/2026-10-20-developer-tools-waves-4-to-8.md) | Current |
| [Handoff: finish the Universes spec (2026-10-20)](handoffs/2026-10-20-universe-remaining.md) | Current (threads A to G: U-WP3b, U-WP13, U-WP14, U-WP9 part 2, U-WP4 priority, U-WP15, closing the spec) |
| [Handoff: follow-ups from library setup and Simpler access (2026-10-23)](handoffs/2026-10-23-library-setup-and-access-follow-ups.md) | Current: 11 threads (ratings, kind naming, kind cards and icon guide, change-kind edges, YouTube cover, counts per library, flaky tests, Docker templates, filing wording, drawer check, stray branch) |
| [Handoff: library read speed follow-ups (2026-10-21)](handoffs/2026-10-21-library-read-speed-follow-ups.md) | Current — T1 to T7; T4 and T5 wait on Shy's decisions |
| [Handoff: developer tools after wave 2, and the follow-ups it turned up (2026-10-21)](handoffs/2026-10-21-developer-tools-and-follow-ups.md) | Current |
| [Handoff: stop filing media into a doubled category folder (2026-10-20)](handoffs/2026-10-20-doubled-category-folder.md) | Done |
| [Handoff: Dapper vs Entity Framework benchmark](handoffs/2026-10-17-ef-vs-dapper-benchmark.md) | Done — Shy chose to stay on Dapper (2026-10-17) |

## Architecture decisions

| Decision | Status |
|---|---|
| [Architecture decisions](architecture/decisions/README.md) | Current — list of all decisions |
| [0001 — SQLite with hand-written SQL (Dapper), not Entity Framework](architecture/decisions/0001-sqlite-and-dapper.md) | Accepted — reaffirmed by Shy 2026-10-17 after the EF benchmark |
| [0002 — First-party `App*` UI components; MudBlazor removed](architecture/decisions/0002-first-party-ui-components.md) | Accepted |
| [0003 — Storage epoch `guid-blob-v1`; reset instead of migrate](architecture/decisions/0003-storage-epoch-guid-blob.md) | Accepted |
| [0004 — `MediaEngine.Contracts` alone owns Engine↔Dashboard wire types](architecture/decisions/0004-contracts-own-the-wire.md) | Accepted |
| [0005 — Local-first; no Tuvima-hosted account](architecture/decisions/0005-local-first.md) | Accepted |
| [0006 — All-in-one management workspace retired; shared editor + Needs Review](architecture/decisions/0006-management-workspace-retired.md) | Accepted |
| [0007 — Accounts own access; profiles own experience; no guest keys](architecture/decisions/0007-accounts-and-profiles-access.md) | Replaced by 0015 (who owns access) |
| [0008 — Public docs site in `docs/`; internal planning in `engineering/`](architecture/decisions/0008-public-docs-vs-engineering-docs.md) | Accepted |
| [0009 — Open from the start; apps always allowed](architecture/decisions/0009-open-from-the-start.md) | Accepted |
| [0010 — Missing helper tools: report them, hold the files, offer a checked download](architecture/decisions/0010-helper-tools-report-hold-offer.md) | Accepted |
| [0011 — Personal activity is its own lasting record; one scope check decides who sees whose](architecture/decisions/0011-personal-activity-record-and-scopes.md) | Accepted |
| [0015 — Profiles hold the person and their access; a user is a sign-in](architecture/decisions/0015-profiles-hold-the-person.md) | Accepted |
| [0017 — Engine logic lives in the Application module; the shell keeps only what is bound to requests](architecture/decisions/0017-where-engine-logic-lives.md) | Accepted |

## Design

| Doc | Status |
|---|---|
| [Tuvima design system](design/design-system.md) | Current |
| [Mockups](design/mockups/) | Historical — 18 HTML previews and a Dashboard UI kit from spring 2026; older token values (see design system) |

## Active proposals

| Doc | Status |
|---|---|
| [Metadata without a developer account](proposals/2026-12-12-metadata-provider-access.md) | Current proposal (v12, 2026-12-12). Bundled provider plugins, release credentials, attribution, administrator connections, ingestion by library kind, credits, appearances, universes, prevention of split series, lookup reuse and artwork. |
| [Provider credits and release checks](proposals/2026-12-12-provider-credits.md) | Companion to WP15. Provider notices, artwork attribution, placement, Fanart.tv terms and unresolved usage rights. |

## Reports

| Doc | Status |
|---|---|
| [Faster detail pages in Tuvima Library](reports/2026-12-12-detail-performance.md) | 2026-12-12 · Engine fixes, Blazor rendering, Home refreshes and browser timings. |
| [Ingestion coverage after the matching changes](reports/2026-12-13-ingestion-coverage-results.md) | 2026-12-13 · Before and after results, match checks, provider recovery and timing for the full generated catalogue. |
| [Ingestion coverage by media type](reports/2026-12-13-ingestion-coverage.md) | 2026-12-13 · Provider data, Wikidata, artwork, credits and specific gaps in the generated catalogue. |
| [Wikidata reliability and fresh ingestion](reports/2026-12-12-wikidata-reliability.md) | 2026-12-13 · Live comparisons, offline replay limitations and cross-format ordering. |
| [Metadata and identity verification](reports/2026-12-12-ingestion-completion.md) | 2026-12-12 · Full scan, regression checks and release conditions. |
| [Provider checks and library baseline](reports/2026-12-12-provider-checks.md) | 2026-12-12 · Public samples, offline checks and read-only comparison with the configured catalogue. |
| [Artwork and Apple dependency checks](reports/2026-12-12-artwork-resilience.md) | 2026-12-12 · Image decoding, checksum and size results, alternatives without Apple and regression cases. |
| [Cross-media ingestion audit](reports/2026-12-12-cross-media-links.md) | 2026-12-12 · Credits, character appearances, Wikidata evidence, conflicting book matches and a regression case for split series. |
| [Dapper vs Entity Framework Core: benchmark results](proposals/ef-vs-dapper-benchmark-results-2026-10.md) | Current — outcome recorded in ADR 0001 |
| [Look v3.1 font size walk: what moved, by area](reports/look-v3-1-type-walk.md) ([part 2](reports/look-v3-1-type-walk-part-2.md), [part 3](reports/look-v3-1-type-walk-part-3.md), [part 4](reports/look-v3-1-type-walk-part-4.md)) | Current — feeds the Look v3.1 visual review (L7) |
| [Look v3.1 color sweep: places that may look different](reports/look-v3-1-color-differences.md) | Current — feeds the Look v3.1 visual review (L6, L6b); each part of the sweep appends |
| [Universe U-WP0: what really mixes up The Expanse](reports/universe-expanse-check-2026-10-19.md) | Current — feeds U-WP3 |
| [Slow library and Home reads at 4,000 works](reports/slow-reads-2026-10.md) | Current — causes 1–2 fixed by the library list speed spec; causes 3–4 fixed by the Home and detail speed spec; follow-ups in the 2026-10-21 read speed handoff |
| [Which stored name wins when a field accepts several](reports/stored-name-order-2026-10.md) | Current — recommendations 1–3 approved and built (stored-name-order-fix); addendum recommendations 6–9 approved and built; open remediation: the combined artist view's artist reader (see the report's last section) |
| [Which library reads are slow or break on very large libraries](reports/library-read-speed-measurements-2026-10.md) | Current — measured 2026-10-21; people search, presence counts and library-sized id lists fixed |
| [Slow pages from the 2026-10-21 local check (B17, B29, B31)](reports/slow-pages-b17-b29-b31-2026-10-21.md) | Current — measured before and after; summary tiles, detail pages and People section fixed; People credit reads and the collection catalog left for T3 |
| [Large upload spike: dropping 1, 10 and 50 GB files on a library page](reports/large-upload-spike-2026-10.md) | Current — WP11 of the library setup spec, measured 2026-10-21; feeds WP12 (resumable 64 MB pieces, 50 GB warning threshold pending the real-network check) |

## History (pre-2026-10-17 engineering records)

Kept as a record of what was planned, decided and verified. Not maintained; newer specs and decisions win. Engineering plans written before the spec template stay here unless still active (active ones moved to `specs/`).

### Architecture notes (archived)

| Doc | Status |
|---|---|
| [Account, Profile, and Authentication Plan](architecture/archive/account-profile-authentication-plan.md) | Historical |
| [API Boundary Debt](architecture/archive/api-boundary-debt.md) | Historical |
| [OpenAPI Migration Plan](architecture/archive/openapi-migration.md) | Historical |
| [Storage Policy Review](architecture/archive/storage-policy-review.md) | Historical |

### Plans

| Doc | Status |
|---|---|
| [Library detail experience across Dashboard, mobile web, iOS and Android](plans/library-detail-experience-2026-12-15.md) | Proposed · Product walkthrough, delivery sequence and verification |
| [Library remediation after live review](plans/library-remediation-2026-12-16.md) | Draft for review · Root causes, product decisions, recovery and test coverage |
| [Library detail implementation and verification](plans/library-detail-verification-2026-12-16.md) | Development build · Visual evidence, test results and open checks |
| [TV episode credits and shared detail behaviors](plans/tv-episode-credits-2026-12-15.md) | Proposed · Technical companion to the library detail plan |
| [Access runtime verification](plans/access-architecture-2026-09-08/execution/access-runtime-verification.md) | Historical |
| [Crash verification before Access refactoring](plans/access-architecture-2026-09-08/execution/crash-verification.md) | Historical |
| [Access cutover and verification](plans/access-architecture-2026-09-08/execution/cutover.md) | Historical |
| [P00 endpoint, principal, and resource matrix](plans/access-architecture-2026-09-08/execution/endpoint-matrix.md) | Historical |
| [Endpoint registration ledger](plans/access-architecture-2026-09-08/execution/endpoint-registration-ledger.md) | Historical |
| [Ingestion visual verification](plans/access-architecture-2026-09-08/execution/ingestion-visual-verification.md) | Historical |
| [P00 ownership and interface manifest (P01-P05)](plans/access-architecture-2026-09-08/execution/ownership-and-interface-manifest.md) | Historical |
| [P01 access schema handoff](plans/access-architecture-2026-09-08/execution/p01-schema-design.md) | Historical |
| [P02 Applications handoff](plans/access-architecture-2026-09-08/execution/p02-applications-handoff.md) | Historical |
| [P02 authority and identity handoff](plans/access-architecture-2026-09-08/execution/p02-handoff.md) | Historical |
| [P02 review gate](plans/access-architecture-2026-09-08/execution/p02-review-gate.md) | Historical |
| [P04 View privacy preflight](plans/access-architecture-2026-09-08/execution/p04-preflight.md) | Historical |
| [P04 review gate](plans/access-architecture-2026-09-08/execution/p04-review-gate.md) | Historical |
| [P05 Dashboard Access preflight](plans/access-architecture-2026-09-08/execution/p05-preflight.md) | Historical |
| [Plugin host permission preflight](plans/access-architecture-2026-09-08/execution/p08-preflight.md) | Historical |
| [Permission-to-service map](plans/access-architecture-2026-09-08/execution/permission-service-map.md) | Historical |
| [Prepared squash description](plans/access-architecture-2026-09-08/execution/squash-description.md) | Historical |
| [Access execution status](plans/access-architecture-2026-09-08/execution/status.md) | Historical |
| [Repository inventory and migration risk map](plans/access-architecture-2026-09-08/inventory.md) | Historical |
| [Access architecture: review and implementation plan](plans/access-architecture-2026-09-08/plan.md) | Historical |
| [Worker packets and acceptance schedule](plans/access-architecture-2026-09-08/workers.md) | Historical |
| [Independent Claude review: Tuvima access, identity and remote access](plans/access-identity-remote-access-claude-review-2026-10-08.md) | Open review (pre-template) |
| [Tuvima Library access, identity, and remote access review plan](plans/access-identity-remote-access-review-2026-10-08.md) | Open proposal (not approved; pre-template) |
| [Audiobook dock and shared sidebar refinement](plans/audiobook-dock-sidebar-refinement-2026-10-02.md) | Historical |
| [Dashboard style ownership: reviewed delivery plan](plans/css-ownership-reviewed-plan-2026-10-05.md) | Historical |
| [Documentation overhaul reviewed implementation plan](plans/documentation-overhaul-reviewed-plan-2026-10-08.md) | Historical |
| [Editor matching by the identity being edited](plans/editor-hierarchical-matching-default-order-2026-09-29.md) | Historical |
| [Ingestion restart recovery verification](plans/ingestion-restart-recovery-verification-2026-09-08.md) | Historical |
| [Playback implementation contract](plans/playback-surface-contract-2026-10-01.md) | Historical |
| [Player surface visual and interaction correction plan](plans/playback-surface-visual-correction-2026-09-29.md) | Historical |
| [Player and shared controls implementation plan](plans/player-and-controls-reviewed-plan-2026-10-05.md) | Historical |
| [Player update implementation plan](plans/player-update-reviewed-plan-2026-10-03.md) | Historical |
| [Setup, Operations, View settings, and install behavior](plans/setup-operations-view-polish-2026-09-08.md) | Historical |
| [Setup, Operations, and View verification](plans/setup-operations-view-polish-verification-2026-09-08.md) | Historical |
| [Shared AI storage and repository cleanup](plans/shared-ai-storage-and-repository-cleanup-2026-09-11.md) | Historical |
| [SubDL subtitle provider replacement plan](plans/subdl-subtitles-provider-2026-09-28.md) | Historical |
| [Multi-level media matching plan](plans/tvdb-editor-scope-matching-2026-09-29.md) | Historical |
| [TV episode catalog and editor matching plan](plans/tvdb-tv-editor-ordering-2026-09-28.md) | Historical |
| [Unified media editor cleanup tickets](plans/unified-media-editor-2026-09-30/cleanup-tickets.md) | Open tickets (pre-template) |
| [File synchronization capability audit](plans/unified-media-editor-2026-09-30/file-capabilities.md) | Historical |
| [Unified media editor implementation ledger](plans/unified-media-editor-2026-09-30/implementation.md) | Historical |

### Proposals

| Doc | Status |
|---|---|
| [Universe enrichment, identity, View Artwork Library, and unified artwork editor plan](proposals/2026-09-21-universe-artwork-view-plan.md) | Historical |
| [View Photos, shared media viewer, Places, and Artwork Library implementation plan](proposals/2026-09-22-view-photos-media-viewer-places-plan.md) | Historical |
| [View Library remediation and visual acceptance plan](proposals/2026-09-24-view-library-remediation-plan.md) | Historical |
| [Shared library timeline controls](proposals/2026-09-25-shared-library-timeline-plan.md) | Historical |
| [Editor header and shelf editing plan](proposals/editor-header-and-shelf-editing-plan-2026-09-19.md) | Historical |
| [Home and shared media cards: implementation plan](proposals/home-cross-media-cards-plan-2026-09-28.md) | Historical |
| [Home media cards: approved implementation contracts](proposals/home-media-cards-contract-freeze-2026-10-03.md) | Historical |
| [Ingestion and Activity Experience Plan](proposals/ingestion-activity-experience-plan-2026-09-05.md) | Historical |
| [Ingestion, identity, and editor review](proposals/ingestion-editor-review-2026-09-04.md) | Historical |
| [Libraries Pages Update Plan](proposals/libraries-pages-update-plan-2026-09-07.md) | Historical |
| [Libraries: Immediate Actions and View Settings](proposals/libraries-view-and-immediate-actions-plan-2026-09-07.md) | Historical |
| [Media readiness, playback, setup, and UI performance remediation](proposals/media-readiness-performance-remediation-plan-2026-09-27.md) | Historical |
| [Implementation and verification evidence — 27 September 2026](proposals/media-remediation-implementation-evidence-2026-09-27.md) | Historical |
| [Dashboard component migration](proposals/mud-removal-implementation-2026-10-06.md) | Historical |
| [Operations Live and Historical Ingestion Plan](proposals/operations-live-history-performance-plan-2026-09-06.md) | Historical |
| [Operations Simplicity Remediation Plan](proposals/operations-simplicity-remediation-plan-2026-09-05.md) | Historical |
| [Operations UI quality pass plan](proposals/operations-ui-quality-pass-plan-2026-09-05.md) | Historical |
| [Audiobook details, Watch playback, and review recovery](proposals/playback-detail-review-root-cause-plan-2026-09-27.md) | Historical |
| [Real-media harness: protected existing-library ingestion](proposals/real-media-harness-plan-2026-09-26.md) | Historical |
| [Real-media remediation: identity, availability, playback, and reading](proposals/real-media-remediation-plan-2026-09-26.md) | Historical |
| [Real-media remediation implementation and verification](proposals/real-media-remediation-verification-2026-09-27.md) | Historical |
| [Settings and Ingestion UX Remediation Plan](proposals/settings-ingestion-remediation-plan-2026-09-07.md) | Historical |
| [TV Episode Consistency Plan](proposals/tv-episode-consistency-plan-2026-09-05.md) | Historical |
| [TVDB Setup, TV Season Matching, and People Enrichment Plan](proposals/tvdb-setup-tv-season-editor-plan-2026-09-28.md) | Historical |
| [Unified Media Editor: edition and release extension](proposals/unified-media-editor-edition-extension-2026-09-30.md) | Historical |
| [Unified Media Editor Implementation Plan](proposals/unified-media-editor-plan-2026-09-29.md) | Historical |
| [Unified playback and reader implementation plan](proposals/unified-playback-reader-implementation-plan-2026-09-27.md) | Historical |
| [View: Timeline, Folders, and Galleries](proposals/view-folder-browsing-plan-2026-09-07.md) | Historical |
| [Libraries and View: Phased Delivery](proposals/view-phased-delivery-plan-2026-09-07.md) | Historical |
| [View Shared Library Contributions](proposals/view-shared-library-contributions-plan-2026-09-08.md) | Historical |
| [View Storage and Folder Organization](proposals/view-storage-organization-plan-2026-09-07.md) | Historical |
| [Wikidata matching: retain coverage, require identity validation](proposals/wikidata-match-validation-review-2026-09-27.md) | Historical |
| [Tuvima.Wikidata Improvement Proposals](proposals/wikidata-recon-library-improvements.md) | Historical |

### Reports and evidence

| Doc | Status |
|---|---|
| [Audiobook refinement implementation evidence](reports/audiobook-refinement-2026-10-02.md) | Historical |
| [CSS and interop cleanup evidence](reports/css-cleanup-2026-10-05.md) | Historical |
| [Dashboard CSS ownership implementation — 6 October 2026](reports/css-ownership-2026-10-06.md) | Historical |
| [Home and shared media cards implementation review](reports/home-media-cards-2026-10-03.md) | Historical |
| [Dashboard component migration: consolidated review](reports/mud-removal/index.md) | Historical |
| [P0 â€” Safety net and baseline](reports/mud-removal/p0-safety-net.md) | Historical |
| [P1 â€” Theme, icons and layout atoms](reports/mud-removal/p1-theme-icons-layout.md) | Historical |
| [P2 â€” Dialogs, popups, toasts and focus](reports/mud-removal/p2-overlays.md) | Historical |
| [P3 â€” Native form controls](reports/mud-removal/p3-form-controls.md) | Historical |
| [P4 â€” Structural components and shell](reports/mud-removal/p4-structural-components.md) | Historical |
| [P5 â€” Dependency removal and Release CSS](reports/mud-removal/p5-release-css.md) | Historical |
| [MudBlazor removal review fixes](reports/mud-removal/review-fixes-2026-10-06.md) | Historical |
| [Playback surface implementation evidence](reports/playback-surface-correction-2026-10-01.md) | Historical |
| [Player and shared controls: implementation evidence](reports/player-controls-2026-10-05.md) | Historical |
| [Player update verification report](reports/player-update-2026-10-03.md) | Historical — still cited as current player evidence by the Dashboard rules |
| [Player visual consistency](reports/player-visual-consistency-2026-10-05.md) | Historical |
| [Real-media harness implementation and execution](reports/real-media-harness-2026-09-26.md) | Historical |
| [Home Browse View and Player Remediation](reports/remediation-2026-10-04.md) | Historical |
| [Dashboard UI bugfix round — October 6, 2026](reports/ui-bugfix-round-2026-10-06.md) | Historical |

### Docs overhaul record (2026-10-08)

| Doc | Status |
|---|---|
| [Documentation overhaul inventory and factual baseline](docs-overhaul/README.md) | Historical |
| [Exact cleanup actions](docs-overhaul/cleanup-actions.md) | Historical |
| [Documentation overhaul implementation and acceptance](docs-overhaul/completion.md) | Historical |
| [Independent final review](docs-overhaul/final-review.md) | Historical |
| [Protected consumers and historical reference exceptions](docs-overhaul/protected-consumer-audit.md) | Historical — its protected-file rule is still current |

### Reference

| Doc | Status |
|---|---|
| [Sequence Dataset Gap Report (2026-07-15)](reference/sequence-dataset-gap-report-2026-07-15.md) | Historical |

### UI

| Doc | Status |
|---|---|
| [UI consistency audit compatibility record](ui/ui-consistency-audit.md) | Historical |

## Public documentation website (`docs/`)

Published pages are listed in `website/publication.json`; status comes from each page's front matter. Links below open the source file.

### Guides — Start here

| Page | Status |
|---|---|
| [Tuvima Library](../docs/index.mdx) | early-access |
| [Page Not Found](../docs/404.md) | current |
| [What is Tuvima Library?](../docs/explanation/what-is-tuvima.md) | current |
| [Getting started](../docs/tutorials/getting-started.md) | current |
| [Your first library](../docs/tutorials/first-library.md) | current |
| [Troubleshooting](../docs/guides/troubleshooting.md) | current |

### Guides — Install

| Page | Status |
|---|---|
| [Install with Docker Compose](../docs/install/docker.md) | current |
| [Install on Windows](../docs/install/windows.md) | early-access |
| [Install on Unraid](../docs/install/unraid.md) | current |
| [Install on Synology DSM](../docs/install/synology.md) | current |
| [Install on QNAP](../docs/install/qnap.md) | current |
| [Install on TrueNAS SCALE](../docs/install/truenas-scale.md) | current |
| [Run from source](../docs/install/from-source.md) | current |

### Guides — Use Tuvima

| Page | Status |
|---|---|
| [Find your way around](../docs/guides/dashboard-tour.md) | current |
| [Keep your place with For Me](../docs/guides/for-me.md) | current |
| [Play, listen, and read](../docs/guides/playback-and-reading.md) | current |
| [Use your Personal Space in View](../docs/guides/view-personal-space.md) | early-access |
| [Understand shelves, Collections, and universes](../docs/explanation/how-universes-work.md) | current |
| [Correct an item](../docs/guides/editing-items.md) | current |
| [Resolve review items](../docs/guides/resolving-reviews.md) | current |
| [Accounts, profiles, and recovery](../docs/guides/account-security.md) | current |
| [Set up a household](../docs/guides/households.md) | current |
| [Use Plugins](../docs/guides/using-plugins.md) | current |

### Guides — Set up and manage

| Page | Status |
|---|---|
| [Manage library settings and operations](../docs/guides/library-settings.md) | current |
| [Add media to your library](../docs/guides/adding-media.md) | current |
| [Configure metadata providers](../docs/guides/configuring-providers.md) | current |
| [Set language preferences](../docs/guides/language-setup.md) | current |
| [Roll out a local AI model](../docs/guides/local-ai-model-rollout.md) | current |
| [Secure Remote Access](../docs/guides/remote-access.md) | current |
| [Configure External Authentication](../docs/guides/external-authentication.md) | current |
| [Operations and recovery](../docs/guides/operations-and-recovery.md) | current |

### Guides — How it works

| Page | Status |
|---|---|
| [How the Entire Pipeline Works](../docs/explanation/how-the-pipeline-works.md) | current |
| [How File Ingestion Works](../docs/explanation/how-ingestion-works.md) | current |
| [How Two-Stage Enrichment Works](../docs/explanation/how-hydration-works.md) | current |
| [Understand which metadata wins](../docs/explanation/how-scoring-works.md) | current |
| [Understand local AI](../docs/explanation/how-ai-works.md) | early-access |
| [Documents in View](../docs/explanation/documents-in-view.md) | current |
| [How documents are read](../docs/explanation/how-documents-are-read.md) | current |
| [How documents are filed](../docs/explanation/how-documents-are-filed.md) | current |
| [Understand privacy and network access](../docs/explanation/privacy-local-first.md) | current |

### Develop — Contribute

| Page | Status |
|---|---|
| [Contribute to Tuvima Library](../docs/develop/contributing.md) | current |
| [Developer setup](../docs/tutorials/dev-setup.md) | current |
| [How to Build, Test, and Verify Changes](../docs/guides/running-tests.md) | current |
| [Keep repository builds small](../docs/guides/repository-storage.md) | current |
| [Shared AI storage](../docs/guides/shared-ai-storage.md) | current |
| [Writing documentation](../docs/develop/writing-docs.md) | current |

### Develop — Extend Tuvima

| Page | Status |
|---|---|
| [Build a Plugin](../docs/guides/building-a-plugin.md) | current |
| [Plugin directory format](../docs/reference/plugin-catalog.md) | current |
| [How to Add a New Metadata Provider](../docs/guides/adding-a-provider.md) | current |
| [Provider onboarding contracts](../docs/architecture/provider-onboarding.md) | current |
| [How to Write a New File Format Processor](../docs/guides/writing-a-processor.md) | current |

### Develop — Architecture

| Page | Status |
|---|---|
| [Technical Overview](../docs/architecture/technical-overview.md) | current |
| [Architecture Summary](../docs/architecture/architecture-summary.md) | current |
| [Project Boundaries](../docs/architecture/project-boundaries.md) | current |
| [API Boundaries](../docs/architecture/api-boundaries.md) | current |
| [Configuration Safety](../docs/architecture/configuration.md) | current |
| [Libraries, Sources, and Intake](../docs/architecture/library-model-and-intake.md) | current |
| [Ingestion Pipeline](../docs/architecture/ingestion-pipeline.md) | current |
| [Ingestion, identity and enrichment](../docs/architecture/ingestion-identity-enrichment-pipeline.md) | current |
| [Durable media operations](../docs/architecture/durable-media-operations.md) | current |
| [Hydration Pipeline, Provider Architecture and Enrichment Strategy](../docs/architecture/hydration-and-providers.md) | current |
| [Provider enrichment strategy](../docs/architecture/provider-enrichment-strategy.md) | current |
| [Priority Cascade Engine](../docs/architecture/scoring-and-cascade.md) | current |
| [Universal Parameterized Collection System](../docs/architecture/collections.md) | current |
| [Universe Graph](../docs/architecture/universe-graph.md) | current |
| [Canonical artwork architecture](../docs/architecture/artwork.md) | current |
| [View Personal Media Architecture](../docs/architecture/view-personal-media.md) | current |
| [Dashboard UI Architecture](../docs/architecture/dashboard-ui.md) | current |
| [Playback Architecture](../docs/architecture/playback.md) | current |
| [Inline Media Editing](../docs/architecture/inline-media-editing.md) | current |
| [JavaScript Interop Lifecycle](../docs/architecture/js-interop.md) | current |
| [Settings Architecture](../docs/architecture/settings.md) | current |
| [Dashboard Localization](../docs/architecture/localization.md) | current |
| [Security Architecture](../docs/architecture/security.md) | current |
| [Network and Remote Access](../docs/architecture/network-and-remote-access.md) | current |
| [Local AI Intelligence Layer](../docs/architecture/ai-integration.md) | current |
| [Local AI model portfolio](../docs/architecture/local-ai-model-portfolio.md) | current |
| [Performance and Large Libraries](../docs/architecture/performance-and-large-libraries.md) | current |

### Develop — Decisions and future state

| Page | Status |
|---|---|
| [Hybrid Asset Storage ADR](../docs/architecture/storage-policy-adr.md) | current |
| [Target State](../docs/architecture/target-state.md) | target-state |
| [Cross-Platform Display API](../docs/architecture/display-api.md) | target-state |

### Develop — Design system

| Page | Status |
|---|---|
| [UI Consistency Standard](../docs/design-system/ui-consistency-standard.md) | current |
| [Visual QA Checklist](../docs/design-system/visual-qa-checklist.md) | current |

### Reference — Configuration

| Page | Status |
|---|---|
| [Configuration Reference](../docs/reference/configuration.md) | current |
| [AI configuration reference](../docs/reference/ai-configuration.md) | current |
| [Providers Reference](../docs/reference/providers.md) | current |

### Reference — Media

| Page | Status |
|---|---|
| [Supported Media Types and Formats](../docs/reference/media-types.md) | current |
| [Artwork Types](../docs/reference/artwork-types.md) | current |
| [Secondary Title Text](../docs/reference/secondary-title-text.md) | current |
| [Wikidata Property Map](../docs/reference/wikidata-property-map.md) | current (protected file; status supplied at build) |

### Reference — Engine

| Page | Status |
|---|---|
| [Engine API Reference](../docs/reference/api-endpoints.md) | current |
| [Consumer Display API](../docs/reference/display-api.md) | target-state |
| [Database Schema Reference](../docs/reference/database-schema.md) | current |

### Reference — Project

| Page | Status |
|---|---|
| [Product Status](../docs/product/status.md) | current |
| [Beta Roadmap and Priority Order](../docs/product/beta-roadmap.md) | current |
| [Feature Truth Inventory](../docs/product/feature-truth-inventory.md) | current |
| [Native Client Delivery](../docs/product/native-clients.md) | early-access |
| [Current Presentation and Product Rules](../docs/product/presentation-rules.md) | current |
| [Why I built Tuvima Library](../docs/product/story.md) | current |
| [Report a security vulnerability](../docs/product/security.md) | current |
| [License](../docs/product/license.md) | current |
| [Attributions](../docs/reference/attributions.md) | current |
| [Glossary](../docs/reference/glossary.md) | current |
| [Supported devices and widths](../docs/reference/ui-supported-devices.md) | current |

### Unpublished files in `docs/`

| Doc | Status |
|---|---|
| [UI Consistency Audit](../docs/ui/ui-consistency-audit.md) | Historical — kept at this path because a test reads it |

## Root, agent and tooling docs

| Doc | Status |
|---|---|
| [README.md](../README.md) | Current — public project front page |
| [CLAUDE.md](../CLAUDE.md) | Current — instructions for every Claude session |
| [AGENTS.md](../AGENTS.md) | Current — developer code tour |
| [CONTRIBUTING.md](../CONTRIBUTING.md) | Current — mirrored to the docs site |
| [SECURITY.md](../SECURITY.md) | Current — mirrored to the docs site |
| [CODE_OF_CONDUCT.md](../CODE_OF_CONDUCT.md) | Current |
| [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) | Current |
| [src/MediaEngine.Web/CLAUDE.md](../src/MediaEngine.Web/CLAUDE.md) | Current — Dashboard code map and UI rules |
| [.claude/agents/builder.md](../.claude/agents/builder.md) | Current — helper agent |
| [.claude/agents/mechanic.md](../.claude/agents/mechanic.md) | Current — helper agent |
| [.claude/agents/reviewer.md](../.claude/agents/reviewer.md) | Current — helper agent |
| [.claude/agents/scout.md](../.claude/agents/scout.md) | Current — helper agent |
| [.claude/agents/verifier.md](../.claude/agents/verifier.md) | Current — helper agent |
| [.claude/rules/architecture-boundaries.md](../.claude/rules/architecture-boundaries.md) | Current — Claude rule file |
| [.claude/rules/build-and-ai-runtime.md](../.claude/rules/build-and-ai-runtime.md) | Current — Claude rule file |
| [.claude/rules/cloud-first.md](../.claude/rules/cloud-first.md) | Current — Claude rule file |
| [engineering/validation/batch.md](validation/batch.md) | Current — local validation batch list |
| [Video delivery checks](validation/video-delivery.md) | Current — HDR, surround, transport and subtitle matrix |
| [.claude/rules/dashboard-surfaces.md](../.claude/rules/dashboard-surfaces.md) | Current — Claude rule file |
| [.claude/rules/dashboard-surfaces-collections-tv.md](../.claude/rules/dashboard-surfaces-collections-tv.md) | Current — Claude rule file (split from dashboard-surfaces) |
| [.claude/rules/dashboard-surfaces-editor.md](../.claude/rules/dashboard-surfaces-editor.md) | Current — Claude rule file (split from dashboard-surfaces) |
| [.claude/rules/dashboard-surfaces-home-player.md](../.claude/rules/dashboard-surfaces-home-player.md) | Current — Claude rule file (split from dashboard-surfaces) |
| [.claude/rules/dashboard-surfaces-settings-setup.md](../.claude/rules/dashboard-surfaces-settings-setup.md) | Current — Claude rule file (split from dashboard-surfaces) |
| [.claude/rules/data-store.md](../.claude/rules/data-store.md) | Current — Claude rule file |
| [.claude/rules/dependencies.md](../.claude/rules/dependencies.md) | Current — Claude rule file |
| [.claude/rules/docs.md](../.claude/rules/docs.md) | Current — Claude rule file |
| [.claude/rules/model-routing.md](../.claude/rules/model-routing.md) | Current — Claude rule file |
| [.claude/rules/product-owner.md](../.claude/rules/product-owner.md) | Current — Claude rule file |
| [.claude/rules/security.md](../.claude/rules/security.md) | Current — Claude rule file |
| [clients/android/README.md](../clients/android/README.md) | Current |
| [clients/apple/README.md](../clients/apple/README.md) | Current |
| [clients/contracts/v1/README.md](../clients/contracts/v1/README.md) | Current |
| [clients/roku/README.md](../clients/roku/README.md) | Current |
| [clients/tv-web/README.md](../clients/tv-web/README.md) | Current |
| [clients/tv-web/platforms/tizen/README.md](../clients/tv-web/platforms/tizen/README.md) | Current |
| [clients/tv-web/platforms/webos/README.md](../clients/tv-web/platforms/webos/README.md) | Current |
| [deploy/tailscale/README.md](../deploy/tailscale/README.md) | Current |
| [scripts/css/README.md](../scripts/css/README.md) | Current |
| [scripts/visual-qa/css-ownership/README.md](../scripts/visual-qa/css-ownership/README.md) | Current |
| [scripts/visual-qa/home-media-cards/README.md](../scripts/visual-qa/home-media-cards/README.md) | Current |
| [scripts/visual-qa/player-update/README.md](../scripts/visual-qa/player-update/README.md) | Current |
| [Series title and cover browser checks](../scripts/visual-qa/series/README.md) | Web CI |
| [src/MediaEngine.Web/wwwroot/lib/foliate-js/PINNED.md](../src/MediaEngine.Web/wwwroot/lib/foliate-js/PINNED.md) | Current |
| [src/MediaEngine.Web/wwwroot/vendor/hls/README.md](../src/MediaEngine.Web/wwwroot/vendor/hls/README.md) | Current |
| [src/MediaEngine.Web/wwwroot/vendor/pdfjs/README.md](../src/MediaEngine.Web/wwwroot/vendor/pdfjs/README.md) | Current |
| [tests/smoke/README.md](../tests/smoke/README.md) | Current |
| [tools/ffmpeg/README.md](../tools/ffmpeg/README.md) | Current |
| [tools/tesseract/README.md](../tools/tesseract/README.md) | Current |
| [tools/test-data/SCENARIOS.md](../tools/test-data/SCENARIOS.md) | Current |
| [tools/test-data/TEST-RESULTS.md](../tools/test-data/TEST-RESULTS.md) | Historical — test runs from March 2026 |
| [tools/test-data/VIEW_PHOTO_HARNESS.md](../tools/test-data/VIEW_PHOTO_HARNESS.md) | Current |
| [website/LICENSES.md](../website/LICENSES.md) | Current |
| [website/README.md](../website/README.md) | Current |
| [tools/reports/](../tools/reports/) | Historical QA evidence and generated reports |
