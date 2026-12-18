using MediaEngine.AI.Connections;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Application.LocalAi;

public sealed class AiRoutingService(AiRoutingRepository store, ISecretStore secrets, LmStudioClient client,
    IAiFeatureSwitches switches, IConfigurationLoader config)
{
    private readonly SemaphoreSlim _probe = new(1, 1);

    private Dictionary<string, string> Libraries() => config.LoadLibraries().Libraries
        .Where(l => !l.IsVault && l.Kind == MediaEngine.Domain.Configuration.LibraryKinds.Catalogued)
        .ToDictionary(l => l.Id, l => l.Name);

    public async Task<AiRoutingSummary> ReadAsync(CancellationToken ct) =>
        (await store.SummaryAsync(switches.InsightsEnabled, ct)) with { Libraries = Libraries() };

    public async Task<AiRoutingResult> ApplyAsync(AiRoutingChange change, CancellationToken ct)
    {
        if (change.IncludeExisting && change.Operation is not ("features" or "task"))
        {
            return new(false, "Invalid batch request.");
        }

        if (store.Current().Revision != change.Revision)
        {
            return new(false, "Settings changed. Refresh and review your selection.");
        }

        try
        {
            string? encrypted = null;
            if (change.Operation is "check" or "connect")
            {
                if (change.Origin is not { Length: > 0 and <= 512 } || change.Name is not { Length: > 0 and <= 80 }
                    || string.IsNullOrWhiteSpace(change.Name) || change.Name.Any(char.IsControl))
                {
                    return new(false, "Enter a service name and server address.");
                }

                if (!await _probe.WaitAsync(0, ct))
                {
                    return new(false, "Another check is running.");
                }

                try
                {
                    if (change.Operation == "check")
                    {
                        var models = await client.ModelsAsync(change.Origin, change.Key, ct, change.Direct);
                        return models.Length == 0 ? new(false, "Load a model on your server first.")
                            : new(true, "Choose a loaded model to test.", models);
                    }
                    if (!change.Approved || string.IsNullOrWhiteSpace(change.Model))
                    {
                        return new(false, "Confirm the sample and choose a loaded model.");
                    }

                    await client.TagsAsync(change.Origin, change.Key, change.Model,
                        "Two explorers race to escape a crumbling space station.", "books", ["tense", "adventurous"], ct, change.Direct);
                    if (!string.IsNullOrEmpty(change.Key))
                    {
                        encrypted = secrets.Encrypt(change.Key);
                        if (string.IsNullOrEmpty(encrypted))
                        {
                            return new(false, "Unable to protect the token.");
                        }
                    }
                }
                finally { _probe.Release(); }
            }
            else if (change.Operation is not ("task" or "features" or "default" or "remove"))
            {
                return new(false, "Invalid change.");
            }

            if (change.Library != null && !Libraries().ContainsKey(change.Library))
            {
                return new(false, "Choose a catalogued library.");
            }

            return await store.SaveAsync(change, encrypted, ct)
                ? new(true, "Saved.")
                : new(false, "Check the connection, approval and current settings before saving.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ArgumentException) { return new(false, "Use authenticated HTTPS on a private network or keyless HTTP on loopback."); }
        catch (Exception)
        {
            // Provider exceptions may contain credentials, addresses or generated content.
            return new(false, "Could not save or verify this service. Check its name, address, access and loaded model.");
        }
    }
}
