using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Extras;

public sealed partial class SupportingFileSearchService
{
    private static string FolderKey(string path) => path.Replace('\\', '/').TrimEnd('/');

    private sealed record Parent(string Title, string Route, string Kind);

    /// <summary>Derive tags from the current authorized projection so a rename or relink cannot leave stale tags.</summary>
    public async Task<IReadOnlyList<MediaDocumentDto>> DocumentsAsync(Guid profileId, IReadOnlyList<DisplayWorkRow> visibleWorks,
        string? search, CancellationToken ct)
    {
        var visible = visibleWorks.Where(row => row.AssetId != Guid.Empty && row.WorkId != Guid.Empty)
            .DistinctBy(row => row.AssetId).ToDictionary(row => row.AssetId);
        if (visible.Count == 0)
        {
            return [];
        }

        var documents = await extras.ListDocumentsAsync(profileId, ct);
        var folders = documents.Select(item => FolderKey(item.ItemFolder)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var files = await assets.ListFilesUnderFoldersAsync(folders, ct);
        var owners = folders.ToDictionary(folder => folder, _ => new List<(string Path, DisplayWorkRow Row)>(), StringComparer.OrdinalIgnoreCase);
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            // A title folder may contain several seasons. A hidden sibling makes its ownership ambiguous.
            var path = file.FilePath.Replace('\\', '/');
            for (var ancestor = Path.GetDirectoryName(path); ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
            {
                if (!owners.TryGetValue(FolderKey(ancestor), out var group))
                {
                    continue;
                }

                if (visible.TryGetValue(file.AssetId, out var row))
                {
                    group.Add((Path.GetRelativePath(ancestor, path).Replace('\\', '/'), row));
                }
                else
                {
                    hidden.Add(FolderKey(ancestor));
                }
            }
        }

        var words = (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<MediaDocumentDto>();
        foreach (var document in documents)
        {
            ct.ThrowIfCancellationRequested();
            var key = FolderKey(document.ItemFolder);
            if (hidden.Contains(key))
            {
                continue;
            }

            var scope = document.EffectiveScope;
            var parents = owners[key].Where(file => MatchesScope(scope, file.Path, file.Row))
                .Select(file => ParentOf(scope, file.Row)).Distinct().Take(2).ToList();
            if (parents.Count != 1)
            {
                continue;
            }

            var parent = parents[0];
            var role = Configuration.LabelFor(document.Kind, document.EffectiveRole);
            var automatic = new[] { "Media", parent.Kind, role, parent.Title }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var format = Path.GetExtension(document.FilePath).TrimStart('.').ToUpperInvariant();
            var text = $"{document.DisplayTitle} {document.Description} {Path.GetFileName(document.FilePath)} {string.Join(' ', automatic)} {string.Join(' ', document.TagList)}";
            if (!words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result.Add(new(document.Id, document.DisplayTitle, format, document.PageCount, document.FoundAt,
                parent.Title, parent.Route, parent.Kind, role, automatic, document.TagList, !File.Exists(document.FilePath)));
        }

        return result;
    }

    private static bool MatchesScope(ExtraScope scope, string relative, DisplayWorkRow row)
    {
        if (scope.Season.HasValue && (!int.TryParse(row.SeasonNumber, out var season) || season != scope.Season))
        {
            return false;
        }

        return scope.Level switch
        {
            ExtraScopeLevel.File => relative.Equals(scope.Path, StringComparison.OrdinalIgnoreCase),
            ExtraScopeLevel.Folder => relative.StartsWith(scope.Path + "/", StringComparison.OrdinalIgnoreCase),
            ExtraScopeLevel.Episode => int.TryParse(row.EpisodeNumber, out var episode) && episode == scope.Episode,
            ExtraScopeLevel.Track => int.TryParse(row.TrackNumber, out var track) && track == scope.Episode,
            _ => true
        };
    }

    private static Parent ParentOf(ExtraScope scope, DisplayWorkRow row)
    {
        var individual = scope.Level is ExtraScopeLevel.File or ExtraScopeLevel.Episode or ExtraScopeLevel.Track;
        var root = row.RootWorkId != Guid.Empty ? row.RootWorkId : row.CollectionId;
        var type = MediaTypeParser.Parse(row.MediaType);
        var label = scope.Level == ExtraScopeLevel.Root ? "" : $" · {scope.Label()}";
        if (!string.IsNullOrWhiteSpace(row.ShowName) || type == MediaType.TV)
        {
            if (!individual && root.HasValue)
            {
                return new($"{row.ShowName ?? row.CollectionTitle ?? row.Title}{label}", $"/details/tvshow/{root:D}?context=watch", "TV show");
            }

            return new($"{row.ShowName}{label} · {row.Title}", $"/details/work/{row.WorkId:D}?context=watch", "Episode");
        }

        if (type == MediaType.Music || row.MediaType.Equals("audio", StringComparison.OrdinalIgnoreCase))
        {
            if (root.HasValue)
            {
                var track = individual ? $"&track={row.WorkId:D}" : "";
                return new($"{row.Album ?? row.CollectionTitle ?? row.Title}{label}", $"/details/musicalbum/{root:D}?context=listen{track}", "Album");
            }

            return new(row.Title, $"/details/work/{row.WorkId:D}?context=listen", "Track");
        }

        var (context, kind) = type switch
        {
            MediaType.Movies => ("watch", "Movie"),
            _ when row.MediaType.Contains("video", StringComparison.OrdinalIgnoreCase) => ("watch", "Video"),
            MediaType.Audiobooks => ("listen", "Audiobook"),
            MediaType.Comics => ("read", "Comic"),
            MediaType.Books => ("read", "Book"),
            _ => ("read", "Media")
        };
        return new(row.Title + label, $"/details/work/{row.WorkId:D}?context={context}", kind);
    }
}
