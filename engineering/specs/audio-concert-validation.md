# Concert fingerprint validation

The existing 0.98 score and 0.10 lead passed a separate test on 311 live concert tracks. When the correct ID was missing, **zero other recordings received a strong recommendation**. Keep the [review policy](audio-calibration.md) unchanged. These results test separation between performances. The closest wrong candidate scored only 0.275, so the old 0.90 cutoff would also have rejected every wrong candidate here.

## Results

| Query | Correct strong | Wrong strong | Manual review | No positive score |
| --- | ---: | ---: | ---: | ---: |
| Published fingerprint, target present | 311 | 0 | 0 | 0 |
| Middle excerpt, target present | 311 | 0 | 0 | 0 |
| Published fingerprint, target removed | 0 | 0 | 306 | 5 |
| Middle excerpt, target removed | 0 | 0 | 311 | 0 |

The full query uses all 221 fingerprint words from an approximately 30-second clip. The shorter query keeps 160 consecutive words starting at zero-based position 30. Removing the target excludes that ID before ranking and preserves the two best competitors for the margin check. The maximum other-track score was 0.22216 for full queries and 0.275 for excerpts. The 1,244 decisions reuse 311 sources. They are correlated.

### Same artist and song, different performance

The following pairs scored zero in both directions. Dates come from the release labels. Four pairs have two concerts in the selected set. The last two compare a Monty Hall concert with a different WFMU session in the wider catalogue.

| Artist | Song | Earlier performance and FMA ID | Later performance and FMA ID |
| --- | --- | --- | --- |
| Zikrayat | Doulab Nahawand Murassaa | Golden Festival 2009 · 006342 | Golden Festival 2013 · 080672 |
| Yale Women's Slavic Chorus | Svatba | Golden Festival 2010 · 024708 | Golden Festival 2016 · 131951 |
| Rakiya | Sweet Girl | Golden Festival 2012 · 060537 | Golden Festival 2014 · 098302 |
| Loretta Kelley | Traskjen, Telegangar | Golden Festival 2010 · 025229 | Golden Festival 2017 · 151275 |
| Sunshine and the Rain | Too Much Too Soon | WFMU 2015 · 127328 | Monty Hall 2016 · 137607 |
| Silver Apples | Fractal Flow | WFMU 1997 · 018292 | Monty Hall 2016 · 148247 |

## Sources and limits

The public [FpNR-bench](https://github.com/Elinteger/FpNR-bench/tree/ed5b7f886a9e416bdb410328c03b80203f8a1d03) benchmark supplies the [FMA track metadata](https://github.com/Elinteger/FpNR-bench/blob/ed5b7f886a9e416bdb410328c03b80203f8a1d03/data/fma/benchmark_metadata.csv) and [precomputed Chromaprint database](https://github.com/Elinteger/FpNR-bench/blob/ed5b7f886a9e416bdb410328c03b80203f8a1d03/data/db/chromaprint/chromaprint_db.json). The underlying [Free Music Archive dataset](https://github.com/mdeff/fma) supplies the recording labels. No audio was downloaded, played or sent to a service. The frozen results contain only FMA IDs and numerical scores.

The tool joins all 10,000 rows by track ID and checks the title against the fingerprint record. Four clips are below the lookup minimum of ten seconds, leaving 9,996 eligible references. The 311 selected tracks have 120 distinct artist names and 81 album labels. Selection requires the word “live” and an explicit venue or festival in the album title. This keeps spoken material such as stage banter (024701) and an introduction (060872) in the album cohort. The venue list covers Golden Festival, Monty Hall, Blues Alley, Gardner Museum, OCCII, Cake Shop, Issue Project Room and Auditório Carlos Paredes. The test uses FMA IDs as local labels. It does not resolve MusicBrainz editions.

The positive cases reuse a stored fingerprint or a slice of it. They verify retrieval and alignment. They cannot establish recognition rates for new microphone captures, audience noise, alternate mixes or independent re-encodings of those performances. The absent cases and cross-date comparisons test rejection of other recordings. Neither test invokes the hosted AcoustID index or its recording mappings.

## Reproduce

CI replays the recorded scores through the production classifier using standard Python only. The fixture stores each track's full and excerpt cases in that order. Each case contains the target score followed by up to two positive-scoring rivals. Pair keys are reference ID followed by query ID.

```sh
python3 -m unittest discover -s tools -p 'test_*audio*.py'
```

For an independent rebuild, save the CSV and JSON linked above in a temporary directory. Use Python 3.10 or newer with libchromaprint available. Run from the repository root, substituting the actual paths. Both files are checked against pinned SHA-256 digests before parsing. The script only reads local files.

```sh
python3 tools/audio_concert.py /tmp/benchmark_metadata.csv /tmp/chromaprint_db.json --verify tools/fixtures/audio-concert.json
```

The scorer considers shifts up to 80 words. The shortlist discards pairs that cannot satisfy the scorer's minimum alignment vote count even at the largest shift. Every retained pair goes through the same comparator as the original calibration. The strongest two competitors are sufficient because the decision uses only the top score and its lead over the next distinct ID.
