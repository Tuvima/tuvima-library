using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed partial class StoryMomentReader(AudiobookBookmarkRepository bookmarks, ReadingSyncRepository cache,
    IMediaAssetRepository assets, AdaptationRepository adaptations)
{
    // Reading a full EPUB is opt-in. Never load multiple books concurrently on small servers.
    private readonly SemaphoreSlim _lookup = new(1, 1);

    private async Task<KeptScenePassage?> RevealAsync(Guid asset, StoryMomentRequest request,
        IReadOnlySet<Guid> books, CancellationToken ct)
    {
        var at = (long)(request.PositionSeconds * 1000);
        await _lookup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var match = adaptations.KeptScene(asset, request.ProfileId, books, at, ct);
            if (match is not { } scene ||
                adaptations.FindBooks([scene.Source.Book], "", ct).SingleOrDefault() is not { } book)
            {
                return null;
            }
            var preview = await AdaptationPreview.ReadAsync(scene.Source.BookPath, scene.Book, null, null, ct)
                .ConfigureAwait(false);
            if (preview == null || adaptations.KeptScene(asset, request.ProfileId, books, at, ct) != match)
            {
                return null;
            }
            return new(book.Title, scene.Start, preview.Heading, preview.Text);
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

    public async Task<StoryMoments?> ReadAsync(Guid asset, StoryMomentRequest request,
        IReadOnlyList<DisplayWorkRow> allowed, CancellationToken ct)
    {
        var files = allowed.ToLookup(r => r.AssetId);
        string? Kind(Guid id, Guid work) => files[id].FirstOrDefault(r => r.WorkId == work) is { } row
            ? MediaTypeClassifier.GetDisplayLabel(row.MediaType) : null;
        if (request.RevealKeptScene)
        {
            if (!files[asset].Any(r => r.WorkId == request.WorkId && MediaTypeClassifier.Classify(r.MediaType)
                is MediaEngine.Domain.Enums.MediaType.Movies or MediaEngine.Domain.Enums.MediaType.TV))
            {
                return null;
            }
            var books = allowed.Where(r => MediaTypeClassifier.Classify(r.MediaType) == MediaEngine.Domain.Enums.MediaType.Books)
                .Select(r => r.AssetId).ToHashSet();
            var passage = await RevealAsync(asset, request, books, ct).ConfigureAwait(false);
            return new([], [], null, [], passage);
        }
        var kind = Kind(asset, request.WorkId);
        if (kind is not ("TV" or "Audiobook"))
        {
            return null;
        }

        var own = bookmarks.StoryMarks(request.ProfileId, asset, request.WorkId, request.PositionSeconds, request.IncludeChoices)
            .Where(m => Kind(m.Asset, m.Work) is "TV" or "Audiobook").ToArray();
        var other = own.Where(m => Kind(m.Asset, m.Work) != kind).ToArray();
        var saved = new List<StoryMoment>();
        foreach (var mark in own.Where(m => m.Asset == asset && m.Work == request.WorkId && m.Seconds <= request.PositionSeconds)
                     .OrderByDescending(m => m.Seconds))
        {
            var links = other.Where(m => kind == "TV" ? mark.Narration == m.Id : m.Narration == mark.Id)
                .Select(m => m.ToMark()).ToArray();
            var audio = kind == "TV" ? links.SingleOrDefault() : mark.ToMark();
            saved.Add(new(mark.ToMark(), links, audio == null ? null : At(audio.Asset, audio.Seconds)));
        }

        var current = kind == "Audiobook" ? At(asset, request.PositionSeconds) : null;
        StoryMention[] mentions = [];
        if (kind == "Audiobook" && (request.Suggest || !string.IsNullOrWhiteSpace(request.Search)) && Pair(asset) is { } pair &&
            await assets.FindByIdAsync(pair.BookId, ct).ConfigureAwait(false) is { } file)
        {
            if (!await _lookup.WaitAsync(0, ct).ConfigureAwait(false))
            {
                return null;
            }
            try
            {
                var matches = ReadingSyncCoverage.Read(cache.Results(pair.BookId, asset))
                    .Select(a => new ReadingSyncMatchDto(pair.BookId, asset, files[asset].First().RootWorkId, a));
                mentions = await ReadingSyncIndex.MentionsAsync(file.FilePathRoot, request.Search?.Trim() ?? "", matches,
                    (long)(request.PositionSeconds * 1000), ct, request.Suggest).ConfigureAwait(false);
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
            if (Pair(asset) != pair)
            {
                return null;
            }
        }
        return new(saved.ToArray(), request.IncludeChoices ? other.Where(m => kind == "TV" || m.Narration == null).Take(30).Select(m => m.ToMark()).ToArray() : [],
            current, mentions);

        SyncPair? Pair(Guid audio)
        {
            var pairs = cache.PairsFor(audio).Where(p => p.AudioId == audio && files.Contains(p.BookId)).Take(2).ToArray();
            return pairs.Length == 1 ? pairs[0] : null;
        }

        ReadingSyncMatchDto? At(Guid audio, double seconds)
        {
            if (Pair(audio) is not { } pair)
            {
                return null;
            }
            var ms = (long)Math.Round(seconds * 1000);
            var hits = ReadingSyncCoverage.Read(cache.Nearby(pair, ms)).Where(a => a.IsSentence &&
                a.StartMs <= ms && ms < a.EndMs).Take(2).ToArray();
            return hits.Length == 1 ? new(pair.BookId, audio, files[audio].First().RootWorkId, hits[0]) : null;
        }
    }
}
