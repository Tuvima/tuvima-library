using System.Globalization;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Playback;

public sealed partial class StoryMomentReader
{
    internal static bool Reached(UserState? state, string hash, int? section, long? endMs)
    {
        if (state == null || string.IsNullOrWhiteSpace(hash) || state.ContentHash != hash)
        {
            return false;
        }

        if (state.ProgressPct == 100)
        {
            return true;
        }
        // A CFI and a word index do not have a shared within-section ordering.
        if (section is int spine)
        {
            return ReaderLocation.TryParse(state.ExtendedProperties.GetValueOrDefault("cfi"))?.Chapter > spine;
        }

        return endMs is >= 0 && double.TryParse(state.ExtendedProperties.GetValueOrDefault("position_seconds"),
            CultureInfo.InvariantCulture, out var at) && double.IsFinite(at) && at * 1000 >= endMs;
    }

    // Overlapping windows, repeated spans and unreviewed proposals cannot establish order.
    internal static bool OutOfOrder(AdaptationCandidate[] candidates, EditionPosition passage, long start)
    {
        var kept = candidates.Where(x => x.Decision == AlignmentDecision.Keep &&
            x.Book.Kind == PlacementKind.Passage && x.Book.IsValid() &&
            x.Screen.Kind == PlacementKind.Time && x.Screen.End != null && x.Screen.IsValid()).ToArray();
        var unique = kept.GroupBy(x => x.Book).Where(g => g.Count() == 1).Select(g => g.First()).ToArray();
        var current = unique.FirstOrDefault(x => x.Book == passage && x.Screen.Start == start);
        if (current == null)
        {
            return false;
        }

        static bool Earlier(EditionPosition x, EditionPosition y) =>
            x.SpineIndex < y.SpineIndex || x.SpineIndex == y.SpineIndex && x.End < y.Start;
        return unique.Any(other =>
            other.Screen.End <= current.Screen.Start && Earlier(passage, other.Book) ||
            current.Screen.End <= other.Screen.Start && Earlier(other.Book, passage));
    }

    public async Task<VersionComparison?> CompareAsync(Guid asset, StoryMomentRequest request,
        IReadOnlyList<DisplayWorkRow> allowed, bool canReview, ReadingSyncService sync, AdaptationAlignmentService alignment,
        IUserStateStore states, IUserPlaybackSettingsService settings, CancellationToken ct)
    {
        var files = allowed.Where(r => !r.IsUpdatingDetails).GroupBy(r => r.AssetId)
            .ToDictionary(g => g.Key, g => g.First());
        if (!files.TryGetValue(asset, out var current) || request.WorkId != current.WorkId)
        {
            return null;
        }

        var profile = request.ProfileId;
        var level = await settings.GetSpoilerLevelAsync(profile, ct);
        var at = (long)(request.PositionSeconds * 1000);
        async Task<bool> Available(Guid id, int? section, long? end)
        {
            if (!files.ContainsKey(id) || await assets.FindByIdAsync(id, ct) is not { } file ||
                string.IsNullOrWhiteSpace(file.ContentHash))
            {
                return false;
            }

            return level == SpoilerLevel.Everything || Reached(await states.GetAsync(profile, id, ct), file.ContentHash, section, end);
        }

        async Task<bool> Reordered(MediaEngine.Storage.Playback.AdaptationSource source, EditionPosition passage, long start)
        {
            // Even a direction can reveal a later event. Only compare the full sequences
            // when both are complete or the profile permits unrestricted context.
            return await Available(source.Book, null, null) && await Available(source.Screen, null, null) &&
                adaptations.Read(source, profile) is { } review && OutOfOrder(review.Candidates, passage, start);
        }

        async Task<VersionComparison?> Automatic(IReadOnlySet<Guid> targets)
        {
            var reading = request.BookSpine != null;
            if (profile == Guid.Empty || reading && !await Available(asset, request.BookSpine, null) ||
                await alignment.AutomaticAsync(asset, request, targets, files, ct) is not { } match)
            {
                return null;
            }
            var source = match.Source;
            var passage = match.Candidate.Book;
            if (passage.SpineIndex is not int chapter ||
                !(reading ? await Available(source.Screen, null, match.End) : await Available(source.Book, chapter, null)) ||
                !adaptations.LinkedAssets(asset, reading, targets, ct).Contains(reading ? source.Screen : source.Book) ||
                !adaptations.CanSuggest(source, profile, match.Candidate) ||
                level != await settings.GetSpoilerLevelAsync(profile, ct))
            {
                return null;
            }

            AdaptationReview? suggestion = null;
            if (match.Possible)
            {
                suggestion = await alignment.PrepareReviewAsync(match, profile, ct);
                if (suggestion == null || level != await settings.GetSpoilerLevelAsync(profile, ct))
                {
                    return null;
                }
            }
            var screen = files[source.Screen];
            var text = new VersionSide("text", files[source.Book].Title, chapter + 1, Text: match.Passage);
            var video = new VersionSide("screen", screen.Title, AtMs: match.Start, Text: match.Caption);
            return new(reading ? text : video, reading ? video : text, Passage: passage, BookAsset: source.Book,
                ScreenAsset: source.Screen, ScreenWork: match.Possible ? null : screen.WorkId,
                Automatic: !match.Possible, Suggestion: suggestion);
        }

        var kind = MediaTypeClassifier.Classify(current.MediaType);
        if (!await _lookup.WaitAsync(0, ct))
        {
            return null;
        }

        try
        {
            if (request.BookSpine != null || request.BookWord != null)
            {
                if (kind != MediaType.Books || !canReview || request.SelectedRecording != null ||
                    request.BookSpine is not int spine || request.BookWord is not int word)
                {
                    return null;
                }

                var screens = files.Values.Where(f => MediaTypeClassifier.Classify(f.MediaType) is MediaType.Movies or MediaType.TV)
                    .Select(f => f.AssetId).ToHashSet();
                var kept = adaptations.KeptPassage(asset, profile, screens, spine, word, ct);
                if (kept == null)
                {
                    var absent = adaptations.ConfirmedAbsence(asset, profile, screens, spine, word, ct);
                    if (absent == null)
                    {
                        return await Automatic(screens);
                    }
                    // There is no corresponding time to compare against. Protected profiles
                    // must have completed the other version before learning what it lacks.
                    if (absent is not { } omission || !await Available(asset, spine, null) ||
                        !await Available(omission.Source.Screen, null, null) ||
                        await AdaptationPreview.ReadAsync(omission.Source.BookPath, omission.Item.Book, null, null, ct) is not { } excerpt ||
                        adaptations.ConfirmedAbsence(asset, profile, screens, spine, word, ct) != absent ||
                        level != await settings.GetSpoilerLevelAsync(profile, ct))
                    {
                        return null;
                    }

                    return new(new("text", current.Title, spine + 1, Text: excerpt.Text),
                        new("omitted", files[omission.Source.Screen].Title), Passage: omission.Item.Book, BookAsset: asset);
                }
                if (kept is not { } pair || pair.Screen.End is not long end ||
                    !await Available(asset, spine, null) || !await Available(pair.Source.Screen, null, end))
                {
                    return null;
                }

                var reordered = await Reordered(pair.Source, pair.Book, pair.Screen.Start);
                var captionText = await alignment.ReviewedCaptionAsync(pair.Source, profile, pair.Book, pair.Screen.Start, end, ct);
                if (captionText == null && !pair.Source.Speech ||
                    await AdaptationPreview.ReadAsync(pair.Source.BookPath, pair.Book, null, null, ct) is not { } passage ||
                    adaptations.KeptPassage(asset, profile, screens, spine, word, ct) != kept ||
                    level != await settings.GetSpoilerLevelAsync(profile, ct))
                {
                    return null;
                }

                var screen = files[pair.Source.Screen];
                return new(new("text", current.Title, spine + 1, Text: passage.Text),
                    new("screen", screen.Title, AtMs: pair.Screen.Start, Text: captionText),
                    Passage: pair.Book, BookAsset: asset, ScreenAsset: screen.AssetId, ScreenWork: screen.WorkId, Reordered: reordered);
            }

            if (kind is MediaType.Books or MediaType.Audiobooks)
            {
                var visible = files.ToDictionary(e => e.Key, e => e.Value.RootWorkId);
                var bookFirst = kind == MediaType.Books;
                ReadingSyncMatchDto? Match()
                {
                    var matches = sync.Matches(asset, visible).Where(m => m.Anchor.IsSentence &&
                        (bookFirst ? m.BookId == asset && request.SelectedRecording == m :
                            m.AudioId == asset && m.Anchor.StartMs <= at && at < m.Anchor.EndMs)).Take(2).ToArray();
                    return matches.Length == 1 ? matches[0] : null;
                }
                if (Match() is not { } match ||
                    await assets.FindByIdAsync(match.BookId, ct) is not { } book)
                {
                    return null;
                }

                var a = match.Anchor;
                if (bookFirst ? !await Available(match.AudioId, null, a.EndMs) :
                    !await Available(match.BookId, a.SpineIndex, null))
                {
                    return null;
                }

                var words = await ReadingSyncIndex.VerifiedTextAsync(book.FilePathRoot, a, ct);
                if (words == null || Match() != match || level != await settings.GetSpoilerLevelAsync(profile, ct))
                {
                    return null;
                }

                var text = new VersionSide("text", files[match.BookId].Title, a.SpineIndex + 1, Text: words);
                var narration = new VersionSide("recording", files[match.AudioId].Title, AtMs: a.StartMs);
                return bookFirst ? new(text, narration, match) : new(narration, text, match);
            }

            // Screen comparisons inherit the existing administrator review boundary. An automatic
            // candidate or an unpaired scene in another cut says nothing about omission.
            if (!canReview || kind is not (MediaType.Movies or MediaType.TV))
            {
                return null;
            }

            var books = files.Values.Where(f => MediaTypeClassifier.Classify(f.MediaType) == MediaType.Books)
                .Select(f => f.AssetId).ToHashSet();
            var found = adaptations.KeptScene(asset, profile, books, at, ct);
            if (found == null)
            {
                var absent = adaptations.ConfirmedAbsence(asset, profile, books, null, at, ct);
                if (absent == null)
                {
                    return await Automatic(books);
                }
                if (absent is not { } addition || !await Available(addition.Source.Book, null, null) ||
                    await alignment.ReviewedCaptionAsync(addition.Source, profile, addition.Item.Book,
                        addition.Item.Screen.Start, at, ct, screenOnly: true) is not { } dialogue ||
                    adaptations.ConfirmedAbsence(asset, profile, books, null, at, ct) != absent ||
                    level != await settings.GetSpoilerLevelAsync(profile, ct))
                {
                    return null;
                }

                return new(new("screen", current.Title, AtMs: addition.Item.Screen.Start, Text: dialogue),
                    new("screenOnly", files[addition.Source.Book].Title));
            }
            if (found is not { } scene || scene.Book.SpineIndex is not int index ||
                !await Available(scene.Source.Book, index, null))
            {
                return null;
            }

            var line = await alignment.ReviewedCaptionAsync(scene.Source, profile, scene.Book, scene.Start, at, ct);
            if (line == null && (!scene.Source.Speech ||
                adaptations.KeptPassage(scene.Source.Book, profile, new HashSet<Guid> { asset }, index,
                    (int)scene.Book.Start, ct) is not { } keptSpeech || keptSpeech.Source != scene.Source ||
                keptSpeech.Book != scene.Book || keptSpeech.Screen.Start != scene.Start ||
                keptSpeech.Screen.End > at))
            {
                return null;
            }

            var preview = await AdaptationPreview.ReadAsync(scene.Source.BookPath, scene.Book, null, null, ct);
            if (preview == null)
            {
                return null;
            }

            VersionSide? other = null;
            foreach (var cut in files.Values.Where(r => r.WorkId == current.WorkId && r.AssetId != asset &&
                         r.EditionId != current.EditionId && MediaTypeClassifier.Classify(r.MediaType) == kind).Take(8))
            {
                var anchor = adaptations.SamePassage(cut.AssetId, profile, scene.Source.Book, scene.Book);
                if (anchor == null)
                {
                    var absent = adaptations.ConfirmedAbsence(scene.Source.Book, profile, new HashSet<Guid> { cut.AssetId },
                        index, scene.Book.Start, ct);
                    if (absent is { } omitted && omitted.Item.Book == scene.Book && await Available(cut.AssetId, null, null) &&
                        adaptations.ConfirmedAbsence(scene.Source.Book, profile, new HashSet<Guid> { cut.AssetId },
                            index, scene.Book.Start, ct) == absent)
                    {
                        other = new("omitted", cut.Title);
                        break;
                    }
                    continue;
                }
                if (anchor is not { } sibling || !await Available(cut.AssetId, null, sibling.Start + 45000))
                {
                    continue;
                }

                var caption = await alignment.ReviewedCaptionAsync(sibling.Source, profile, scene.Book,
                    sibling.Start, sibling.Start + 45000, ct);
                if (caption == null || adaptations.SamePassage(cut.AssetId, profile, scene.Source.Book, scene.Book) != anchor)
                {
                    continue;
                }

                other = new("cut", cut.Title, AtMs: sibling.Start, Text: caption);
                break;
            }
            var changedOrder = await Reordered(scene.Source, scene.Book, scene.Start);
            if (adaptations.KeptScene(asset, profile, books, at, ct) != found ||
                level != await settings.GetSpoilerLevelAsync(profile, ct))
            {
                return null;
            }

            return new(new("screen", current.Title, AtMs: scene.Start, Text: line),
                new("text", files[scene.Source.Book].Title, index + 1, Text: preview.Text), OtherCut: other,
                Passage: scene.Book, BookAsset: scene.Source.Book, ScreenAsset: asset, ScreenWork: current.WorkId, Reordered: changedOrder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException ||
            ex.GetType().Namespace?.StartsWith("VersOne.Epub", StringComparison.Ordinal) == true)
        {
            return null;
        }
        finally
        {
            _lookup.Release();
        }
    }
}
