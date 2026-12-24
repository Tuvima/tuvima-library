using System.Text.Json;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Models;

namespace MediaEngine.Ingestion.Services;

public sealed partial class WriteBackService
{
    public async Task<MusicTagFileDto?> PreviewMusicTagsAsync(Guid assetId, CancellationToken ct = default) =>
        (await InspectMusicFileAsync(assetId, ct))?.Review;

    private sealed record Inspection(MusicTagFileDto Review, string? ContentHash);

    private async Task<Inspection?> InspectMusicFileAsync(Guid assetId, CancellationToken ct)
    {
        var asset = await _assetRepo.FindByIdAsync(assetId, ct);
        var lineage = await _workRepo.GetLineageByAssetAsync(assetId, ct);
        if (asset is null || lineage?.MediaType != MediaType.Music || asset.RenditionPurpose != RenditionPurpose.Original)
        {
            return null;
        }
        var path = asset.FilePathRoot;
        var name = Path.GetFileName(path);
        Inspection Block(string reason) => new(new MusicTagFileDto(assetId, name, null, reason, []), null);
        if (asset.IsOrphaned || asset.Status != AssetStatus.Normal || !File.Exists(path))
        {
            return Block("unavailable");
        }
        var tagger = _taggers.OfType<AudioMetadataTagger>().FirstOrDefault(candidate => candidate.CanHandle(path));
        if (tagger is null || _claims is null)
        {
            return Block("unsupported");
        }

        var config = _configLoader.LoadConfig<WriteBackConfiguration>("", "writeback") ?? new();
        var fields = _configLoader.LoadConfig<WritebackFieldsConfiguration>("", "writeback-fields") ?? new();
        var keys = fields.Music.Concat(fields.MusicReview).Select(key => key.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excluded = config.ExcludeFields.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entities = new[] { lineage.AssetId, lineage.EditionId, lineage.WorkId, lineage.TargetForParentScope }.Distinct().ToList();
        var values = await _canonicalRepo.GetByEntitiesAsync(entities, ct);
        var claims = await _claims.GetByEntitiesAsync(entities, ct);
        var locks = claims.Values.SelectMany(group => group).Where(c => c.IsUserLocked)
            .Select(c => c.ClaimKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var proposals = EffectiveWritebackMetadataComposer.Compose(lineage, values, keys, excluded);
        var conflicts = values.Values.SelectMany(group => group)
            .Where(c => c.IsConflicted || c.NeedsReview
                || (c.Key == BridgeIdKeys.MusicBrainzReleaseId && !proposals.ContainsKey(c.Key)))
            .Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // These names share one physical tag. A lock or exclusion on one protects both.
        foreach (var set in new[] { locks, conflicts, excluded })
        {
            foreach (var (first, second) in new[] { ("year", "release_date"), ("artist", "author"),
                ("album", "series"), ("composer", "narrator"), ("track_number", "series_position") })
            {
                if (set.Contains(first) || set.Contains(second))
                {
                    set.Add(first);
                    set.Add(second);
                }
            }
        }
        if (proposals.TryGetValue("release_date", out var date) && proposals.TryGetValue("year", out var year)
            && !date.StartsWith(year, StringComparison.Ordinal))
        {
            conflicts.Add("year");
            conflicts.Add("release_date");
        }
        var source = _libraryResolver?.ResolveSourceForPath(path);
        var allowed = source is not null && _sourceMutationGate.Evaluate(new SourceMutationRequest
        {
            Source = FileSourceMutationPolicyFactory.Create(source.Library, source.Source),
            Mutation = SourceMutationKind.MetadataWriteback,
            Path = path,
        }).Allowed;
        try
        {
            var file = new FileInfo(path);
            if (file.LinkTarget is not null)
            {
                return Block("unavailable");
            }
            var rows = tagger.Review(path, proposals, locks, conflicts, excluded, keys);
            var reason = !allowed ? "protected" : fields.Music.Count == 0 || !config.AllowsTrigger("manual_override") ? "disabled"
                : file.IsReadOnly || File.Exists(path + BackedUpMetadataTagger.BackupSuffix) ? "protected"
                : rows.All(row => row.State != "change") ? "unchanged" : null;
            string? contentHash = null;
            string? revision = null;
            if (reason is null)
            {
                await using var stream = File.OpenRead(path);
                contentHash = Hashing.Sha256Hex(stream);
                revision = Hashing.Sha256Hex(JsonSerializer.Serialize(new { assetId, lineage, path, contentHash, rows }));
            }
            return new Inspection(new MusicTagFileDto(assetId, name, revision, reason, rows), contentHash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException
            or TagLib.UnsupportedFormatException or NotSupportedException or FormatException)
        {
            return Block("unavailable");
        }
    }
}
