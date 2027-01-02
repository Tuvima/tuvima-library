using MediaEngine.Contracts.Reading;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Application.Reading;

public sealed record NotebookSource(Guid AssetId, Guid WorkId, string Title, string MediaType, string[] PeopleAndTopics);

public enum NotebookWriteStatus { Saved, Invalid, Conflict }
public sealed record NotebookWrite(NotebookWriteStatus Status, int Count = 0);

/// <summary>Project personal records onto the caller's authorized editions. Validate imports from the
/// Dashboard and paired readers identically before the repository checks the edition in its write transaction.</summary>
public sealed class NotebookService(NotebookRepository repository)
{
    public async Task<NotebookWrite> AddAsync(Guid profile, Guid assetId, NotebookBatch batch, CancellationToken ct)
    {
        if (batch.Items is not { Length: > 0 and <= 500 } || batch.Items.Any(item => !ValidSave(item)))
        {
            return new(NotebookWriteStatus.Invalid);
        }

        var count = await repository.AddAsync(profile, assetId, batch, ct);
        return count < 0 ? new(NotebookWriteStatus.Conflict) : new(NotebookWriteStatus.Saved, count);
    }

    public async Task<NotebookWriteStatus> EditAsync(Guid profile, Guid assetId, Guid id, NotebookChange change, CancellationToken ct)
    {
        if (change.Details is null || !ValidDetails(change.Details))
        {
            return NotebookWriteStatus.Invalid;
        }

        return await repository.EditAsync(profile, assetId, id, change, ct)
            ? NotebookWriteStatus.Saved : NotebookWriteStatus.Conflict;
    }

    public Task<bool> DecideAsync(Guid profile, Guid assetId, Guid item, NotebookDecision decision, CancellationToken ct) =>
        repository.DecideAsync(profile, assetId, item, decision, ct);

    public async Task<NotebookView> ReadAsync(Guid profile, NotebookSource[] files, CancellationToken ct)
    {
        var byAsset = files.ToDictionary(row => row.AssetId);
        var hashes = repository.Hashes(files.Select(row => row.AssetId));
        var editions = files.Where(row => hashes.ContainsKey(row.AssetId)).ToDictionary(row => row.AssetId, row =>
            new NotebookEdition(row.AssetId, row.WorkId, row.Title, hashes[row.AssetId], row.MediaType));
        var items = new List<NotebookItem>();
        var saves = repository.List(profile, ct);
        var terms = await repository.IndexTermsAsync(saves.Where(item => editions.ContainsKey(item.AssetId))
            .Select(item => editions[item.AssetId].WorkId).Distinct().ToArray(), ct);
        foreach (var item in saves)
        {
            if (!editions.TryGetValue(item.AssetId, out var edition))
            {
                continue;
            }
            var source = byAsset[edition.AssetId];
            var placement = item.Placement;
            var details = item.Details;
            if (details.Correction is { } fix)
            {
                if (!editions.TryGetValue(fix.AssetId, out var target) || target.WorkId != edition.WorkId)
                {
                    details = details with { Correction = null };
                    placement = null;
                }
                else
                {
                    placement = target.ContentHash == fix.ContentHash ? fix : null;
                }
            }
            items.Add(item with
            {
                WorkId = edition.WorkId,
                Title = edition.Title,
                MediaType = edition.MediaType,
                Placement = placement,
                Details = details,
                PeopleAndTopics = source.PeopleAndTopics.Concat(terms.GetValueOrDefault(edition.WorkId) ?? [])
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            });
        }

        return new(items.OrderByDescending(item => item.SavedAt, StringComparer.Ordinal).ToArray(),
            editions.Values.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            repository.ReviewsFor(profile, editions, items));
    }

    public static bool ValidSave(NotebookSave? item)
    {
        if (item is null || item.Kind is not ("text" or "page" or "panel" or "region" or "time" or "music" or "lens")
            || item.Label?.Length > 500 || item.Excerpt?.Length > 4000 || item.Reference?.Length > 4096 ||
            item.Source?.Length > 100 || item.ExternalId?.Length > 256 || item.ContentHash?.Length > 256 ||
            item.Details is { } details && (details.Correction is not null || !ValidDetails(details)))
        {
            return false;
        }

        if (item.Position is not { } position)
        {
            return !string.IsNullOrWhiteSpace(item.Excerpt) || !string.IsNullOrWhiteSpace(item.Label) ||
                !string.IsNullOrWhiteSpace(item.Details?.Note);
        }

        return ValidPosition(position) && (item.Kind switch
        {
            "page" => position.Page is not null,
            "region" or "panel" => position.Region is not null,
            "time" or "music" => position.Seconds is not null,
            "text" => position.Cfi is not null || position.Chapter is not null,
            _ => true,
        });
    }

    private static bool ValidDetails(NotebookDetails details)
    {
        static bool Labels(string[]? values) => values is null ||
            values.Length <= 32 && values.All(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 80);

        return details.Note is not { Length: > 4000 } && Labels(details.Tags) && Labels(details.Collections) &&
            (details.Color is null || details.Color is { Length: 7 } color && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit)) &&
            (details.Correction is null || details.Correction.Position is { } position && ValidPosition(position));
    }

    private static bool ValidPosition(NotebookPosition point)
    {
        if (point.Page is { } page)
        {
            return page is >= 1 and <= PageLocator.MaximumPage &&
                point is { Cfi: null, Chapter: null, Seconds: null, EndSeconds: null, StartOffset: null, EndOffset: null } &&
                (point.Region is not { } box || box.Left >= 0 && box.Top >= 0 && box.Width > 0 && box.Height > 0 &&
                    box.Left + box.Width <= 1 && box.Top + box.Height <= 1);
        }
        if (point.Seconds is { } seconds)
        {
            return double.IsFinite(seconds) && seconds >= 0 &&
                point is { Cfi: null, Chapter: null, Region: null, StartOffset: null, EndOffset: null } &&
                (point.EndSeconds is not { } end || double.IsFinite(end) && end > seconds);
        }
        return point.Region is null && point.EndSeconds is null && point.Chapter is not < 0 &&
            (point.StartOffset is null && point.EndOffset is null ||
                point.StartOffset is >= 0 && point.EndOffset > point.StartOffset && point.Chapter is not null) &&
            (point.Cfi is null ? point.Chapter is not null :
                point.Cfi.Length is > 10 and <= 4096 && point.Cfi.StartsWith("epubcfi(/", StringComparison.Ordinal)
                && point.Cfi.EndsWith(')') && !point.Cfi.Any(char.IsControl));
    }
}
