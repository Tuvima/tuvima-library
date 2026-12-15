# Windows local testing

From a source checkout, double-click [Launch-Library.bat](Launch-Library.bat). Press Enter for a normal launch. Use **Q** to leave the menu. The launcher restores dependencies, builds both apps, waits for them to start and opens [the Dashboard](http://localhost:5016). Keep the window open while testing. Press Ctrl+C to stop both apps before switching modes.

The Dashboard connects to the Engine on `http://localhost:61495`. Normal launches also enable `https://localhost:61494` when the .NET development certificate check passes. A missing or expired development certificate leaves the Engine on loopback HTTP. The launcher leaves Windows certificate trust and Dashboard network settings unchanged.

If a reset finishes but startup fails, choose **1. Launch** to retry. The previous database location appears in the Engine output log for the reset run.

| Choice | What happens | Direct command from the repository root |
| --- | --- | --- |
| 1. Launch | Uses the current database and configuration. Normal scanning and scheduled work continue. | `tools\Launch-Library.bat Normal` |
| 2. Re-ingest | Takes a SQLite backup, clears the media catalogue in the existing database and lets startup scan the configured folders. Keeps users, setup, access, configuration, keys and View items. | `tools\Launch-Library.bat Reingest` |
| 3. Test media | Creates a separate library with setup complete, a local Test Owner and generated files. Choose all media or a single type. | `tools\Launch-Library.bat Test all` |
| 4. New database | Moves the previous database aside. Starts setup again without accounts, profiles or history. Keeps configuration files, saved provider keys and media folders. | `tools\Launch-Library.bat Fresh` |

**Reset choices affect your current library.** Re-ingestion requires typing `REINGEST`. Expect to lose edits, collections, playlists and progress tied to the cleared titles. Connect the folders first. Normal file handling policies still apply during the scan. A new database requires typing `NEW DATABASE`. Both options put the previous database beside the active database folder under `.data/database-before-*`. The launcher prints its location. Keep the copy private. It contains account data and requires enough free space. Neither option deletes source media or clears configuration files.

The root `Launch-Library.bat` and `Reset-And-Launch-Library.bat` remain shortcuts for choices 1 and 4. Run `tools\Launch-Library.bat --check` to check SDK selection without starting either app. Install the .NET 10 SDK specified by `global.json`. If that SDK is unavailable on the system, the launcher also checks for an existing checkout-local SDK in `.tmp\ingestion-qa\dotnet`.

## Sample libraries

**All media** uses the full development catalogue. Check Dune across books, narrated editions and movies, Breaking Bad across seasons, and 8 Mile alongside its soundtrack and subtitles. The sample course has a workbook. Personal Space has photos, videos, two receipts with the same filename in different folders, a searchable PDF and a scanned PDF. Eight synthetic clips belong to a separate local-only Vault with no access granted by the generator. Check that private clips and receipt text stay out of public search. The single-type choices and repeatable ingestion benchmark keep the smaller sample set.

Run `tools\Launch-Library.bat Test` for the media picker. Use `all`, `books`, `comics`, `movies`, `tv`, `music`, `audiobooks`, `videos`, `youtube`, `personal_photos` or `personal_videos` to skip the picker. For example, `tools\Launch-Library.bat Test movies` includes the movie sidecars. Append `-NoBrowser` to keep the browser closed.

Each test launch uses a fresh folder under `.tmp/launch/` for data, files, settings and logs. The test Dashboard only listens on this computer. It uses the normal local account flow. The generator includes difficult matches and synthetic video containers without playable footage. Use these samples to check ingestion, artwork, browsing and review. Configured providers may receive lookups and consume quota. The isolated configuration can contain encrypted copies of saved provider credentials. Keep the folder private and remove the individual run folder when done, with the apps stopped.

## Other tools

| Task | Where to start |
| --- | --- |
| Measure ingestion and compare runs | `Run-IngestionBaseline.ps1`, `Compare-IngestionCoverage.ps1`, `Test-IngestionCatalogue.ps1`, `New-IngestionRegressionSample.ps1` |
| Generate a larger fixture | [Synthetic library instructions](synthetic-library/README.md) |
| Run specialized QA | `Run-RealMediaHarness.ps1`, `Run-FullIntegration.ps1`, `Test-BookIngestion.ps1`, `Test-PersonEnrichment.ps1` and `test-data/`. Read each script first. Older integration scripts can modify the active library and require administrator access. |
| Check startup and performance | `Invoke-LaunchStabilityGate.ps1`, `MediaEngine.LaunchGate/`, `MediaEngine.PerformanceProbe/` |
| Maintain build outputs or fixtures | `Clean-RepoOutputs.ps1 -WhatIf`, `Update-ContractFixtures.ps1`, `Update-EngineSnapshots.ps1`, `Update-SchemaSnapshot.ps1` |
| Runtime dependencies | FFmpeg, Tesseract and AI runtime installers, probes and storage reports |
| UI and release checks | Browser validation scripts, design tokens, store assets and client packaging scripts |

Historical QA evidence remains in `reports/`. The old `full-test-*.bat` shortcuts have been retired. Use choice 3 to test generated files without targeting the active Engine.
