# Recording fingerprint calibration

The command-line tool marks a match as a **strong candidate** when its score reaches 0.98 and it leads the next distinct recording by at least 0.10. A single candidate needs only the score. Repeated hits for the same recording count once. The result is a review hint. A person still checks the recording and separately verifies the edition before saving an edit.

## Decision and evidence

The original cutoff of 0.90 accepted ten of ten changed endings in the holdout as strong matches. At 0.98 all ten went to review. Five additional genuine re-encodings also went to review. The higher cutoff is appropriate when a mistaken recording ID can propagate to multiple albums.

| Held-out cases | Count | Correct strong at 0.90 | Wrong strong at 0.90 | Correct strong at 0.98 | Wrong strong at 0.98 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Known originals | 12 | 12 | 0 | 12 | 0 |
| Re-encodings | 33 | 31 | 0 | 26 | 0 |
| Indexed alternate takes | 10 | 10 | 0 | 10 | 0 |
| Absent takes, changed endings and tied IDs | 30 | 0 | 10 | 0 | 0 |

The 85 holdout cases produced 48 strong correct suggestions, 29 reviews and eight empty results. The cases share source recordings and are correlated. These counts cannot predict a population error rate. The test uses separate spoken takes as controls for alternate performances. The legacy `live` bucket includes these controls, edits and ambiguous IDs. A [separate holdout of 311 labelled concert tracks](audio-concert-validation.md) tests the fixed policy on real live recordings. The upstream fingerprints test the same reference against WMA at 160 and 32 kbps and Vorbis at 64 kbps. All three re-encodings remain visible for review at the new cutoff.

The evaluator tried 20 score and lead combinations on 160 training cases, minimizing wrong strong matches before maximizing correct ones. It kept the closest original policy on ties. Score 0.95 still made two training errors. Score 0.98 made none and retained 96 correct strong matches. Multiple leads tied, so the existing 0.10 lead stays. The holdout contains the final two speakers and all upstream cases. No speaker or reference recording is shared with training.

## Repeat the evaluation

Run from the repository root with Python 3.10 or newer. The checked-in fixture contains only local test identifiers, labels and comparison scores. It needs no credentials, network, media or hardware.

```sh
python3 tools/audio_calibration.py --fit tools/fixtures/audio-calibration.json
python3 -m unittest discover -s tools -p 'test_*audio*.py'
```

To rebuild, download [FSDD v1.0.10](https://codeload.github.com/Jakobovski/free-spoken-digit-dataset/zip/refs/tags/v1.0.10) as digits.zip and [AcoustID test vectors](https://raw.githubusercontent.com/acoustid/acoustid-server/321e7d23d02aeedb3f077f1d0d058901ebe8f893/tests/__init__.py) as vectors.py. The builder verifies both file digests and reads integer literals without executing the external file. Use FFmpeg with Chromaprint, MP3, AAC and Opus support. The reference run used FFmpeg 7.1.5. Encoder versions may change scores.

```sh
python3 tools/audio_benchmark.py digits.zip vectors.py > local-reports.json
python3 tools/audio_calibration.py --fit local-reports.json
```

[Free Spoken Digit Dataset](https://github.com/Jakobovski/free-spoken-digit-dataset/tree/v1.0.10) by Zohar Jackson and contributors is licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). The derived speech score data in the fixture is shared under the same licence. Fifty utterances per sequence give ten distinct sequences for each of six speakers. Five serve as references and five as alternate takes. The changed-ending control replaces the last 15 percent with the end of another take. The duplicate-ID control assigns the same fingerprint to two identifiers. This experiment splits by speaker independently of the dataset's digit-classification split.

[AcoustID server test vectors](https://github.com/acoustid/acoustid-server/tree/321e7d23d02aeedb3f077f1d0d058901ebe8f893/tests) are by Lukas Lalinsky under the MIT licence. No source vectors or audio are bundled. The offline scorer implements the pair comparison in [pg_acoustid](https://github.com/acoustid/pg_acoustid/blob/master/acoustid_compare.c) with an offset limit of 80. It matched the reference C routine exactly on 75 vector comparisons and 4,000 generated integer-array checks. Service search, duration filters and mappings from tracks to recording IDs can change the actual candidate list.

## Validate a separate library

For service-level testing, use independently labelled reports from authorized lookups. Include real studio and concert versions, compilations and cases where the correct recording is absent. Keep related versions together and reserve an untouched test split. Each row needs `kind`, the ground-truth `recording_id` or null if no match should be accepted, and the returned `report`. For fitting also include `split` (train or test) and a stable source `group`. Never commit private reports. The evaluator ignores supplied review labels, checks the expected IDs and counts false strong suggestions. It cannot change runtime thresholds or write tags.

## Separate local pressure check

The 30-second FFmpeg probe on local storage recorded zero progress gaps over one second both alone and during analysis. Worst intervals were 285 and 293 ms respectively. Analysis measured 469 windows in 7.55 seconds. These are process timings. Sound ranking stays opt-in pending listener preferences and actual NAS playback checks.
