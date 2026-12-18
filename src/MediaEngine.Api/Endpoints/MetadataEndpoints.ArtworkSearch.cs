using MediaEngine.Api.Http;
using MediaEngine.Application.Canonical;
using MediaEngine.Application.Matching;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Caching.Memory;

namespace MediaEngine.Api.Endpoints;

public static partial class MetadataEndpoints
{
    // Search titles in the source catalogue selected by the editor. No identity or claims are written.
    // A chosen image goes through the same validated download and artwork link as a pasted URL.
    private static async Task<IResult> SearchArtworkAsync(Guid entityId, string query, string sourceType, string role,
        RetailMatchPreviewService retail, ProviderApiClient tvdb, ImageEnrichmentService images,
        IEnumerable<FanartArtworkProvider> fanart, [Microsoft.AspNetCore.Mvc.FromServices] IExternalLookupGuard guard, IProviderAudienceGate audience,
        IConfigurationLoader configuration, IHttpClientFactory clients, IMemoryCache cache, CancellationToken ct, string? provider = null)
    {
        if (query.Trim().Length is 0 or > 160 || role is not ("Primary" or "Background" or "Logo" or "Portrait")
            || !Enum.TryParse<MediaType>(sourceType, out var type)
            || type is not (MediaType.Movies or MediaType.TV or MediaType.Books or MediaType.Audiobooks or MediaType.Comics or MediaType.Music))
        {
            return ApiErrors.BadRequest("Choose a source catalogue and enter a title.");
        }

        if (await guard.BlocksEntityAsync(entityId, ct))
        {
            return ApiErrors.BadRequest("Online lookup is disabled for this item.");
        }

        var available = new List<ArtworkSearchImageDto>();
        var failures = new List<string>();
        var found = new List<(string Key, string Provider, string Title, string Url, string? Thumb)>();
        var galleryRole = role == "Portrait" ? "Primary" : role;
        foreach (var source in retail.ListProviders(type).Where(p => p.Enabled && !p.NeedsKey).DistinctBy(p => p.Name))
        {
            var config = configuration.LoadProvider(source.Name);
            if (config is null || config.AdultOnly || !config.ProviderCapabilities.Contains("artwork")
                || !await audience.MayAskAboutItemAsync(source.Name, entityId, ct))
            {
                continue;
            }

            if (provider == "options")
            {
                available.Add(new(source.Name, source.DisplayName, "", ""));
                continue;
            }
            if (provider is not (null or "*") && provider != source.Name)
            {
                continue;
            }

            if (galleryRole != "Primary" && source.Name is not ("tmdb" or "tvdb"))
            {
                continue;
            }

            try
            {
                if (source.Name == "tvdb")
                {
                    var hits = await tvdb.GetAsync("tvdb", "search", ProviderApiClient.Args(("query", query.Trim())), ct);
                    foreach (var show in TvMatchBrowserMapper.MapShows(hits, null, 3))
                    {
                        var art = await DiscoverTvdbArtworkAsync("series", show.SeriesId, tvdb, ct);
                        foreach (var entry in art.Where(a => a.Role == galleryRole).Take(6))
                        {
                            found.Add((source.Name, source.DisplayName, show.Name, entry.Candidate.Url, entry.Candidate.ThumbnailUrl));
                        }

                        await SupplementalAsync(show.SeriesId, show.Name);
                    }
                    continue;
                }

                var result = await retail.SearchAsync(new SearchRetailRequest(query.Trim(), sourceType, 8, ProviderName: source.Name), ct);
                if (result.ProviderErrors.Count > 0)
                {
                    failures.Add(source.DisplayName);
                }

                foreach (var hit in result.Candidates.Take(source.Name == "tmdb" ? 3 : 8))
                {
                    if (galleryRole == "Primary" && !string.IsNullOrWhiteSpace(hit.CoverUrl))
                    {
                        found.Add((source.Name, source.DisplayName, hit.Title, hit.CoverUrl, null));
                    }

                    if (source.Name != "tmdb" || !int.TryParse(hit.ProviderItemId, out var id) || id <= 0)
                    {
                        continue;
                    }

                    var gallery = await images.SearchGalleryAsync(type, id, galleryRole, ct);
                    foreach (var art in gallery.Items.Take(6))
                    {
                        found.Add((source.Name, source.DisplayName, hit.Title, art.Url, art.ThumbnailUrl));
                    }

                    if (type == MediaType.Movies)
                    {
                        await SupplementalAsync(id.ToString(), hit.Title);
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                failures.Add(source.DisplayName);
            }
        }

        async Task SupplementalAsync(string id, string title)
        {
            if (provider is not (null or "*") || galleryRole == "Primary" || fanart.FirstOrDefault() is not { Available: true } extra)
            {
                return;
            }

            var key = type == MediaType.TV ? BridgeIdKeys.TvdbId : BridgeIdKeys.TmdbId;
            var options = await extra.GetAsync(entityId, type, new Dictionary<string, string> { [key] = id }, ct);
            if (options.TryGetValue(galleryRole == "Logo" ? AssetType.Logo : AssetType.Background, out var url))
            {
                found.Add(("fanart_tv", "Fanart.tv", title, url, null));
            }
        }

        if (provider == "options")
        {
            return Results.Ok(new ArtworkSearchDto(available, []));
        }

        var candidates = found.DistinctBy(i => i.Url).Take(48).ToArray();
        var previews = new ArtworkSearchImageDto?[candidates.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct }, async (index, token) =>
            {
                var item = candidates[index];
                var preview = await RetailCandidateArtworkPreview.LoadAsync(item.Key,
                    string.IsNullOrWhiteSpace(item.Thumb) ? item.Url : item.Thumb, clients, cache, token);
                if (preview is not null)
                {
                    previews[index] = new(item.Provider, item.Title, item.Url, preview);
                }
            });
        return Results.Ok(new ArtworkSearchDto(previews.OfType<ArtworkSearchImageDto>().ToList(), failures.Distinct().ToList()));
    }
}
