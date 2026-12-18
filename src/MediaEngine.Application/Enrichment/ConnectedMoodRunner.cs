using System.Diagnostics;
using MediaEngine.AI.Connections;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Enrichment;

public sealed class ConnectedMoodRunner(AiRoutingRepository store, IAiFeatureSwitches switches, IConfigurationLoader config,
    IVibeVocabularySource vocabulary, IAiFeaturePersistenceRepository persistence, LmStudioClient client, ISecretStore secrets, CloudInference cloud)
{
    private readonly SemaphoreSlim _queue = new(1, 1);

    private bool Enabled => switches.InsightsEnabled;

    private bool Allowed(string library) => config.LoadLibraries().Libraries.Any(l =>
        l.Id == library && !l.IsVault && l.Kind == LibraryKinds.Catalogued);

    public async Task<(int ItemsProcessed, string? Skip)?> RunAsync(CancellationToken ct)
    {
        var route = store.Current();
        if (route.Destination == "builtin")
        {
            return null;
        }

        var service = store.Verified(route.Destination);
        var status = route.Resolve(Enabled, service != null, service != null, route.Generation > 0 && route.Since != "pending");
        if (status != AiRouteStatus.Ready || service == null)
        {
            return (0, $"Mood tags: {status}");
        }

        if (!await _queue.WaitAsync(0, ct))
        {
            return (0, "Mood tags already running");
        }

        try
        {
            var rows = store.Candidates(route);
            int processed = 0, sent = 0;
            Guid? last = null;
            foreach (var item in rows)
            {
                ct.ThrowIfCancellationRequested();
                if (!Enabled || store.Current().Generation != route.Generation)
                {
                    break;
                }

                last = item.Work;
                if (!Allowed(item.Library))
                {
                    continue;
                }

                var category = item.Category.ToLowerInvariant() switch
                {
                    "movie" or "movies" or "tv" or "tvepisode" => "movies_tv",
                    "music" or "musicalbum" or "musictrack" => "music",
                    "comic" or "comics" => "comics",
                    "book" or "books" or "ebook" or "audiobook" or "audiobooks" => "books",
                    _ => null
                };
                if (category is null)
                {
                    continue;
                }

                string[] words = vocabulary.Current.GetForCategory(category)
                    .Where(x => x.Length is > 0 and <= 48 && !x.Any(char.IsControl))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(80).ToArray();
                if (words.Length == 0)
                {
                    continue;
                }

                var fingerprint = AiFeatureFingerprint.Compute("mood-v1", item.Work.ToString(), item.Claim.ToString(),
                    item.Description, category, string.Join('\n', words), service.Id.ToString(), service.Model);
                var guard = new MoodGuard(route.Generation, service.Id, item.Work, item.Claim, item.Library, item.Description);
                if (store.Attempted(fingerprint))
                {
                    continue;
                }

                bool reserved = false;
                async Task<bool> Admit()
                {
                    // Discovery may have waited on the network. Recheck authority at the send boundary.
                    if (!Enabled || !Allowed(item.Library))
                    {
                        return false;
                    }

                    reserved = await store.ReserveAsync(guard, fingerprint, service.Model, ct);
                    return reserved;
                }
                var timer = Stopwatch.StartNew();
                var outcome = "Unconfirmed";
                try
                {
                    var key = service.ProtectedKey == null ? null : secrets.Decrypt(service.ProtectedKey);
                    if (key is { Length: 0 } || !Enabled || store.Current().Generation != route.Generation)
                    {
                        outcome = "Cancelled";
                        break;
                    }
                    var hosted = service.Origin.StartsWith(AiRoutingRepository.Hosted, StringComparison.Ordinal);
                    var summary = item.Description[..Math.Min(1500, item.Description.Length)];
                    string[] tags;
                    if (hosted)
                    {
                        var schema = new
                        {
                            type = "object",
                            additionalProperties = false,
                            required = new[] { "tags" },
                            properties = new { tags = new { type = "array", items = new { type = "string", @enum = words } } }
                        };
                        var response = await cloud.RequestAsync(AiRoutingRepository.Shared, service.Id.ToString(), "mood", fingerprint,
                            "Choose one to five mood tags from the vocabulary.", new { category, summary, vocabulary = words }, schema, Admit,
                            v => v.EnumerateObject().Count() == 1 && v.GetProperty("tags").GetArrayLength() is >= 1 and <= 5 &&
                                v.GetProperty("tags").EnumerateArray().All(x => words.Contains(x.GetString(), StringComparer.Ordinal)),
                            store.CloudBatch(guard, route.Since), null, ct);
                        if (response == null)
                        {
                            break;
                        }

                        tags = response.Value.GetProperty("tags").EnumerateArray().Select(x => x.GetString()!).Distinct().ToArray();
                    }
                    else
                    {
                        tags = await client.TagsAsync(service.Origin, key, service.Model, summary, category, words, ct, service.Direct, Admit);
                    }

                    if (!reserved)
                    {
                        break;
                    }

                    if (!Enabled || !Allowed(item.Library))
                    {
                        outcome = "Discarded";
                        break;
                    }
                    var write = await persistence.ReplaceAiFeatureAsync(new AiFeatureWriteRequest(item.Work,
                        AiFeatureKeys.Vibe, new Dictionary<string, IReadOnlyList<string>> { ["vibe"] = tags },
                        new Dictionary<string, string?>(), WellKnownProviders.AiProvider, ClaimConfidence.AiDescription,
                        0.65, 0.75, (hosted ? service.Origin + "/" : service.Direct ? "llama.cpp/" : "lmstudio/") + service.Model, "mood-v1", fingerprint, guard), ct);
                    outcome = write.Status is AiFeatureStatus.Published or AiFeatureStatus.ReviewRequired ? "Completed" : "Discarded";
                    if (outcome == "Completed")
                    {
                        processed++;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (System.Text.Json.JsonException) when (reserved) { outcome = "Invalid response"; }
                catch (Exception)
                {
                    return (processed, reserved
                        ? "Response unconfirmed. The request will not be repeated."
                        : "Check the selected service. No description sent.");
                }
                finally
                {
                    if (reserved)
                    {
                        await store.FinishAsync(fingerprint, outcome, timer.ElapsedMilliseconds);
                    }
                }
                if (++sent >= 10)
                {
                    break;
                }
            }
            await store.AdvanceAsync(route, rows.Count < 200 && sent < 10 ? null : last, ct);
            return (processed, null);
        }
        finally { _queue.Release(); }
    }
}
