using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Enrichment;

/// <summary>Only the individual task builders can select fields for a model request.</summary>
public sealed partial class ConnectedTasks(AiRoutingRepository store, IAiFeatureSwitches switches, IConfigurationLoader config,
    IAiFeaturePersistenceRepository persistence, LmStudioClient client, ISecretStore secrets, CloudInference cloud)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Guid> _positions = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private sealed record DescriptionInput(
        [property: System.Text.Json.Serialization.JsonPropertyName("category")] string Category,
        [property: System.Text.Json.Serialization.JsonPropertyName("description")] string Description);

    private static readonly string[] Lists = ["themes", "mood", "content_warnings", "contributors"];
    private static readonly string[] Scalars = ["tldr", "setting", "time_period", "audience", "pace"];

    private static (string Instruction, string[] Fields) Contract(string task) => task switch
    {
        "DescriptionIntelligence" => ("Extract themes, mood, warnings, setting, era, audience, pace and a short factual summary. Use empty values for missing facts.", ["themes", "mood", "content_warnings", .. Scalars]),
        "Contributors" => ("Extract only explicitly credited contributors. Use Name | role with author, writer, director, narrator or illustrator. If uncertain return an empty list. Never invent a name.", ["contributors"]),
        "SeriesAlignment" => ("Suggest the main series position as a decimal string only if known. Use an empty string when ambiguous or missing. Never infer from display order.", ["position"]),
        "TasteSummary" => ("Write one short sentence in second person. Mention only preferences explicitly present. Ignore empty lists entirely. Never infer a lack of preference or invent personal details.", ["summary"]),
        "SmartLabeling" => ("Extract the exact title from the supplied words, removing release noise. Use an empty string if uncertain.", ["title"]),
        "TypeLogic" => ("Classify as Movies, TV, Music, Audiobooks, Books, Comics or Unknown. Abstain if uncertain.", ["mediaType"]),
        _ => throw new ArgumentException(nameof(task))
    };

    private static bool Clean(string? s, int length) => s != null && s.Length <= length && !s.Any(char.IsControl)
        && s.IndexOfAny(['<', '>', '\\', '/']) < 0;
    private static bool Valid(JsonElement value, string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != fields.Length)
        {
            return false;
        }

        return fields.All(k => value.TryGetProperty(k, out var v) && (Lists.Contains(k)
            ? v.ValueKind == JsonValueKind.Array && v.GetArrayLength() <= 8 && v.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String && Clean(x.GetString(), 96) && !string.IsNullOrWhiteSpace(x.GetString()))
            : v.ValueKind == JsonValueKind.String && Clean(v.GetString(), k is "summary" or "tldr" ? 480 : 150)));
    }

    private bool Enabled(TaskBinding binding, string? library)
    {
        var id = binding.Setting.TaskId;
        var feature = id == "Contributors" ? AiFeature.DescriptionIntelligence : Enum.Parse<AiFeature>(id);
        return binding.Authorized && switches.Approved(feature) && store.TaskRoute(id) == binding
            && (id is not ("SmartLabeling" or "TypeLogic") || library != null && store.FilingAllowed(library))
            && (library == null || config.LoadLibraries().Libraries.Any(l => l.Id == library && !l.IsVault && l.Kind == LibraryKinds.Catalogued));
    }

    private async Task<(JsonElement Value, string Fingerprint, string Model)?> AskAsync(TaskBinding binding, object input, string scope,
        string? library, MoodGuard? guard, CancellationToken ct)
    {
        var task = binding.Setting.TaskId;
        if (!Enabled(binding, library) || store.Verified(binding.Destination) is not { } service)
        {
            return null;
        }

        var fingerprint = AiFeatureFingerprint.Compute("m5-v1", task, scope, service.Id.ToString(), service.Model, JsonSerializer.Serialize(input));
        if (store.Attempted(fingerprint) || !await _gate.WaitAsync(0, ct))
        {
            return null;
        }

        var reserved = false;
        try
        {
            var (instruction, fields) = Contract(task);
            if (task == "Contributors" && input is DescriptionInput { Category: "Books" or "Book" })
            {
                instruction = "Extract the explicitly named author, if present. Return one item like Jane Doe | author or an empty list. Never invent a name.";
            }
            object word = new { type = "string" };
            object Field(string key) => key switch
            {
                "mediaType" => new { type = "string", @enum = new[] { "Movies", "TV", "Music", "Audiobooks", "Books", "Comics", "Unknown" } },
                "position" => new { type = "string", pattern = @"^([0-9]{1,4}(\.[0-9]{1,3})?)?$" },
                "contributors" => new { type = "array", items = new { type = "string", maxLength = 96 }, maxItems = 4 },
                _ when Lists.Contains(key) => new { type = "array", items = word, maxItems = 8 },
                _ => word
            };
            var schema = new
            {
                type = "object",
                additionalProperties = false,
                required = fields,
                properties = fields.ToDictionary(k => k, Field)
            };
            var key = service.ProtectedKey == null ? null : secrets.Decrypt(service.ProtectedKey);
            if (service.ProtectedKey != null && string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            async Task<bool> Admit() => reserved = Enabled(binding, library) && await store.BeginTaskAsync(binding, service, fingerprint, guard, ct);
            var hosted = service.Origin.StartsWith(AiRoutingRepository.Hosted, StringComparison.Ordinal);
            JsonElement value;
            if (hosted)
            {
                var batch = guard == null ? null : store.CloudBatch(guard, binding.Setting.Since);
                var response = await cloud.RequestAsync(AiRoutingRepository.Shared, service.Id.ToString(), task, fingerprint,
                    instruction, input, schema, Admit, v => Valid(v, fields) && Enabled(binding, library), batch, null, ct);
                if (response == null)
                {
                    return null;
                }

                value = response.Value;
            }
            else
            {
                value = await client.GenerateAsync(service.Origin, key, service.Model, service.Direct, instruction, input, schema, Admit, ct);
            }

            if (!Valid(value, fields) || !Enabled(binding, library) || !await store.CompleteAsync(binding, service.Id, fingerprint,
                task == "TasteSummary" ? value.GetProperty("summary").GetString() : null, guard, ct))
            {
                return null;
            }

            reserved = false;
            return (value, fingerprint, (hosted ? service.Origin + "/" : service.Direct ? "llama.cpp/" : "lmstudio/") + service.Model);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
        finally
        {
            _gate.Release();
            if (reserved)
            {
                await store.FinishAsync(fingerprint, "Unconfirmed", 0);
            }
        }
    }

    public async Task<int?> EnrichAsync(string task, CancellationToken ct)
    {
        var binding = store.TaskRoute(task);
        if (binding.Destination == "builtin")
        {
            return null;
        }

        if (!Enabled(binding, null))
        {
            return 0;
        }

        int count = 0, attempts = 0;
        var page = store.Inputs(binding, _positions.TryGetValue(task, out var cursor) ? cursor : null).ToArray();
        var inspected = 0;
        foreach (var item in page)
        {
            ct.ThrowIfCancellationRequested();
            if (attempts >= 10)
            {
                break;
            }

            _positions[task] = item.Work;
            inspected++;
            if (!Enabled(binding, item.Library))
            {
                continue;
            }

            if (!Enum.TryParse<MediaEngine.Domain.Enums.MediaType>(item.Category, true, out var mediaType)
                || !Enum.IsDefined(mediaType) || mediaType == MediaEngine.Domain.Enums.MediaType.Unknown)
            {
                continue;
            }

            var series = task == "SeriesAlignment";
            if (series && (!Clean(item.Text, 160) || !Clean(item.Series, 160) || string.IsNullOrWhiteSpace(item.Series)))
            {
                continue;
            }

            var guard = new MoodGuard(binding.Setting.Generation, Guid.Parse(binding.Destination), item.Work, item.Claim, item.Library, item.Text, task, item.Series);
            object input = series ? new { title = item.Text, series = item.Series } : new DescriptionInput(mediaType.ToString(), item.Text[..Math.Min(1500, item.Text.Length)]);
            var feature = series ? AiFeatureKeys.SeriesAlignment : task == "Contributors" ? "contributor_suggestions" : AiFeatureKeys.DescriptionIntelligence;
            var previous = await persistence.GetAiFeatureStateAsync(item.Work, feature, ct);
            if (previous?.CanAttempt(DateTimeOffset.UtcNow) == false)
            {
                continue;
            }

            var scope = item.Work.ToString() + item.Claim;
            if (store.Verified(binding.Destination) is not { } service)
            {
                break;
            }

            var key = AiFeatureFingerprint.Compute("m5-v1", task, scope, service.Id.ToString(), service.Model, JsonSerializer.Serialize(input));
            if (store.Attempted(key) || previous?.IsCurrent(key) == true)
            {
                continue;
            }

            attempts++;
            var answer = await AskAsync(binding, input, scope, item.Library, guard, ct);
            if (answer is not { } result || !Enabled(binding, item.Library))
            {
                continue;
            }

            var arrays = new Dictionary<string, IReadOnlyList<string>>();
            var scalars = new Dictionary<string, string?>();
            if (series)
            {
                var raw = result.Value.GetProperty("position").GetString();
                if (!decimal.TryParse(raw, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var position)
                    || position is <= 0 or > 10000)
                {
                    continue;
                }

                scalars["series_position"] = position.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                foreach (var p in result.Value.EnumerateObject())
                {
                    if (Lists.Contains(p.Name))
                    {
                        var words = p.Value.EnumerateArray().Select(v => v.GetString()!).Distinct(StringComparer.OrdinalIgnoreCase)
                            .Where(v => p.Name != "contributors" || v.Split('|') is [var name, var role] && name.Trim().Length > 1 && role.Trim().ToLowerInvariant() is "author" or "writer" or "director" or "narrator" or "illustrator" && item.Text[..Math.Min(1500, item.Text.Length)].Contains(name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
                        if (words.Length > 0)
                        {
                            arrays[p.Name == "contributors" ? "suggested_contributors" : p.Name] = words;
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(p.Value.GetString()))
                    {
                        scalars[p.Name] = p.Value.GetString();
                    }
                }
            }
            if (arrays.Count + scalars.Count == 0)
            {
                continue;
            }

            var write = await persistence.ReplaceAiFeatureAsync(new AiFeatureWriteRequest(item.Work, feature, arrays, scalars,
                WellKnownProviders.AiProvider, 0.7, 0.65, 0.9, result.Model, "m5-v1", result.Fingerprint, guard), ct);
            if (write.PublishedFields.Count > 0)
            {
                count++;
            }
        }
        if (inspected == page.Length && page.Length < 200)
        {
            _positions.TryRemove(task, out _);
        }

        return count;
    }
}
