using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaEngine.Application.Backups;

/// <summary>
/// Slows the tries at a cloud backup's passphrase when restoring at setup (spec tuvima-cloud-backup D8). Opening a backup is done on this computer, so
/// this is not what keeps a stolen copy safe (the slow key derivation and the passphrase do that); it keeps a person or a script from hammering the
/// restore screen. After a wrong passphrase the next try has to wait: <c>restore_retry_base_seconds</c> after the first, doubling each time up to
/// <c>restore_retry_max_seconds</c>. The count is kept per client in <c>.restore-cloud-attempts.json</c> in the configuration folder (a name the backup
/// leaves out), so closing the page or restarting the Engine does not start it over; a right passphrase clears it. A try made too soon is refused
/// before anything is downloaded and does not count.
/// </summary>
public sealed class CloudRestoreAttemptThrottle(
    TuvimaCloudBackupConfigurationProvider configuration,
    Func<string?> configDirectory,
    TimeProvider clock)
{
    public const string FileName = ".restore-cloud-attempts.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly object _gate = new();
    private Dictionary<string, Attempt>? _clients;

    /// <summary>How long the client must still wait before trying again, or null when a try is allowed now.</summary>
    public TimeSpan? WaitFor(string client)
    {
        lock (_gate)
        {
            var clients = Load();
            if (!clients.TryGetValue(client, out var attempt))
            {
                return null;
            }

            var remaining = attempt.NotBefore - clock.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : null;
        }
    }

    /// <summary>Counts a wrong passphrase and returns how long the client must now wait.</summary>
    public TimeSpan RecordFailure(string client)
    {
        lock (_gate)
        {
            var clients = Load();
            var failures = clients.TryGetValue(client, out var attempt) ? attempt.Failures + 1 : 1;
            var limits = configuration.Current;
            var seconds = Math.Min((double)limits.RestoreRetryMaxSeconds, limits.RestoreRetryBaseSeconds * Math.Pow(2, Math.Min(failures - 1, 30)));
            var wait = TimeSpan.FromSeconds(seconds);
            clients[client] = new Attempt(failures, clock.GetUtcNow() + wait);
            Save(clients);
            return wait;
        }
    }

    /// <summary>A passphrase opened a backup: the client starts again from no wrong tries.</summary>
    public void Reset(string client)
    {
        lock (_gate)
        {
            var clients = Load();
            if (clients.Remove(client))
            {
                Save(clients);
            }
        }
    }

    private Dictionary<string, Attempt> Load()
    {
        if (_clients is not null)
        {
            return _clients;
        }

        _clients = new Dictionary<string, Attempt>(StringComparer.Ordinal);
        var path = PathOrNull();
        if (path is null || !File.Exists(path))
        {
            return _clients;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<Dictionary<string, Attempt>>(File.ReadAllText(path), Json);
            if (stored is not null)
            {
                _clients = new Dictionary<string, Attempt>(stored, StringComparer.Ordinal);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A count that cannot be read starts empty: the person is never locked out by a damaged file, and the next wrong passphrase writes a new one.
            System.Diagnostics.Trace.TraceWarning($"{FileName} could not be read ({ex.GetType().Name}); starting with no wrong tries counted.");
        }

        return _clients;
    }

    private void Save(Dictionary<string, Attempt> clients)
    {
        // Old clients whose wait is long over carry nothing worth keeping.
        var cutoff = clock.GetUtcNow() - TimeSpan.FromDays(1);
        foreach (var stale in clients.Where(pair => pair.Value.NotBefore < cutoff).Select(pair => pair.Key).ToList())
        {
            clients.Remove(stale);
        }

        var path = PathOrNull();
        if (path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(clients, Json));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The count in memory still slows this run; only a restart before the next wrong passphrase would forget it.
            System.Diagnostics.Trace.TraceWarning($"{FileName} could not be written ({ex.GetType().Name}); the wait is kept in memory only.");
        }
    }

    private string? PathOrNull() => configDirectory() is { Length: > 0 } directory ? Path.Combine(directory, FileName) : null;

    private sealed record Attempt(
        [property: JsonPropertyName("failures")] int Failures,
        [property: JsonPropertyName("not_before")] DateTimeOffset NotBefore);
}
