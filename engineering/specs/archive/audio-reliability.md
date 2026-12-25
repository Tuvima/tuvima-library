# Audio reliability and discovery

Status: Built

Version: 1 · Last updated: 2026-12-25 · Related docs: [Calibration](../audio-calibration.md) and [concert validation](../audio-concert-validation.md)

Implementation closed 2026-12-25. The [shared acceptance guide](../../validation/device-and-listening.md) covers the remaining physical playback, storage and listener checks. These checks are pending. Closing implementation does not certify a device or enable sound ranking by default.

[Implementation #1713](https://github.com/Tuvima/tuvima-library/pull/1713), [calibration #1718](https://github.com/Tuvima/tuvima-library/pull/1718), [AAC timing #1719](https://github.com/Tuvima/tuvima-library/pull/1719) and [concert validation #1722](https://github.com/Tuvima/tuvima-library/pull/1722) merged. Keep the 0.98 score and 0.10 lead for manual recording review. The [concert report](../audio-concert-validation.md) covers 311 labelled tracks. No fingerprint authorizes a tag write or determines an edition.

## Product walkthrough

1. A collector previews credit changes for a soundtrack, keeps separate editions and can recover the original file. Linked folders stay untouched.
2. A listener chooses the storage cost of new downloads. The same album should play in order without breaks on a phone in airplane mode. A single audio file with a track list should seek and resume like individual songs.
3. A phone user edits a playlist, hands a long queue to another device and returns to the same place after an audiobook. Existing navigation stays familiar.
4. A listener finds similar music even when tags differ. The Library explains when it compared sound and keeps recommendations local. Sending fingerprints for identification requires separate consent.
5. A household can later use compatible players without expanding anyone’s library access.

## Work packages and acceptance

1. Catalog and Media Editor. Test round trips, unknown data, locks, rollback, roles and edition identity on disposable files.
2. Playback and downloads. Check sample continuity, album gain, interrupted transfers and quality-specific output. Require physical checks before claiming device parity.
3. Native editing and browsing. Test permissions, retries, conflicts, playlist exchange, 1,001 entries and offline membership changes.
4. Analysis and discovery. Compare rankings in blind trials, check resource impact, isolate profile data and retain tag fallback.
5. Compatibility. Gate read-only OpenSubsonic, casting, automotive and advanced outputs on client, licensing and device tests.

## Pilot and rollback

Use disposable managed copies. Leave linked folders and the shipped Music allowlist unchanged. Test one format and one new field at a time in the Music section of `config/writeback-fields.json`. The portable fields are `album_artist`, `composer`, `disc_number`, `disc_count`, `disc_track_count`, `isrc`, and the recording, release, release group, release track and artist identifiers listed in `PicardIdentifiers.Keys`. ID3v2.3 cannot safely carry all repeated values. A conflicting multi-credit edit should fail.

A portable write stages the new file and checks requested fields before replacing the working copy. Allow space for two temporary full copies and one retained original per path. The first successful portable write saves the pre-edit file with a `.tuvima.original` suffix. Subsequent writes keep that first snapshot. If a track is renamed, moved or replaced, archive its snapshot with it. To roll back, disable write-back, stop the Engine, preserve the current file separately, verify the snapshot belongs to that recording and copy it back under the original media name. Reinspect before resuming writes. This is manual recovery. The ordinary tag path uses its existing temporary backup.

Place a single-file CUE beside the matching FLAC, APE or WavPack file. Reinspect the asset. Embedded chapters take precedence. Check seek, next and previous before and after downloading. These ranges share one asset. Gain defaults to Off. Track and Album modes attenuate only. Small requests 64 kbps AAC, Balanced uses the existing 96 kbps profile and Lossless requests FLAC. FLAC cannot restore detail from a lossy source. Existing downloads retain their selected format.

Run `python3 tools/playlist_m3u.py --help` for importing and exporting authorized playlists. Work identifiers refer to this Engine. Review unresolved line numbers before retrying. The importer skips repeats and never opens paths in the playlist.

Local similarity is optional. Enable `analysis.local_sound` in `config/music-radio.json` for trials with FFmpeg spectral analysis. Turn it off to use tags alone. A trial analyzes at most 30 seconds per track with a 15 second time budget. Check CPU, IO and playback stalls before expanding the pilot.

Run `python3 tools/audio_identity.py FILE` with a local Chromaprint-capable FFmpeg installation to inspect a fingerprint locally. With an authorized application key in `ACOUSTID_CLIENT_KEY`, the explicit `--send-fingerprint-to-acoustid` option sends the fingerprint, duration and key to AcoustID. The [offline calibration](../audio-calibration.md) sets a minimum score of 0.98 and a 0.10 lead over the next recording. Inspect candidates manually. No album assignment or tag write follows a match.

## Using the preview

In Media Editor, review the saved metadata against each managed file. Change, unchanged, locked, conflicting, excluded and unsupported rows have different outcomes. The file selection approves the displayed set of eligible changes for that version. A changed file or changed proposal requires another preview. Linked folders remain read-only. Duplicate choices belong to the active profile and never remove a file. The comparison covers the selected work and its direct children. A shared recording is insufficient evidence for an exact release.

In Listen, use a field in Songs or type a query such as `composer:Earth, Wind & Fire`, `mood:calm`, `release type:EP` or `appearances:Guest Name`. Primary searches use album artist when available. Appearances require a different known album artist. Album editions use release IDs and separate detail links. Missing or contradictory identity data needs review before relying on a grouping.

The phone album Radio button queues the initial batch from the Engine. Automatic gain chooses album gain for album queues and track gain for mixed play. Missing gain is neutral. Crossfade is off. Browser sound controls require Web Audio and a local output. The browser preloads a successor but native browser decoding and buffer scheduling determine the actual boundary. Android uses Media3 and a session equalizer when supported. iOS stages an AVQueuePlayer item and applies its mix where the platform supports it. A codec in a file or stream cannot prove the sample rate or format at a Bluetooth or USB output.

Original copies eligible mono or stereo MP3, FLAC, AAC, AAC in M4A and 16-bit PCM WAV. A failed compatibility check leaves the choice of another profile to the listener. The downloaded manifest stores the variant, source hash when known, bytes, format, gain, chapters and available lyrics up to 128 KiB. Download sync checks saved lists on foreground activation and after editing. Existing network restrictions apply. Removing a member does not delete a copy someone still needs. Use Downloads to remove files. The device can keep Favorites as well as regular and smart playlists. Advanced rule groups stay in the Dashboard.

New pairings must opt into `playlists.write`. The phone sends the expected profile, a stable playlist ID and revision to the existing Engine. Conflicts require reloading the latest revision before reapplying. Save to Library explicitly replaces the profile's shared queue. Resume music uses the device's saved order. Opening a different profile or another server must never restore that queue.

## Verification and promotion

- Run `python3 -m unittest discover -s tools -p 'test_*audio*.py'` with FFmpeg and FFprobe available. The readback fixture is split at sample 2,048, then both halves are decoded and compared to the original. A truncated stream must fail. This verifies lossless decoding separately from player transitions.
- To check an aligned digital capture, run `python3 tools/audio_continuity.py REFERENCE CAPTURE`. Supply separate track files in order instead of a capture to check the decoder. Record the first mismatched frame and total length. Keep the rate and channels fixed and disable gain and EQ. An analog capture needs separate timing analysis.
- Paste the candidate JSON from the consented lookup into the file's recording review. Keep private fingerprints out of reports. Run `python3 tools/audio_calibration.py REPORTS.json` on labelled results covering known recordings, re-encodings and live takes. Each row in the array has kind (`known`, `reencoded`, `live`), expected `recording_id` or null and the returned `report`. Missing categories or a false strong match fail the check. Synthetic response tests verify counting only.
- For sound comparison, keep `analysis.promote_sound` off. With local analysis enabled, compare both lists from the same song before revealing their identities. Record preferences separately. Run `node tools/Measure-MusicDiscovery.mjs PLAYBACK ANALYSIS` with two local files at least 30 seconds long on the target NAS. Compare stalls with and without analysis during real playback. Enable promotion only if listeners prefer the sound ranking and stalls do not increase. Disable promotion to roll back while keeping local trials available.
- For the [OpenSubsonic pilot](https://github.com/opensubsonic/open-subsonic-api/blob/main/LICENSE), the specification uses Apache 2.0. The independent Python standard-library adapter includes no third-party client code. Supply an authorized profile bearer token in `TUVIMA_PROFILE_TOKEN` and a distinct random local API key of at least 32 ASCII characters in `TUVIMA_PILOT_KEY`. Run `python3 tools/open_audio.py` on the Engine host. Use a local JSON client at `http://127.0.0.1:4533` with only the pilot key. The subset supports ping, extension discovery, song search and direct audio byte ranges. No edits, remote listeners, redirects, favorites or scrobbling. The adapter rechecks the manifest for each song and refuses Vault, unknown visibility and non-music results. Stop the adapter when testing ends. The local protocol tests use a controlled upstream. They do not establish compatibility with every OpenSubsonic app.

## Device checks

Capture real output for CUE and separate tracks, verify encoder padding, compare gain across album transitions and interrupt playback. Cold-launch both phone apps in airplane mode with complete and partial downloads. Verify wired, Bluetooth, USB, casting, CarPlay and Android Auto independently. Record the device, OS, build, route, sample rate and failing file. Leave advanced EQ, exclusive DAC access, multiroom and additional scrobblers deferred under the approved demand and listening criteria.
