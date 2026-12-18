using System.Text.Json;
using MediaEngine.Contracts.Taste;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment;

public sealed partial class ConnectedTasks
{
    private static readonly string[] Genres = ["Science fiction", "Sci-fi", "Fantasy", "Mystery", "Thriller", "Adventure", "Romance", "Drama", "Comedy", "Action", "Horror", "History", "Biography", "Documentary", "Animation", "Classical", "Jazz", "Rock", "Pop", "Crime", "Family", "Western", "Nonfiction"];
    private static readonly string[] Formats = ["Books", "Movies", "TV", "Comics", "Music", "Audiobooks"];
    private static string[] Normalize(IEnumerable<string> values, string[] allowed, int limit) =>
        values.Select(v => allowed.FirstOrDefault(x => x.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase)))
        .OfType<string>().Distinct().Take(limit).ToArray();

    private static object Preferences(TastePersonDto person) => new
    {
        genres = Normalize(person.Genres.OrderByDescending(v => v.Weight).Select(v => v.Value), Genres, 3),
        formats = Normalize(person.MediaMix.OrderByDescending(v => v.Value).Select(v => v.Key), Formats, 3),
        eras = Normalize(person.Eras.OrderByDescending(v => v.Weight).Select(v => v.Value), Enumerable.Range(190, 13).Select(i => $"{i * 10}s").ToArray(), 2)
    };

    public async Task<bool> TasteAsync(TastePersonDto person, string? approval, CancellationToken ct)
    {
        var choice = store.PersonalChoice(person.ProfileId);
        if (choice.Id is { } selected)
        {
            return await PersonalAsync(person, approval, selected, choice.Generation, ct);
        }
        var b = store.TaskRoute("TasteSummary");
        if (!Enabled(b, null) || store.Verified(b.Destination) is not { } server)
        {
            return false;
        }

        var input = Preferences(person);
        var words = JsonSerializer.SerializeToElement(input).EnumerateObject().SelectMany(p => p.Value.EnumerateArray()).Select(v => v.GetString()).ToArray();
        if (words.Length == 0)
        {
            return false;
        }

        var scope = person.ProfileId + "-" + b.Setting.Generation;
        var hash = AiFeatureFingerprint.Compute("m5-v1", "TasteSummary", scope, server.Id.ToString(), server.Model, JsonSerializer.Serialize(input));
        if (approval != null)
        {
            if (approval != hash)
            {
                return false;
            }

            return await AskAsync(b, input, scope, null, null, ct) != null;
        }
        if (store.Cached(hash) is { Length: > 0 } sentence)
        {
            person.Summary = sentence;
        }
        else
        {
            person.SummaryApproval = hash;
            person.SummaryPreview = store.ServiceName(server.Id) + " · " + string.Join(", ", words);
            if (server.Origin.StartsWith(AiRoutingRepository.Hosted, StringComparison.Ordinal))
            {
                var tariff = MediaEngine.AI.Connections.HostedTariff.Get(server.Origin[AiRoutingRepository.Hosted.Length..]);
                person.SummaryPreview += $" · Library estimated hold up to USD {(store.FullContext(AiRoutingRepository.Shared) ? tariff.Ceiling(512) : tariff.TaskHold) / 1000000m:0.000000}";
            }
        }
        return true;
    }

    private async Task<bool> PersonalAsync(TastePersonDto person, string? approval, string selected, long revision, CancellationToken ct)
    {
        var owner = person.ProfileId;
        var credential = store.CloudKey(owner, selected);
        bool Allowed() => switches.Approved(MediaEngine.AI.Infrastructure.AiFeature.TasteSummary)
            && store.PersonalChoice(owner) == (selected, revision);
        if (!Allowed() || credential == null || credential.VerifiedUntil <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            return false;
        }

        var input = Preferences(person);
        var words = JsonSerializer.SerializeToElement(input).EnumerateObject().SelectMany(p => p.Value.EnumerateArray()).Select(v => v.GetString()).ToArray();
        if (words.Length == 0)
        {
            return false;
        }

        var hash = AiFeatureFingerprint.Compute("personal-taste-v1", owner, selected, revision.ToString(), JsonSerializer.Serialize(input));
        if (approval != null)
        {
            if (approval != hash)
            {
                return false;
            }

            var schema = new { type = "object", additionalProperties = false, required = new[] { "summary" }, properties = new { summary = new { type = "string" } } };
            var reply = await cloud.RequestAsync(owner, selected, "TasteSummary", hash, Contract("TasteSummary").Instruction, input, schema,
                () => Task.FromResult(Allowed()), v => Valid(v, ["summary"]) && !string.IsNullOrWhiteSpace(v.GetProperty("summary").GetString()) && Allowed(), null, revision, ct);
            return reply != null;
        }
        if (cloud.ReadTaste(owner, selected, hash) is { Length: > 0 } cached)
        {
            person.Summary = cached;
        }
        else
        {
            var tariff = MediaEngine.AI.Connections.HostedTariff.Get(credential.Provider);
            person.SummaryApproval = hash;
            person.SummaryPreview = $"{credential.Provider} · {string.Join(", ", words)} · Your estimated hold up to USD {(store.FullContext(owner) ? tariff.Ceiling(512) : tariff.TaskHold) / 1000000m:0.000000}";
        }
        return true;
    }
}
