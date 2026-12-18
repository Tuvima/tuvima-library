using System.Text.Json.Nodes;
using MediaEngine.Domain.Models;

namespace MediaEngine.Providers.Services;

internal static class EpisodeCreditReader
{
    internal static IReadOnlyList<TvPersonCredit> SeasonDirectors(IReadOnlyList<JsonNode> episodes,
        string showId, int season, string episodeId, int number)
    {
        // The provider order must agree with the local order. Never borrow a season from a
        // different show or import its episode list into the library.
        var verified = episodes.OfType<JsonObject>().Where(ep =>
            ep["show_id"]?.ToString() == showId && int.TryParse(ep["season_number"]?.ToString(), out var s)
            && s == season && int.TryParse(ep["episode_number"]?.ToString(), out var n) && n > 0).ToList();
        if (!verified.Any(ep => ep["id"]?.ToString() == episodeId &&
            int.TryParse(ep["episode_number"]?.ToString(), out var n) && n == number))
        {
            return [];
        }

        var directors = new Dictionary<string, TvPersonCredit>();
        foreach (var ep in verified)
        {
            if (ep["crew"] is not JsonArray crew)
            {
                continue;
            }

            foreach (var person in crew.OfType<JsonObject>())
            {
                if (person["job"]?.ToString() != "Director" || person["name"]?.ToString().Trim() is not { Length: > 0 } name
                    || person["credit_id"]?.ToString() is not { Length: > 0 } credit
                    || person["id"]?.ToString() is not { } id || !long.TryParse(id, out var numeric) || numeric <= 0)
                {
                    continue;
                }

                directors.TryAdd(id, new(id, credit, name, "Director", null, person["profile_path"]?.ToString(), directors.Count));
            }
        }
        return directors.Values.ToList();
    }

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
        var actors = new HashSet<long>();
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

                if (group != crew && !actors.Contains(id) && actors.Count >= 20)
                {
                    continue;
                }

                if (group != crew)
                {
                    actors.Add(id);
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
