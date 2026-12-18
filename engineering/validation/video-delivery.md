# Video delivery checks

Status — In progress. Use a disposable library, generated or licensed files and isolated test profiles. Keep results private. No physical device or competitor result is implied by a passing software test.

## What to check from the couch

1. In Watch, open the film and press Play. On a compatible screen the original HDR picture stays intact even when the sound needs conversion. Check the screen and receiver as well as Playback information (A–C).
2. Open Audio & subtitles. Both English tracks must be distinguishable and selectable. After preparation the file's preferred track should be the only HLS default. Switch tracks, seek, disconnect and reconnect. Listen for the identifying tones or words and check the position (C–D).
3. Select forced graphics, embedded text and locally staged downloaded text in turn. Check each cue against a visible clock, then repeat after a jump and reopening the film. A second profile must see its own timing (E).

## Repeatable matrix

Record the file SHA-256 and probe data, Engine commit, player build, OS, hardware, display mode, audio route, network limit and reported capabilities before each run. Never record grant URLs, tokens or library paths. Keep the client, display, receiver, media bytes and network identical within a comparison. Alternate player order. Mark missing combinations unavailable.

| Run | Inputs | Evidence and expected result |
| --- | --- | --- |
| A · Picture controls | Use the same HEVC Main 10 picture at 24000/1001 in MKV and hvc1 MP4 with the same AC3 track. Include SDR, HDR10 and an hev1 MP4 control. Test with and without advertised MKV support. | Verify a supported hvc1 MP4 plays directly. When repackaging HEVC inspect fMP4 pieces, hvc1 label, resolution, 23.976 frame rate and PQ for HDR10. Check decoded frames match the input. Repeat with a fresh browser session. |
| B · Dolby Vision | Separately probe P7 with compatibility 6, P8 with 1, P5 with 0, and a file with missing compatibility. Use a Dolby Vision display, HDR10-only display and SDR display. | On a 10-bit HEVC HDR10 player keep the P7 and P8.1 HDR10 base where supported. P5 has no HDR10 base. Check SDR conversion and colors on the display. A generic Dolby Vision report cannot prove support for a particular profile or enhancement layer. |
| C · Sound | Repeat A and B with TrueHD or DTS-HD Master Audio plus AC3 5.1, both English and identically named. Reverse order and default. Try both defaults and neither. Add French as a control. Run stereo, DD 5.1 ARC and a capable receiver on a verified route. | Capture the native capability report separately from the receiver indication. Check direct playback where reported supported, otherwise sound-only conversion to AC3 when that is the best accepted codec. Verify picture copy, discrete channels, track identity, one default, unique names, and one automatic audio choice per language. Verify both first and finished playlists. Early playback can expose only track one. |
| D · Transport | Use 90–100 Mbps and over 100 Mbps peaks, measured by summing packet bytes per one-second presentation interval × 8 / 1,000,000. Repeat on wired LAN and an isolated test WAN limited to 25 Mbps with 60 ms round trip. Record the average separately. | Compare three cold starts in fresh caches and three warm starts. From Play time the first displayed frame and audible sound. Seek to 25%, 75%, then 10% of runtime. Time to first correct frame and record position error. Run 30 minutes across the ten-minute boundary. Disconnect the test link for 10 seconds, restore it and time to advancing playback. Record stalls, selected quality, retries, A/V drift, session continuity and any extra conversion process. Repeat a resume during preparation. A slow connection can legitimately require a smaller picture. |
| E · Subtitles | Match a visible timecode to forced PGS, embedded SRT and a downloaded SRT fixture staged locally. Test off, +1.2 s, −1.2 s and reset. Seek across a cue, reopen, then switch profile and asset. | Positive offsets show text later. Confirm no cumulative shift or change to the source. Record the route used. Selected PGS can require picture burn-in. Do not infer PGS timing, native binding or HLS cue shifting from a text endpoint test. |

Compare Infuse, Plex Next Player and Rivulet only on hardware supporting the same test. Use Kodi and Nova on Android as references. Record server versions and settings, delivery decisions and any differences in the server path. Report individual samples, median and range per condition. Keep a missing result blank.

## Apple TV, receiver and Infuse checklist

- [ ] Use the same generated or licensed file in Watch and Infuse. Match its SHA-256, Apple TV, tvOS build, display, receiver, cable path and link speed. Record both player builds and how each reads the file.
- [ ] Start with the HDR10 control and each of B’s profiles separately. Record the TV’s indicated mode and inspect color against the reference. Report the Engine’s choice separately. A PQ flag alone cannot establish the displayed result.
- [ ] Run C once over the DD 5.1 ARC route and once through a receiver that accepts the source format. Record the receiver input format and channel count for each track, including any PCM output. Use channel-identifying audio to verify placement.
- [ ] Compare the first and completed playlists. When the second track is preferred, check which tone plays from a cold start and whether both choices appear without reopening. Repeat from the warm cache.
- [ ] Repeat D and E on each available player. Record the actual first frame, sound, subtitle timing and recovery. Note every unavailable route or control.

## Engine regression checks

From the checkout after restore and build, run the following.

```sh
dotnet test tests/MediaEngine.Application.Tests --no-build --filter 'FullyQualifiedName~PlaybackPathPackagingTests|FullyQualifiedName~PlayerConvenienceServiceTests'
dotnet test tests/MediaEngine.Api.Tests --no-build --filter 'FullyQualifiedName~EmbeddedSubtitleTrackTests|FullyQualifiedName~PlaybackToneMapTests|FullyQualifiedName~PlaybackSurroundTests|FullyQualifiedName~HlsAccessGrantServiceTests|FullyQualifiedName~PlaybackMeasuredAbilitiesTests'
dotnet test tests/MediaEngine.Storage.Tests --no-build --filter 'FullyQualifiedName~PlayerConvenienceRepositoryTests'
```

The tests use stored inspection facts, capability reports and simulated packaging. See [Dolby's profile table](https://ott.dolby.com/OnDelKits/Dolby_Vision_Online_Delivery_Kit/v1/Documentation/Specs/Visio_Profiles/help_files/topics/c_dovi_profiles.html) and [HLS rendition groups](https://www.rfc-editor.org/rfc/rfc8216.html#section-4.3.4.1.1).

## Subtitle contract and remaining checks

The current timing setting is per profile and asset, in tenths of a second up to ±120 seconds. The Engine applies it when serving managed and extracted subtitle text. A shared HLS package cannot embed a particular profile's timing. Test native clients and the exact route used for each subtitle type separately.

A future per-track option needs agreement before implementation. Keep the existing per-file value as the fallback for old clients. Scope overrides to the same authorized profile and asset plus a validated, stable track identity. Distinguish an explicit zero from removing the override. Invalidate stale embedded identities when the source changes. Use a managed track ID for downloads. Define whether each native client receives adjusted cues or shifts unadjusted cues itself, and reapply exactly once after seek, stream replacement and reopen. Keep shared media unmodified and exclude other profiles and locked Vault items.

## Completion check

Record displayed picture, sound, track selection and timing separately. A working playlist alone leaves device playback, long sessions and recovery open.
