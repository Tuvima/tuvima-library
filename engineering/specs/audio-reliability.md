# Audio reliability and discovery

Status: In progress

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

Run `python3 tools/audio_identity.py FILE` with a local Chromaprint-capable FFmpeg installation to inspect a fingerprint locally. With an authorized application key in `ACOUSTID_CLIENT_KEY`, the explicit `--send-fingerprint-to-acoustid` option sends the fingerprint, duration and key to AcoustID. The score and margin thresholds are provisional. Inspect candidates manually. No album assignment or tag write follows a match.

## Completion summary

The pilot covers portable tags, manual recovery, CUE navigation, gain, download choices, long queues, playlist exchange and optional local analysis. Physical devices, separate-file sample continuity, broad tag preservation, Media Editor previews and duplicate decisions remain open. Native playlist editing, durable handoff, automatic download sync, browse parity and discovery trials remain open. Compatibility work follows the listening checks.
