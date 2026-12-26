# Reviewing a screen adaptation against a book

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

## Shared bookmark boundary

A version 1 BookmarkChange carries a BookmarkReference. Identify records by audience, issuing origin and bookmark ID. Apply changes only to the correct recipient's authorized state after authenticating the origin and resolving work and edition references. Retain the newest revision, including a withdrawal. Changing editions requires a separate placement. Coordinates alone never establish identity or authorize delivery.

Personal, Shared, Library and World are independent. Explicitly creating a World contribution must produce a separate record. No automatic submission, subscription lookup, community sync, or remote inference runs in this path.
