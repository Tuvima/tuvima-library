using System.Globalization;
using System.Text.Json;
using MediaEngine.Contracts.Import;
using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Application.Import.MigrationExport;

namespace MediaEngine.Application.Import;

/// <summary>Preview only. The source user's name is never a grant, and no match authorizes a write.</summary>
public sealed class MigrationPreviewHandler(IDatabaseConnection database) : IImportKindHandler
{
    public string Kind => ImportKinds.MigrationPreview;
    public int Priority => 15;

    public bool Detect(ImportSource source)
    {
        if (source.IsZip)
        {
            return false;
        }

        if (NativeSource(source.FileName) is not null)
        {
            return true;
        }

        if (!source.Text.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(source.Text);
            return document.RootElement.TryGetProperty("format", out var marker)
                && marker.ValueKind == JsonValueKind.String && marker.ValueEquals(Format);
        }
        catch (JsonException)
        {
            // Keep broken previews out of the catch-all text list handler.
            return source.Text.Contains(Format, StringComparison.Ordinal);
        }
    }

    public async Task<ImportPreviewDto> PreviewAsync(ImportSource source, ImportContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        MigrationExport export;
        try
        {
            export = Read(source);
        }
        catch (JsonException)
        {
            return new ImportPreviewDto
            {
                Kind = Kind,
                Message = $"Check the file format and include 1 to {MaximumRows} items. For a profile preview, select one source ID and use unique profile IDs.",
            };
        }

        var migration = context.LoadMigrationScope is null ? null : await context.LoadMigrationScope(ct).ConfigureAwait(false);
        var viewer = migration?.Viewer;
        var scope = context.AllowedWorkIds;
        // A null entry is deliberately ambiguous. Never take the first of several films.
        var index = new Dictionary<(string Provider, string Id), Film?>();
        if (viewer is not null && scope is not null && export.Rows.Any(row => row.Hold is null))
        {
            var facts = MigrationFilmReadRepository.Read(database, viewer.PrimaryAssetIds, ct)
                .Where(f => scope.Contains(f.WorkId) && viewer.CanSeeAsset(f.AssetId) && viewer.CanSeeWorkInLibrary(f.WorkId, f.LibraryId));
            foreach (var group in facts.GroupBy(f => f.WorkId))
            {
                var film = new Film(group.Key, group.ToLookup(f => f.Key, f => f.Value.Trim()));
                foreach (var fact in group.Where(f => f.Key is BridgeIdKeys.ImdbId or BridgeIdKeys.TmdbId))
                {
                    var identity = (fact.Key, fact.Value.Trim());
                    if (!index.TryAdd(identity, film) && index[identity] != film)
                    {
                        index[identity] = null;
                    }
                }
            }
        }

        var conflicting = export.Rows.Where(row => row.Key is not null).GroupBy(row => row.Key)
            .Where(group => group.Distinct().Skip(1).Any()).Select(group => group.Key).ToHashSet();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var matched = new HashSet<Guid>();
        var counts = new Dictionary<Status, int>();
        var resumes = 0;
        var watched = 0;
        var notes = new List<string>();
        foreach (var (row, position) in export.Rows.Select((row, index) => (row, index + 1)))
        {
            ct.ThrowIfCancellationRequested();
            var (status, reason) = Classify(row);
            if (status == Status.Matched)
            {
                if (row.Watched)
                {
                    watched++;
                    reason += " · marked watched";
                }

                if (row.Resume is { } positionInFilm)
                {
                    resumes++;
                    reason += " · source position " + positionInFilm.ToString("c", CultureInfo.InvariantCulture);
                }
            }

            counts[status] = counts.GetValueOrDefault(status) + 1;
            if (notes.Count < 8)
            {
                notes.Add($"Row {position} · {status} · {reason}.");
            }
        }

        if (export.Rows.Count > notes.Count)
        {
            notes.Add($"Showing the first {notes.Count} rows. Totals include the entire file.");
        }

        if (export.Cloud)
        {
            notes.Add("Plex cloud watch state does not include local resume positions.");
        }

        if (export.ProfileCount == 0)
        {
            notes.Add("This file has no selected source profile. Playback details are unassigned.");
        }
        else if (migration?.HouseholdSize is { } size)
        {
            var free = Math.Max(0, Household.MaximumProfiles - size);
            notes.Add($"This household has {free} of {Household.MaximumProfiles} profile slots free."
                + (export.ProfileCount > free ? " The source profiles would not all fit as new people." : ""));
        }

        ImportFactDto Count(string label, Status status) => new(label, counts.GetValueOrDefault(status).ToString(CultureInfo.InvariantCulture));
        return new ImportPreviewDto
        {
            Kind = Kind,
            KindLabel = "Preview only",
            Heading = $"{export.Source} migration",
            Subheading = "Playback counts cover matched films only. No profile is linked.",
            Recognised = true,
            CanApply = false,
            Facts = [
                Count("Matched films", Status.Matched), Count("Ambiguous", Status.Ambiguous),
                Count("Skipped", Status.Skipped), Count("Denied", Status.Denied),
                new("Imported", "0"), new("Marked watched", watched.ToString(CultureInfo.InvariantCulture)),
                new("Resume positions", resumes.ToString(CultureInfo.InvariantCulture)),
                new("Source profiles", export.ProfileCount == 0 ? "Unassigned" : $"1 selected of {export.ProfileCount}"),
                new("File checkpoint", $"{export.Rows.Count} rows · {Hashing.Sha256Hex(source.Bytes)[..12]}"),
            ],
            Notes = notes,
            Message = "Saving is unavailable. It would require mapping the source user to a profile and confirming the changes.",
        };

        (Status, string) Classify(Row row)
        {
            if (row.Key is null)
            {
                return (row.Hold!.Value, row.Reason!);
            }

            if (conflicting.Contains(row.Key))
            {
                return (Status.Ambiguous, "Conflicting rows for one source item");
            }

            if (!seen.Add(row.Key))
            {
                return (Status.Skipped, "Repeated source item");
            }

            if (row.Hold is { } hold)
            {
                return (hold, row.Reason!);
            }

            if (viewer is null || scope is null)
            {
                return (Status.Denied, "No viewer scope");
            }

            Film? film = null;
            foreach (var (provider, value) in new[] { (BridgeIdKeys.ImdbId, row.Imdb), (BridgeIdKeys.TmdbId, row.Tmdb) })
            {
                if (value is null)
                {
                    continue;
                }

                if (!index.TryGetValue((provider, value), out var candidate))
                {
                    return (Status.Skipped, "No matching film in this catalogue");
                }

                if (candidate is null || (film is not null && candidate != film))
                {
                    return (Status.Ambiguous, "Provider IDs do not point to one film");
                }

                film = candidate;
            }

            if (film is null || !film.AgreesWith(row))
            {
                return (Status.Ambiguous, "Check the film title, year and provider IDs");
            }

            return matched.Add(film.WorkId)
                ? (Status.Matched, "Provider ID and title agree")
                : (Status.Skipped, "Film already counted");
        }
    }

    private sealed record Film(Guid WorkId, ILookup<string, string> Facts)
    {
        public bool AgreesWith(Row row)
        {
            var title = FilmEditionLabels.IdentityKey(row.Title);
            var years = Facts["release_year"].Concat(Facts["year"]);
            return Facts["title"].Any() && Facts["title"].All(value => FilmEditionLabels.IdentityKey(value) == title)
                && (row.Year is null || (years.Any() && years.All(value => value == row.Year.Value.ToString(CultureInfo.InvariantCulture))))
                && !Facts[BridgeIdKeys.ImdbId].Distinct().Skip(1).Any()
                && !Facts[BridgeIdKeys.TmdbId].Distinct().Skip(1).Any();
        }
    }

    public Task<ImportApplyResultDto> ApplyAsync(ImportSource source, ImportContext context, CancellationToken ct) =>
        Task.FromResult(new ImportApplyResultDto(false, "Migration files are preview only. Nothing was imported."));
}
