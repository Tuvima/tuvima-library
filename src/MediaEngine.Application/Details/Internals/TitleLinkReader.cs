using System.Text.Json;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Details.Internals;

internal static class TitleLinkReader
{
    public static IReadOnlyList<TitleLinkDto> Read(IReadOnlyDictionary<string, string> values, DetailEntityType type, string metadataLanguage = "en")
    {
        var result = new List<TitleLinkDto>();
        var seen = new Dictionary<(string Key, string? Language, string Kind), int>();
        var scope = type switch
        {
            DetailEntityType.Movie => "movie",
            DetailEntityType.TvShow => "show",
            DetailEntityType.TvEpisode => "episode",
            DetailEntityType.TvSeason => "season",
            _ => null
        };
        if (scope is null)
        {
            return result;
        }

        var language = LanguageCodeNormalizer.ToIso6391(metadataLanguage);
        foreach (var (key, json) in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (ProviderTitleLinks.TryReadField(key, out var fieldScope, out var kind, out var identity)
                && scope == fieldScope && values.TryGetValue(identity, out var recordId))
            {
                AddLinks(recordId, json, kind);
            }
        }
        return result;

        void AddLinks(string id, string json, string kind)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return;
            }

            ProviderTitleLinks? snapshot;
            try { snapshot = JsonSerializer.Deserialize<ProviderTitleLinks>(json, MediaEngineJson.Web); }
            catch (JsonException) { return; }
            if (snapshot?.RecordId != id || snapshot.Links is null || string.IsNullOrWhiteSpace(snapshot.Source))
            {
                return;
            }

            var source = snapshot.Source.ToLowerInvariant() switch
            {
                "tmdb" => "TMDB",
                "tvdb" => "TheTVDB",
                _ => snapshot.Source
            };
            foreach (var link in snapshot.Links)
            {
                if (link is null || link.Kind != kind || OutsideLinks.WebPage(link.Url) is not { } url)
                {
                    continue;
                }

                if (kind == "trailer" && (language is null || LanguageCodeNormalizer.ToIso6391(link.Language) != language))
                {
                    continue;
                }

                var uri = new Uri(url);
                if (uri.Host.Length == 0 || uri.UserInfo.Length != 0)
                {
                    continue;
                }

                var identity = (ProviderTitleLink.DestinationKey(kind, uri), link.Language, kind);
                if (seen.TryGetValue(identity, out var index))
                {
                    var existing = result[index];
                    if (!existing.Source.Split(", ").Contains(source, StringComparer.Ordinal))
                    {
                        result[index] = existing with { Source = $"{existing.Source}, {source}" };
                    }

                    continue;
                }
                seen.Add(identity, result.Count);
                result.Add(new(link.Kind, url, link.Label ?? string.Empty, link.Language, source));
            }
        }
    }
}
