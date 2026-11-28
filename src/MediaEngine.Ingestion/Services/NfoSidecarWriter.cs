using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Services;

/// <summary>
/// Writes Library's own NFO files (spec "Write NFO files"): one per film and episode, named after the media file, and
/// <c>tvshow.nfo</c> in each show folder. Only in folders Library may change, only for matched titles, never over another
/// app's NFO file, and never anything but the title, year, description, season and episode numbers and the TMDB, TheTVDB and
/// IMDb IDs. A file Library wrote itself carries a marker line and is the only kind it updates.
/// </summary>
public sealed class NfoSidecarWriter : INfoSidecarWriter
{
    private readonly IMediaAssetRepository _assets;
    private readonly ICanonicalValueRepository _canonical;
    private readonly IWorkRepository _works;
    private readonly ILibraryFolderResolver _libraries;
    private readonly ISourceMutationPolicyGate _gate;
    private readonly ILogger<NfoSidecarWriter> _logger;

    public NfoSidecarWriter(
        IMediaAssetRepository assets,
        ICanonicalValueRepository canonical,
        IWorkRepository works,
        ILibraryFolderResolver libraries,
        ISourceMutationPolicyGate gate,
        ILogger<NfoSidecarWriter> logger)
    {
        _assets = assets;
        _canonical = canonical;
        _works = works;
        _libraries = libraries;
        _gate = gate;
        _logger = logger;
    }

    public async Task<NfoWriteResult> WriteForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await _assets.FindByIdAsync(assetId, ct).ConfigureAwait(false);
        var mediaPath = asset?.FilePathRoot;
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
        {
            return new NfoWriteResult(NfoWriteKind.NotApplicable);
        }

        // D1, D2: only a library with the switch on, and only in a folder Library may change.
        var resolved = _libraries.ResolveSourceForPath(mediaPath);
        if (resolved is null || !resolved.Library.WriteNfo)
        {
            return new NfoWriteResult(NfoWriteKind.NotApplicable);
        }

        var policy = FileSourceMutationPolicyFactory.Create(resolved.Library, resolved.Source);
        var decision = _gate.Evaluate(new SourceMutationRequest { Source = policy, Mutation = SourceMutationKind.NfoWrite, Path = mediaPath });
        if (!decision.Allowed)
        {
            return new NfoWriteResult(NfoWriteKind.NotApplicable, decision.Reason);
        }

        var lineage = await _works.GetLineageByAssetAsync(assetId, ct).ConfigureAwait(false);
        if (lineage is null || lineage.MediaType is not (MediaType.Movies or MediaType.TV))
        {
            return new NfoWriteResult(NfoWriteKind.NotApplicable);
        }

        // Values sit on the asset, edition or Work depending on the scope that wrote them; self reads from the closest one outward.
        var selfEntities = new[] { lineage.AssetId, lineage.EditionId, lineage.TargetForSelfScope };
        var parentEntities = new[] { lineage.TargetForParentScope };
        var values = await _canonical.GetByEntitiesAsync(selfEntities.Concat(parentEntities).Distinct().ToList(), ct).ConfigureAwait(false);

        string? From(IEnumerable<Guid> entities, string key)
        {
            foreach (var entity in entities)
            {
                if (values.TryGetValue(entity, out var list)
                    && list.FirstOrDefault(v => v.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v.Value))?.Value is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        string? Self(string key) => From(selfEntities, key);
        string? Parent(string key) => From(parentEntities.Concat(selfEntities), key);

        var tmdb = Parent(BridgeIdKeys.TmdbId);
        var tvdb = Parent(BridgeIdKeys.TvdbId);
        var imdb = Parent(BridgeIdKeys.ImdbId);

        // D5: only matched titles get a file.
        if (tmdb is null && tvdb is null && imdb is null)
        {
            return new NfoWriteResult(NfoWriteKind.NotApplicable);
        }

        try
        {
            if (lineage.MediaType == MediaType.Movies)
            {
                var film = new NfoFileContent(NfoFileShape.Movie, Self(MetadataFieldConstants.Title), Year(Self(MetadataFieldConstants.Year)),
                    Self(MetadataFieldConstants.Description), null, null, tmdb, null, imdb);
                return await WriteOneAsync(Path.ChangeExtension(mediaPath, ".nfo"), film, ct).ConfigureAwait(false);
            }

            var episodeIds = (Tmdb: Self(BridgeIdKeys.TmdbEpisodeId), Tvdb: Self(BridgeIdKeys.TvdbEpisodeId));
            var episode = new NfoFileContent(NfoFileShape.Episode,
                Self(MetadataFieldConstants.EpisodeTitle) ?? Self(MetadataFieldConstants.Title), null,
                Self(MetadataFieldConstants.EpisodeDescription),
                Whole(Self(MetadataFieldConstants.SeasonNumber)), Whole(Self(MetadataFieldConstants.EpisodeNumber)),
                episodeIds.Tmdb, episodeIds.Tvdb, null);
            var episodeResult = await WriteOneAsync(Path.ChangeExtension(mediaPath, ".nfo"), episode, ct).ConfigureAwait(false);

            var show = new NfoFileContent(NfoFileShape.TvShow, Parent(MetadataFieldConstants.ShowName) ?? Parent(MetadataFieldConstants.Title),
                Year(Parent(MetadataFieldConstants.Year)), Parent(MetadataFieldConstants.ShowDescription) ?? Parent(MetadataFieldConstants.Description),
                null, null, tmdb, tvdb, imdb);
            var showResult = await WriteOneAsync(Path.Combine(ShowFolder(Path.GetDirectoryName(mediaPath)!), "tvshow.nfo"), show, ct).ConfigureAwait(false);

            return episodeResult.Kind == NfoWriteKind.Failed ? episodeResult : showResult.Kind == NfoWriteKind.Failed ? showResult : episodeResult;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write the NFO file for {Path}", mediaPath);
            return new NfoWriteResult(NfoWriteKind.Failed, ex.Message);
        }
    }

    /// <summary>The show folder is the folder above a "Season 1", "Specials" or similar folder, else the episode's own folder.</summary>
    public static string ShowFolder(string episodeFolder)
    {
        var name = Path.GetFileName(episodeFolder);
        var parent = Path.GetDirectoryName(episodeFolder);
        var isSeasonFolder = name.StartsWith("season", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("specials", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("series ", StringComparison.OrdinalIgnoreCase);
        return parent is not null && isSeasonFolder ? parent : episodeFolder;
    }

    private async Task<NfoWriteResult> WriteOneAsync(string nfoPath, NfoFileContent content, CancellationToken ct)
    {
        var existed = File.Exists(nfoPath);
        // D4: another app's file is never touched; only a file carrying Library's marker is updated.
        if (existed && !NfoHintReader.IsWrittenByLibrary(nfoPath))
        {
            return new NfoWriteResult(NfoWriteKind.LeftAlone);
        }

        var text = NfoFileBuilder.Build(content);
        if (existed && string.Equals(await File.ReadAllTextAsync(nfoPath, ct).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            return new NfoWriteResult(NfoWriteKind.Unchanged);
        }

        var temp = nfoPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await File.WriteAllTextAsync(temp, text, new System.Text.UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(temp, nfoPath, overwrite: existed);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        return new NfoWriteResult(existed ? NfoWriteKind.Updated : NfoWriteKind.Written);
    }

    private static int? Year(string? value) =>
        value is { Length: >= 4 } && int.TryParse(value.AsSpan(0, 4), out var year) && year > 0 ? year : null;

    private static int? Whole(string? value) => int.TryParse(value, out var n) && n >= 0 ? n : null;
}
