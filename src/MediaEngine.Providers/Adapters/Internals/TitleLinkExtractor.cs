using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Adapters;

internal static class TitleLinkExtractor
{
    internal static void Apply(List<ProviderClaim> claims, JsonNode node, ClaimRuleConfiguration rule,
        string defaultAdd, string source)
    {
        var record = (rule.JsonPath is null ? node : JsonPathEvaluator.Evaluate(node, rule.JsonPath)) as JsonObject;
        if (record?["id"]?.ToString() is not { Length: > 0 } id || rule.ClaimKey is null)
        {
            return;
        }

        var links = new List<ProviderTitleLink>();
        void Add(string kind, string? value, string? label = null, string? language = null)
        {
            if (OutsideLinks.WebPage(value) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Host.Length > 0 && uri.UserInfo.Length == 0)
            {
                links.Add(new(kind, uri.AbsoluteUri, label, language));
            }
        }

        if (!record.ContainsKey("homepage") && !record.ContainsKey("remoteIds") &&
            !record.ContainsKey("videos") && !record.ContainsKey("trailers"))
        {
            return;
        }

        Add("website", record["homepage"]?.ToString());
        foreach (var item in Objects(record["remoteIds"]))
        {
            var name = item["sourceName"]?.ToString()?.Trim();
            var externalId = item["id"]?.ToString();
            if (name?.ToLowerInvariant() is "official website" or "official website (website)" or "official site")
            {
                Add("website", externalId);
            }
            else if (name?.ToLowerInvariant() is "youtube" or "facebook" or "instagram" or "x" or "twitter")
            {
                Add("related", externalId, name);
            }
        }

        foreach (var trailer in Objects(record["trailers"]))
        {
            Add("trailer", trailer["url"]?.ToString(), trailer["name"]?.ToString(), trailer["language"]?.ToString());
        }

        foreach (var video in Objects((record["videos"] as JsonObject)?["results"]))
        {
            if (video["type"]?.ToString() != "Trailer" || video["key"]?.ToString() is not { Length: > 0 } key)
            {
                continue;
            }

            var url = video["site"]?.ToString() switch
            {
                "YouTube" => "https://www.youtube.com/watch?v=" + Uri.EscapeDataString(key),
                "Vimeo" when key.All(char.IsAsciiDigit) => "https://vimeo.com/" + key,
                _ => null
            };
            Add("trailer", url, video["name"]?.ToString(), video["iso_639_1"]?.ToString());
        }

        if (record.ContainsKey("homepage") || record["remoteIds"] is JsonArray)
        {
            AddSnapshot("website");
        }

        if (record["remoteIds"] is JsonArray)
        {
            AddSnapshot("related");
        }

        if (record["trailers"] is JsonArray || (record["videos"] as JsonObject)?["results"] is JsonArray)
        {
            AddSnapshot("trailer");
        }

        void AddSnapshot(string kind)
        {
            var snapshot = new ProviderTitleLinks(id, source, links.Where(link => link.Kind == kind).Distinct().ToArray());
            ClaimRuleEngine.AddClaim(claims, $"{rule.ClaimKey}_{kind}",
                JsonSerializer.Serialize(snapshot, MediaEngineJson.Web), rule.Confidence, rule.Add ?? defaultAdd);
        }
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node) =>
        node is JsonArray array ? array.OfType<JsonObject>() : [];
}
