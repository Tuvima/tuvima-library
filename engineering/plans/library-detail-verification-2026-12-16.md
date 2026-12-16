# Library detail implementation and verification

16 December 2026 • [Product plan](library-detail-experience-2026-12-15.md) • [Episode credit design](tv-episode-credits-2026-12-15.md)

## Follow-up acceptance on the fresh library

The December 16 follow-up supersedes the initial results below. The standard sample launcher resolved the installation key before redirecting storage to a new test folder. The earlier restart used a different key location. The fresh run matched all 14 real films and all 16 real episode files, including the yearless Foundation episode as Foundation (2021). The fictional movie and Department of Clockwork Rain remained unmatched. The original manifest still passes all 244 hashes. The playable clip, SRT and generated FLAC remain separate.

Project Hail Mary now uses Apple edition 1565808256. The earlier database retained 1729184154. Verified the English cover, description, narrator and three short tracks, including actual advancement to part two. The generated FLAC is in Songs under Needs review. It has no retail match. Selecting its row started playback and reached 2.46 seconds. No production records were overwritten.

The first episode enrichment pass produced zero credit records. The season was stored on the file alone. The writer now checks this value when the linked works lack a season and retains the provider identity checks. A one-time test harness called the normal enrichment service again for the 16 owned files. It produced 15 distinct rosters because the Pilot has two copies. The final build excludes the harness. Existing databases need enrichment to populate old records.

Verified the transition from no episode director on Breaking Bad to Vince Gilligan on the Pilot and Adam Bernstein on the next episode. The Dashboard now preserves episode coverage during image URL normalization. Credits displays season labels, and selecting S1 E2 left only Adam Bernstein in Directors. People lacking a managed photo still display initials.

The completed Edge worker replay detected 15 of 33 marked backgrounds and suppressed zero unmarked logos across 225 backgrounds. Only 208 had comparable logos. The earlier result was 12 detections. The worker checks more sizes, discounts small accidental matches, terminates stale searches and keeps the logo when analysis times out. The sample was used for calibration. Eighteen marked cases remain undetected. This is still a partial remedy.

### Status of the 18 regression areas

| Area | Evidence and remaining work |
| --- | --- |
| 01 Setup | Fresh disposable launcher succeeded. Full interactive setup error recovery remains open. |
| 02 Library jobs | History showed the completed 133-item batch after 19 minutes. Background people enrichment continued separately. Both progress indicators were not compared throughout. |
| 03 History | Opened Activity history. Long paging, role restrictions and edit return need a populated history fixture. |
| 04 TV review | Needs review opened the correct unmatched episode. Save, rematch and stale provider results still need live testing. |
| 05 Credits | Seven attribution navigation targets verified. |
| 06 People | Cast roles, episode selection and filtering verified. Portrait coverage is partial. |
| 07 Subtitles | H.264/AAC playback advanced with the subtitle visible. Same-source retry remains open. |
| 08 Shelves | Earlier series and comic checks passed. Multiple permission levels remain open. |
| 09 Music match | Release reassignment with artwork and recording checks remains open. |
| 10 Songs | Favorite and undo verified previously. Located and played the FLAC through the Needs review filter. |
| 11 Player | Verified automatic audiobook track advancement and FLAC playback. Queue restoration, lyrics and receiver routing remain open. |
| 12 Reader | Single-page readers checked previously. Multi-page resume remains open. |
| 13 Documents | Opened both receipts, statement, scan and shared workbook. Global searches for receipt text and private titles returned no results. Workbook appeared as supporting material. The scan had no searchable words. |
| 14 Taste | Named genres verified previously. Voting persistence remains open. |
| 15 Provider links | Reviewed Watch detail and attribution. Failure handling and language fallbacks need further live cases. |
| 16 Portable | No second host available for portable defaults. |
| 17 Launcher | Local sample launch verified. Both certificate branches remain open. |
| 18 Baseline | All 244 hashes passed, including 94 personal files and eight Vault assets. |

The broad filtered run had 10,392 passes, 33 skips and two failures. All six path checks passed in the Git checkout and all eight queue timing checks passed in isolation. That broad run included temporary replay tests. The clean final build succeeded without warnings or errors. All 11,533 Dashboard tests, 84 focused provider tests and four JavaScript tests passed. Mobile web checks used Edge. The Windows host had no attached test phone or native mobile SDK. Native touch, accessibility, AirPlay and Cast acceptance remain open.

## Initial product result

The Dashboard now gives shows, people and groups a more consistent way to browse their contents. A show keeps its episode list when an episode opens. A collection keeps its name while the covers, selected title and primary action change together. A person's biography appears above Works. The browser checks below cover real local items. Native device acceptance, provider-backed episode coverage and the complete regression ledger remain open. This is a development build.

## Evidence by phase

| Phase | What was observed | Limits |
| --- | --- | --- |
| 0 · Baseline | Started from main at `32fce87dd`. Both disposable sample sets passed all 244 manifest hashes. Each database had 137 ordinary assets, 8 Vault assets and 94 personal files including four documents. The manifest also covers supporting files. | The new ingest did not produce usable Watch matches during the run. TMDB reported no configured key. That warning alone does not establish why every match failed. Used the previously enriched disposable fixture for subsequent browser checks. |
| 1 · Shared UI | Checked a desktop window at 1920 × 1080 and a phone viewport at 390 × 844 in Edge. Fixed the global phone rule that compressed Play to an icon. Confirmed the primary action above utilities. | Native sources add paging, selection controls and item sheets. The host lacks Xcode, Android SDK, Gradle and attached devices. Swipe cancellation, VoiceOver, TalkBack, AirPlay and Cast require device runs. |
| 2 · Watch | Breaking Bad lists owned seasons 1, 2, 3 and 5. The Pilot still opened the correct episode route, hero, synopsis and player target. Main credits show portraits and character names. Shōgun displayed one logo and a neutral background wash. Verified the one-season selector disappears. Arrival used a landscape hero. Foundation (2021) was present in the enriched sample. | The 302-byte Pilot stub cannot decode. The supplementary test clip below verified real video playback. Live director retrieval remains unproved without provider credentials. |
| 3 · Collections and Read | Inspected Batman, Dune, The Expanse and Sample Course. The Expanse advanced from Leviathan Wakes to Caliban’s War. Filtering to Audiobooks selected the recording and changed Read to Listen. Fixed cover overlap. The course workbook appeared as a square resource alongside smaller extras. Dune opened its generated EPUB page. All 60 series geometry checks passed across 20 viewport sizes. | Personal sort is browser-local per profile and collection. Cross-device sync, a second profile, editor limits and very large lists were not exercised live. Sequence search operates on delivered windows. |
| 4 · People and Listen | Frank Herbert shows his portrait, roles, life dates and location. The phone Works list presents distinct movie, audiobook and book destinations. Project Hail Mary displayed English text and one MP3 file-details block with three tracks. In Now Playing the browser reported a ready audio element with advancing playback on track three. | A correct synopsis does not prove a correct edition. The existing fixture still has Italian cover lettering. The first track also showed an implausibly long duration in Now Playing. |
| 5 · Cross-checks | Opened software Credits and Documents. The shared workbook links to Sample Course. A separately generated 26-second H.264/AAC color-bar clip and English SRT were ingested under Videos. The browser reported readyState 4 and playback at 3.87 seconds, with the subtitle visible. | The clip and sidecar are QA additions outside the baseline manifest. No real library was reset. |

## Artwork and metadata

The offline replay used the original cached detector outputs. All six policy tests passed. Of 225 holdout backgrounds, 202 were usable, 20 declined and three previously identified tight cases remained. The selector chose 58 images and kept 55 preferred originals. The local library replay evaluated 84 backgrounds, chose 37 and declined 11 candidates. Cowboy Bebop had no acceptable crop in that set.

The live browser implements a narrower check. It compares local logo alpha edges to the managed background rendition, skips duplicate overlays only for a high-confidence visible match and samples local colors. The initial browser check flagged 16 unmarked cases. At the selected 0.46 threshold the trimmed detector identified 12 of 33 marked examples and flagged zero unmarked examples in the same calibration set. Only 208 backgrounds had a comparable logo. The detector can miss embedded text. The complete face, OCR, alternate selection and server-side geometry pipeline is still outstanding. These numbers are not independent validation on unseen artwork.

Episode enrichment uses direct TMDB matches or a verified crosswalk. It checks response identity, checks current ownership context before replacement and separates unknown responses from a verified empty roster. A director is shown on episode selection only with episode evidence. The shared Credits tab accepts role, season and episode filters. New contract snapshots include nullable episode coverage. This build does not retroactively create provider evidence for old matches.

## Regression ledger

| Plan checks | Evidence and remaining checks |
| --- | --- |
| 01–04 | Existing source and service suites ran. The complete edit, history, review and stale-result journeys still need live acceptance. |
| 05–08 | Verified Credits, people, subtitles and representative series visually. Remaining checks include every attribution anchor, subtitle retry and permission-specific counts. |
| 09–12 | Verified audiobook playback and EPUB opening. Music reassignment, favorites, queue restoration, reader progress and comic/PDF reopening remain open. |
| 13–15 | Inspected the workbook link and localized Watch surface. Private search isolation, Taste voting, all receipt formats and every provider-link failure case remain open. |
| 16–18 | Used two disposable library instances and compared file hashes. Portable launch on a second host and both certificate paths remain open. |

The prior language replay recorded 17 English and one French MP3 extraction, 22 comparable ebooks with zero post-scoring ISBN conflicts and five changed selections among 15 cached audiobook searches. Those are earlier isolated replay results. This run did not prove a fresh end-to-end match for every test item.

## Build and verification ledger

The isolated .NET 10 solution restored and built without warnings or errors. The first complete solution run reported 30,526 passed, 89 skipped and five failures across 14 projects. Two repository-path checks passed when run in the real Git checkout. The ignored export had caused them to see the wrong paths. All eight queue measurement tests passed in isolation after one timing failure under load. Two Dashboard guardrails flagged translated strings from a concurrent edit and a misplaced global rule. Both were corrected in the export. The later complete Dashboard run passed all 11,530 tests including two new filter tests.

After the final episode sheet and return navigation adjustment, the Web build had zero warnings and errors, 1,282 focused tests passed and Edge passed all 60 series layout checks again. Selecting the episode logo returned to the show route with both first-season episodes still available. The phone sheet displayed the title once. There was no second full solution run after these focused checks.

The two editor branch changes were already represented in main. The editor navigation patch was equivalent and the two collection-position patches had matching zero-context patch IDs. A trial merge would only add conflict markers around the existing Tuvima footer strings. The integration merge retained main's source tree. Concurrent matching, artwork and other changes in the checkout were excluded from the reviewed patch.

The live browser also passed a synthetic touch sequence on The Expanse. Vertical movement kept Leviathan Wakes selected, a swipe left advanced to Caliban’s War, and a swipe right returned to Leviathan Wakes. Filtering to Audiobooks changed the primary button to Listen. These checks used the browser touch event path. They do not establish native gesture behavior.

In [GitHub Actions for the implementation commit](https://github.com/Tuvima/tuvima-library/actions/runs/49733075174), the iOS simulator build and test step passed. Android application and unsigned release builds, API v1 conformance and the TV web contract checks passed. The formatting job flagged brace, import and whitespace issues in the combined local commits. The follow-up applies the repository formatter to those files. Hardware gestures and receiver compatibility remain unverified.

The final browser pass found a scoped rule limiting desktop episode stills to 224 pixels. After correcting it, the stills measured 378 pixels at 1920 wide, 277 at 1100 and 339 at 910, fitting four, three and two columns respectively. At 390 wide the list was vertical with the date and title beside a 148-pixel still. More expanded the show synopsis from 81 to 954 pixels and Less returned it to 81. The final solution build had no warnings or errors, 197 UI tests and 59 provider tests passed, and the local formatter passed on the 31 flagged files.

## Final interaction checks

Clicking Read on the Batman series initially left the overlay open. The hero emitted the selected member, but the detail page had no listener. Connected the callback and added two reader navigation tests. The isolated Web build succeeded and all 70 collection and group tests passed. In Edge, the Batman hero then opened issue 404, The Expanse opened the Leviathan Wakes ebook, and switching to Audiobooks and pressing Listen opened the corresponding recording with playback advancing past two seconds. The one-page Dune sample and the workbook PDF reopened. These samples cannot prove multi-page resume.

The new offline replay extracted 85 baseline files, including 17 English MP3s and one French MP3. All 22 comparable ebooks passed the ISBN consistency check after scoring. Five of 15 cached audiobook results differed from the stored matches. No provider refresh was applied to the running fixture. All 244 original hashes still matched. A separate generated FLAC streamed successfully but remained absent from Songs. The existing song's Favorite action toggled on and off. Taste showed names and the seven checked Credits navigation targets existed.

## Local evidence

The ignored `.tmp/detail-qa` directory holds the manifest reports, browser captures and test logs. Key evidence includes `prior-fixture.json`, `playback-manifest.json`, `qa-clip-playing.jpg`, `qa-experience-book.jpg`, `qa-experience-audio.jpg`, `qa-verify-filtered.jpg`, `qa-more-credits.jpg`, `v3.json` and `iso-tests.log`. The local Dashboard uses the isolated export under that directory to avoid incorporating simultaneous editor and matching changes.
