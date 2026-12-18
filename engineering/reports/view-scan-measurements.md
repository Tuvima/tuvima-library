# Measuring View scans

Use one isolated .NET test host per mode, count and layout. Set `TUVIMA_MEASURE_VIEW_SCAN=1` only for these runs. The default test suite skips the measurements.

```bash
dotnet build tests/MediaEngine.Api.Tests
export TUVIMA_MEASURE_VIEW_SCAN=1
for layout in wide deep
do
    for count in 100000 1000000
    do
        for mode in baseline stream
        do
            TUVIMA_SCAN_COUNT="$count" TUVIMA_SCAN_MODE="$mode" TUVIMA_SCAN_LAYOUT="$layout" \
            dotnet test tests/MediaEngine.Api.Tests --no-build \
                --filter FullyQualifiedName~ViewScanMeasurementTests \
                --logger 'console;verbosity=detailed'
        done
    done
done
```

The baseline materializes the path array, supported candidates and complete grouped result. Stream uses the production walker and its temporary sorted runs. Both receive identical generated names in reverse numeric order, either in one folder or distributed across a chain of 32 folders. The tests create the directories and generate file names in memory. They exercise path handling, sorting, spilling and grouping. They exclude file contents, network round trips, extraction and database work during timing. The first timing is a fresh process run followed by three warm runs. Peak RSS includes the test host and fixture setup. The first result is the first complete group returned to the indexer.

## Real catalogue runs

```bash
TUVIMA_MEASURE_VIEW_SCAN=1 TUVIMA_SCAN_COUNT=1000 TUVIMA_SCAN_MODE=catalogue TUVIMA_SCAN_LAYOUT=wide \
dotnet test tests/MediaEngine.Api.Tests --no-build \
    --filter FullyQualifiedName~ViewScanMeasurementTests --logger 'console;verbosity=detailed'
```

Catalogue creates one physical 32 × 32 JPEG per entry. Each has a unique four-byte comment. It runs an import, three unchanged rescans, a rescan with every hundredth file replaced, and cancellation during a final pass. The fixture uses the real SQLite repository and local extractors without FFmpeg. Observation writes count source rows with a refreshed index timestamp. First result measures the first such timestamp and is -1 if none were written. Hashed bytes count original payloads read through SHA-256. Additional metadata reads, database pages and filesystem cache effects require host I/O instrumentation.

Repeat with `TUVIMA_VIEW_FULL_EXTRACTION=1` to force extraction on every scan. This switch also works in the Engine. Removing it allows the next full scan to populate the cache. Hash verification always runs. A changed or ambiguous path, companion group, changed extractor or HDR detector version, changed file stamp or failed probe prevents reuse.

For a network trial set `TUVIMA_SCAN_MOUNT` to an existing absolute mount directory. The test creates and removes a uniquely named child there. SQLite and the temporary sort files stay on the test host. Increase the count only on a host with adequate free inodes, disk space and time. Keep hardware, extractor availability, mount settings and background workload fixed when comparing runs. Capture OS I/O and contention during simultaneous playback separately.

## Local smoke results

Linux x64, .NET 10.0.16 Debug, four shared CPU cores, a 16 GiB cgroup and concurrent build and test workloads. These timings varied under contention. Use a dedicated machine for a release decision.

The wide catalogue trial used 1,000 generated JPEGs (300,000 bytes hashed per completed pass). Import wrote 1,000 source observations in 7,325 ms with the first timestamp at 70 ms. Three rescans wrote zero observations and took 1,449, 765 and 1,305 ms. Replacing 1% wrote 10 observations in 749 ms. The cancellation trial returned after 126 ms with all 1,000 items intact. Peak process RSS was 278 MiB.

Forcing full extraction on the same generated data wrote all 1,000 observations on **every** pass. The warm median was 4,735 ms with full extraction and 1,305 ms with verification and reuse. Host contention varied between runs. The write counts are directly comparable. Repeat timings on a dedicated machine before estimating a speedup.

The million-name runs used the same 2.75 GiB managed heap cap for both grouping strategies (`DOTNET_GCHeapHardLimit=0xB0000000`).

| Generated names | Layout | Grouping | First run ms | Warm runs ms | Warm median ms | First group on first run ms | Peak RSS MiB |
| ---: | --- | --- | ---: | --- | ---: | ---: | ---: |
| 100,000 | deep | baseline | 4850 | 4789, 5853, 4656 | 4789 | 4844 | 488 |
| 100,000 | deep | stream | 1664 | 1727, 1208, 650 | 1208 | 1401 | 383 |
| 100,000 | wide | baseline | 2450 | 1720, 1973, 841 | 1720 | 2420 | 455 |
| 100,000 | wide | stream | 1808 | 1460, 464, 569 | 569 | 1248 | 267 |
| 1,000,000 | deep | baseline | 61383 | 60526, 60584, 51612 | 60526 | 61166 | 2547 |
| 1,000,000 | deep | stream | 19231 | 21974, 19918, 37156 | 21974 | 14690 | 288 |
| 1,000,000 | wide | baseline | 33078 | 32303, 22289, 48376 | 32303 | 33023 | 2602 |
| 1,000,000 | wide | stream | 17367 | 14233, 28777, 28262 | 28262 | 14590 | 313 |

Large physical imports, network storage and simultaneous playback still require dedicated measurements. Synthetic grouping times cannot establish end-to-end import or rescan budgets.
