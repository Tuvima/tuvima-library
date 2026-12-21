using System.Collections.Concurrent;
using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment;

/// <summary>Owner, grant and price checks for one stateless, non-retrying request.</summary>
public sealed class CloudInference(AiRoutingRepository store, HostedAiClient client, ISecretStore secrets, TimeProvider clock)
{
    public const string Shared = AiRoutingRepository.Shared;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _busy = new();
    private readonly SemaphoreSlim _checks = new(2);
    internal static bool PriceCurrent(DateTimeOffset now) =>
        now >= new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero) && now < HostedTariff.Expires;
    private bool Priced => PriceCurrent(clock.GetUtcNow());

    private const string SampleInstruction = "Classify the mood. Choose tense or calm.";
    private static readonly object SampleInput = new { description = "Two explorers race to escape a collapsing station." };
    private static readonly object SampleSchema = new { type = "object", additionalProperties = false, required = new[] { "tag" }, properties = new { tag = new { type = "string", @enum = new[] { "tense", "calm" } } } };

    private CloudModel Model(HostedTariff tariff, bool full)
    {
        var sample = HostedAiClient.Prepare(tariff, SampleInstruction, SampleInput, SampleSchema, 128);
        return new(tariff.Provider, tariff.Model, (full ? tariff.Ceiling(128) : sample.Micros) / 1000000m, (full ? tariff.Ceiling(512) : tariff.TaskHold) / 1000000m, Priced, full ? tariff.Context + 128 : sample.Tokens);
    }

    public async Task<CloudOverview> OverviewAsync(string owner, CancellationToken ct)
    {
        var state = await store.CloudAsync(owner, [], ct);
        return state with { Models = HostedTariff.Catalog.Select(t => Model(t, state.Limits.FullContext)).ToList() };
    }

    private static string Prefix(string owner, string id, string provider) => $"cloud-v1|{owner}|{id}|{provider}|";

    public async Task<CloudResult> ChangeAsync(string owner, CloudCommand command, CancellationToken ct)
    {
        if (command.Owner != owner)
        {
            return new(false, "Profile changed. Refresh this page.");
        }

        try
        {
            if (command.Operation == "save")
            {
                if (!command.Approved || command.Key is not { Length: > 0 and <= 4096 } key || command.Provider == null)
                {
                    return new(false, "Review the provider and enter an API key.");
                }

                var tariff = HostedTariff.Get(command.Provider);
                var id = command.Id ?? (owner == Shared ? store.RestoredAccount(command.Provider) : null) ?? Guid.NewGuid().ToString();
                if (command.Id != null && store.CloudKey(owner, id)?.Provider != command.Provider)
                {
                    return new(false, "Select your own connection.");
                }

                if (!await _checks.WaitAsync(0, ct))
                {
                    return new(false, "A check is already in progress.");
                }

                try
                {
                    if (!await client.CheckAsync(tariff, key, ct))
                    {
                        return new(false, "This model is unavailable.");
                    }
                }
                finally { _checks.Release(); }
                var encrypted = secrets.Encrypt(Prefix(owner, id, command.Provider) + key);
                if (string.IsNullOrWhiteSpace(encrypted) || !await store.ChangeCloudAsync(owner, command with { Id = id, Key = null }, encrypted, tariff.Model, ct))
                {
                    return new(false, "Settings changed. Refresh and try again.");
                }

                Cancel(id);
                return new(true, "Access checked. Set limits and run a sample before use.");
            }
            if (command.Operation == "sample" && command.Approved && command.Id is { } selected)
            {
                var response = await RequestAsync(owner, selected, "Sample", command.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    SampleInstruction, SampleInput, SampleSchema,
                    () => Task.FromResult(true), v => v.EnumerateObject().Count() == 1 && v.GetProperty("tag").GetString() is "tense" or "calm", null, command.Revision, ct);
                return response.HasValue ? new(true, "Test completed. No task was enabled.") : new(false, "Test paused or unsuccessful. Check limits, access and held charges.");
            }
            if (command.Operation is not ("pause" or "resume" or "limits" or "disconnect" or "personal" or "resolve") ||
                command.Operation is "disconnect" or "personal" && !command.Approved ||
                !await store.ChangeCloudAsync(owner, command, null, null, ct))
            {
                return new(false, "Review the settings and try again.");
            }

            if (command.Operation == "disconnect" && command.Id != null)
            {
                Cancel(command.Id);
            }

            return new(true, "Saved.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return new(false, "Unable to complete this change. Check access, saved connections and spending limits."); }
    }

    private void Cancel(string id)
    {
        try
        {
            if (_busy.TryGetValue(id, out var source))
            {
                source.Cancel();
            }
        }
        catch (ObjectDisposedException) { }
    }

    public async Task<JsonElement?> RequestAsync(string owner, string id, string task, string fingerprint, string instruction, object input,
        object schema, Func<Task<bool>> admit, Func<JsonElement, bool> validate, string? batch, long? revision, CancellationToken ct, CompanionPermit? permit = null)
    {
        var credential = store.CloudKey(owner, id);
        if (!Priced || credential == null || task != "Sample" && credential.VerifiedUntil <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            return null;
        }

        var tariff = HostedTariff.Get(credential.Provider);
        var max = task is "Sample" or "mood" ? 128 : 512;
        var attempt = AiFeatureFingerprint.Compute(owner, id, task, fingerprint);
        HostedAiClient.Prepared request;
        try { request = HostedAiClient.Prepare(tariff, instruction, input, schema, max); }
        catch (InvalidOperationException) { return null; }
        var full = store.FullContext(owner);
        var hold = new CloudHold(attempt, task, tariff.Model, HostedTariff.Revision, full ? tariff.Context + max : request.Tokens,
            full ? tariff.Ceiling(max) : request.Micros, batch, full, permit);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        if (!_busy.TryAdd(id, timeout))
        {
            return null;
        }

        var held = false;
        var sent = false;
        try
        {
            held = await store.HoldAsync(credential, hold, revision, timeout.Token);
            if (!held)
            {
                return null;
            }

            var prefix = Prefix(owner, id, credential.Provider);
            var protectedText = secrets.Decrypt(credential.Encrypted);
            if (!protectedText.StartsWith(prefix, StringComparison.Ordinal) || !await admit() ||
                store.CloudKey(owner, id) != credential || !Priced || permit != null && !store.Permitted(permit, credential))
            {
                return null;
            }

            timeout.Token.ThrowIfCancellationRequested();
            sent = true;
            var result = await client.GenerateAsync(request, protectedText[prefix.Length..], timeout.Token);
            if (result.Input + result.Output > hold.Tokens || tariff.Price(result.Input, result.Output) > hold.Micros)
            {
                await store.RecordOverrunAsync(attempt, result.Input + result.Output, tariff.Price(result.Input, result.Output));
                return null;
            }
            var valid = false;
            try { valid = result.Value is { } value && validate(value); }
            catch (Exception) { valid = false; }
            var current = store.CloudKey(owner, id) == credential && !timeout.IsCancellationRequested;
            if (permit != null)
            {
                current &= store.Permitted(permit, credential);
            }
            else if (owner != AiRoutingRepository.Shared && task != "Sample")
            {
                var choice = store.PersonalChoice(owner);
                current &= choice.Id == id && choice.Generation == revision;
            }
            var accepted = valid && current;
            var summary = accepted && owner != AiRoutingRepository.Shared && task == "TasteSummary"
                ? secrets.Encrypt(result.Value!.Value.GetProperty("summary").GetString()!) : null;
            if (!await store.SettleAsync(attempt, result.Input + result.Output, tariff.Price(result.Input, result.Output),
                accepted ? "Completed" : "Discarded", summary) || !accepted)
            {
                return null;
            }

            if (task == "Sample" && !await store.VerifyCloudAsync(credential, ct))
            {
                return null;
            }

            return result.Value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
        finally
        {
            _busy.TryRemove(id, out _);
            if (held && !sent)
            {
                await store.ReleaseUnsentAsync(attempt);
            }
        }
    }

    public string? ReadTaste(string owner, string id, string fingerprint)
    {
        var result = store.PersonalResult(owner, AiFeatureFingerprint.Compute(owner, id, "TasteSummary", fingerprint));
        return result == null ? null : secrets.Decrypt(result);
    }
}
