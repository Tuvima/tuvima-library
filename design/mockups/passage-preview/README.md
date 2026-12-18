# Continue in the other format

Isolated design experiment. No application routes, background work, network providers, data store or saved progress. No live media. The bottom bar stands in for one shared player. It plays generated speech by default. Local recording review is opt-in and never changes personal progress.

## Try the generated samples

1. **Continue in audiobook** from the ebook card. Check the passage, match label and proposed time. Cancel leaves the player alone. Confirming starts the sample at five seconds in section 6. Resume listening still goes to section 13.
2. **Continue in ebook** from the audiobook card. Check the possible match and confirm. The excerpt opens at volume II, chapter I, paragraph 1. Resume reading still opens volume I, chapter I, paragraph 2.
3. Choose **1831**. No transfer is offered even though the opening words match. Both formats keep their own Resume action. Switch back to 1818 to see the original saved places.

From the checkout root, use Node and an FFmpeg build with the local Flite filter. No third-party assets need to be fetched.

```sh
cd design/mockups/passage-preview
node --test passage.test.cjs
node generate.cjs
python3 check.py --serve
```

Open the printed loopback address. Stop with Ctrl+C. For scripted Chromium checks use `python3 check.py` with Python Playwright and Chromium installed. This starts and stops the same allowlisted server. Generated clips and screenshots stay in ignored `.tmp/passage/`. The mock uses the checkout's fonts and tokens.

## Check the reader and the saved places

From the checkout root after assembling the solution, run the following. The reader check uses the existing Node Playwright harness. Set `CHROMIUM_PATH` to the browser executable if using system Chromium.

```sh
node design/mockups/passage-preview/reader-check.mjs
dotnet test tests/MediaEngine.Api.Tests --no-build --filter "FullyQualifiedName~PassagePreview_"
```

The real Dashboard JavaScript adapter selects the passage in a generated EPUB. A fresh phone-sized browser restores that range after a font and line spacing change. A 403 must refuse restoration. This is a test server with a stand-in for the Dashboard host. The EPUB is an excerpt fixture with layout filler. Its CFI belongs only to that file.

Separately, Engine tests use the existing progress write handler and reopen a temporary SQLite store. They check the reading locator and listening time remain separate for two profiles. Fresh requests exercise the resource checks for both assets after hiding either library. No code connects these checks to the mock. Production still needs both resource checks in the same authorized request before preview and again on confirmation.

## Review the actual narration locally

Use only authorized local copies from [LibriVox 2030](https://librivox.org/2030), [Internet Archive item frankenstein_cs_librivox](https://archive.org/details/frankenstein_cs_librivox). Confirm the reader is Cori Samuel and the text is the 1818 edition. Check the spoken words and note the start in milliseconds from each individual MP3, including its introduction.

1. In `frankenstein_06_shelley.mp3`, find volume I, chapter I, paragraph **2**.
2. In `frankenstein_13_shelley.mp3`, find volume II, chapter I, paragraph **1**.
3. Run the following from the mock folder with the two measured starts. Remove `--serve` to exercise the five browser layouts automatically.

```sh
python3 check.py --serve --recordings "$MP3_FOLDER" --start-ms "$SECTION_06_MS" "$SECTION_13_MS"
```

This reads at most the first MiB per MP3, accepts starts within 90 seconds, and decodes five seconds per cue into memory. A missing or incomplete sample stops the run. The two clips have a distinct identity based on the selected offsets and decoded bytes. The player starts at clip zero and the label shows the source offset. The two hand-entered candidates are always marked **Possible**. No filename, digest or browser test establishes provenance or spoken-word accuracy. If either is doubtful, cancel and leave it unpaired. Do not commit any audio.

## What the fixture establishes

[Project Gutenberg #41445](https://www.gutenberg.org/ebooks/41445) identifies the 1818 text. Its [HTML transcription](https://www.gutenberg.org/cache/epub/41445/pg41445-images.html) restarts chapter numbering by volume. [LibriVox #2030](https://librivox.org/2030) credits Cori Samuel and the first edition. The catalog starts with dedication/preface and four letters. Its linked source differs from Gutenberg. Matching headings establish candidate sections only. [Gutenberg #42324](https://www.gutenberg.org/ebooks/42324) is the 1831 revision. Its [chapter I opening](https://www.gutenberg.org/cache/epub/42324/pg42324-images.html) demonstrates why shared words cannot identify the edition.

| 1818 paragraph opening | LibriVox section and catalog length | Generated sample interval, seconds |
|---|---|---|
| I, chapter I, paragraph 1 | 06 · 19m 58s | [1, 4) |
| I, chapter I, paragraph 2 | 06 · 19m 58s | [5, 9) |
| II, chapter I, paragraph 1 | 13 · 13m 41s | [1, 4.5) |

In the default run three short public-domain openings are spoken locally by Flite. Each sample cue includes a brief trailing pause. No recording, complete book, EPUB spine identifier, real CFI or real audio timestamp is included or inferred. The coordinates are fixture-local. High confidence denotes a hand-authored cue. Possible is a simulated lower-confidence case for testing review, not a score from an alignment system.

Steps 1–2 use a unique paragraph or half-open time interval inside the fixed pair. The reverse lookup returns the paragraph opening. Missing, overlapping or repeated matches are refused. Confirmation checks the reviewed result again and returns a destination only. Step 3 changes the edition identity. Frozen resume examples stay independent. Profile and area checks are negative fixtures, never access authority.

[Storyteller](https://storyteller-platform.dev/docs/welcome/) motivates passage-level correspondence. The [BookBridge discussion](https://www.reddit.com/r/audiobookshelf/comments/1uli1f2/) motivates distinct progress for each reader. Neither integration nor any device protocol is assumed.

## Current boundaries and follow-up

- Existing anchors are [#1364](https://github.com/Tuvima/tuvima-library/issues/1364) and [#1388](https://github.com/Tuvima/tuvima-library/issues/1388) for identity risk and [#1055](https://github.com/Tuvima/tuvima-library/issues/1055) for identifying the two formats. These are adjacent issues. This demo resolves none of them.
- In the checkout, `BookReader.razor` saves Foliate CFI and reading progress by asset. `PlaybackSessionController.cs` handles audiobook starts and chapters. No existing cross-format passage transfer was found. Keep those flows and the single `PlaybackShell`. Use first-party controls if implemented (ADRs 0002, 0004, 0017).
- Before any integration, agree **06** on verified edition, recording and asset revision identity, **04** on one-time navigation without changing either resume or recording a preview as personal activity, and **07** on stable reader locators. No transfer by title, QID, chapter ordinal or percentage.
- Revalidate active profile, access to both items and Vault boundaries in the Engine before lookup and again at use. Discard stale choices on profile, scope or asset change. Keep processing local (ADRs 0005, 0007, 0011, 0015).
- Remaining acceptance includes approved paired excerpts with measured timing, omissions and repeated lines, real reader and player navigation, restart and concurrent-device progress, access changes, phone hardware and remote navigation. This demo proves none of those. No scene AI, car or movie work.

**Summary.** A person can inspect a suggested passage, decline it, or try it once. The two original saved places remain available.
