# Reviewing a screen adaptation against a book

## In the Dashboard

As a server administrator, open a film or individual episode in **Edit → Bookmarks → Compare with a book**. For a show, select an episode in the existing editor first. Search by title or author and choose the EPUB edition. Both the film or episode and the book must be accessible to the current profile. Speech is off unless you select it before choosing a book.

Use **Play scene** to watch up to 16 seconds starting six seconds before the match, without moving your regular playback position. The Engine needs FFmpeg for previews. If a preview fails, you can still review the text.

The editor compares overlapping passages in other accessible episodes and films already compared with this edition. Reopen earlier comparisons after working through a season to see updated hints. Repeated dialogue, recaps and weak matches need particular care. Even a likely match needs your decision. Existing reviewed comparisons keep their original positions.

**Check actions and participants with local AI** is off by default. Enable Local AI and install a text profile first. Select the checkbox before choosing the book. The server uses the local text engine for up to eight short comparisons per uncached pair. It reads the indexed dialogue or available local transcript and the matching book windows. No cloud model or media upload is involved. Speech recognition is a separate choice.

The assisted review keeps the standard candidates and can propose additional ones. It stores the positions and short clues in a separate cache for that edition and track. Each mode has its own profile decisions. Switching modes never copies a decision by row number. The model can mistake an object for a character or an ordinary word for an action. Compare both excerpts and play the scene before choosing **Keep match** or **Related only**. There is no automatic approval.

For a heavily rewritten scene, the comparison can use a cluster of distinctive details spread over nearby paragraphs. With no usable subtitles, select speech before starting a comparison. Library groups locally recognized words into short utterances and uses the programme audio language when available. Review the proposed scene with **Play scene**. A shared setting or character can be misleading.

After **Keep match**, open Lens from the passage or the corresponding scene under the same administrator profile. A speech-only comparison shows the book text and screen time once the relevant moment has been reached and spoiler settings permit it. Opening Lens does not start speech recognition. It takes a separate action to jump to the other version.

Review the screen time and nearby subtitles alongside the passage. A speech-only result has a timestamp without a stored transcript. Section numbers follow the EPUB reading order, which can include front matter. Word numbers in the editor start at one. Reviewing the whole adaptation can reveal later events.

- **Keep match** confirms the same event. **Related only** records a parallel, reference or recap. **Reject** records a false match.
- Browse earlier or later passages, or search for a distinctive phrase to preview its first occurrence. **Keep corrected match** saves the displayed book position for that scene. **Undo passage change** returns to the last saved position.
- **Reset decision** removes the correction and restores the original suggestion. If another device has changed the comparison, reload it before reviewing again.

Decisions save immediately for this profile and edition pair. They do not enter the editor’s shared Save changes list, publish bookmarks, or affect playback. Choose the same edition and speech setting to return to a saved review.

## From PowerShell

Use `Compare-Adaptation.ps1` with an authenticated human administrator session and the active profile. Both assets must be visible. Get the asset IDs from your local catalogue. The example uses PowerShell variables for the session headers and IDs to keep secrets out of shell history.

```powershell
$pair = @{
    Engine = 'http://localhost:61495'
    Headers = $sessionHeaders
    ProfileId = $activeProfile
    ScreenAssetId = $episode
    BookAssetId = $epub
}
$result = ./tools/Compare-Adaptation.ps1 @pair
$result.candidates | Format-Table index, screen, book, evidence, phraseLength, score, decision
```

The Engine selects the longest indexed English subtitle track by line count. Use `-SubtitleTrackId` to select a specific indexed track. For a missing track or a second source of evidence, add `-UseSpeech` to the comparison. This requires enabled local Reading Sync speech, a ready audio pack and an available maintenance window if configured. It uses English programme audio when available and otherwise the default programme track. Speech runs in 30-second clips and yields between clips to playback and predictions. Cancel the request to stop it. A cached result needs no new transcription.

Compare the indicated scene with the passage before keeping a link. Screen positions are milliseconds. Book positions use zero-based EPUB spine and inclusive word offsets from Reading Sync. The score ranks suggestions within an edition pair. It is not a probability. Phrase, similarity and corroboration have numeric values 0, 1 and 2. Corroboration means two transcriptions agree on a passage, which can still be the wrong context.

```powershell
# After reviewing candidate 0, save the decision for this profile.
./tools/Compare-Adaptation.ps1 @pair -Revision $result.revision -Index 0 -ExpectedVersion $result.version -Decision RelatedOnly
```

Choose Pending (0), Keep (1), RelatedOnly (2) or Reject (3). Read again with the same track and speech options for the next version. A stale review returns 409. Replacing the underlying content or reindexing a changed track invalidates the comparison. Library backups omit the rebuildable comparisons and their revision-specific review flags. Saved bookmarks keep their existing backup rules. Reviews never move playback, publish a bookmark, or change another profile.

## On the phone

After **Keep match**, open Companion under the same administrator profile and follow the exact episode or movie. Choose **Reveal kept passage** during the 45 seconds starting at the reviewed cue. This is a one-time spoiler reveal. It never changes playback or reading progress. **Hide passage**, rewinding or moving outside the window clears the excerpt. Companion reads the latest eligible cue from the current default-track comparisons, including the optional speech and local AI modes. A corrected passage replaces the proposed one. Conflicting destinations at the same cue require a decision in the editor. Mark the unwanted one **Related only** or reset it.

This is a private view of review decisions. It does not create a durable bookmark, publish World data or require hosted services. A replaced edition or missing comparison makes the excerpt unavailable.

## Shared bookmark boundary

A version 1 BookmarkChange carries a BookmarkReference. Identify records by audience, issuing origin and bookmark ID. Apply changes only to the correct recipient's authorized state after authenticating the origin and resolving work and edition references. Retain the newest revision, including a withdrawal. Changing editions requires a separate placement. Coordinates alone never establish identity or authorize delivery.

Personal, Shared, Library and World are independent. Explicitly creating a World contribution must produce a separate record. No automatic submission, subscription lookup, community sync, or remote inference runs in this path.
