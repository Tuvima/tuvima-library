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
        }
        return true;
    }
}
