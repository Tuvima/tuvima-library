using System.Text.Json.Nodes;
using MediaEngine.Domain.Models;

namespace MediaEngine.Providers.Services;

internal static class EpisodeCreditReader
{
    // Null means unverified. Only a complete, identified response may replace existing evidence.
    internal static IReadOnlyList<TvPersonCredit>? Read(JsonNode? payload, string episodeId)
    {
        if (payload is not JsonObject obj || obj["id"]?.ToString() != episodeId ||
            obj["cast"] is not JsonArray cast || obj["guest_stars"] is not JsonArray guests ||
            obj["crew"] is not JsonArray crew)
        {
            return null;
        }

        var result = new List<TvPersonCredit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in new[] { cast, guests, crew })
        {
            foreach (var node in group)
            {
                if (node is not JsonObject person || !long.TryParse(person["id"]?.ToString(), out var id) || id <= 0 ||
                    person["credit_id"]?.ToString().Trim() is not { Length: > 0 } credit ||
                    person["name"]?.ToString().Trim() is not { Length: > 0 } name)
                {
                    return null;
                }

                var job = group == crew ? person["job"]?.ToString().Trim() : "Actor";
                if (string.IsNullOrWhiteSpace(job))
                {
                    return null;
                }

                if (seen.Add(credit))
                {
                    result.Add(new(person["id"]!.ToString(), credit, name, job, person["character"]?.ToString(),
                        person["profile_path"]?.ToString(), int.TryParse(person["order"]?.ToString(), out var order) ? order : result.Count));
                }
            }
        }

        return result;
    }
}
