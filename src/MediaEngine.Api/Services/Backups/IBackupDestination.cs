using MediaEngine.Application.Backups;
using MediaEngine.Application.TuvimaId;

namespace MediaEngine.Api.Services.Backups;

/// <summary>One backup file held at a destination.</summary>
public sealed record DestinationBackup(string Name, long SizeBytes, DateTimeOffset ModifiedAt);

/// <summary>The answer to "does this destination work?". <see cref="Message"/> is plain words with no secrets.</summary>
public sealed record DestinationTestResult(bool Success, string Message);

/// <summary>
/// A place a finished backup is copied to (Developer tools spec WP25, decision D-P). A destination can do exactly these things and
/// nothing else: test the connection, send a backup, list what it holds, fetch one for restore, delete old ones, and report free
/// space. Every destination receives the same plain backup file (backups are never encrypted).
/// </summary>
public interface IBackupDestination
{
    /// <summary>A stable id: <c>local</c>, or the destination's own id.</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>True when the copy goes somewhere other than this computer's backup folder, so it only receives a copy when switched on.</summary>
    bool LeavesMachine { get; }

    /// <summary>False until the person has filled in what it needs. A destination that is not set up is shown but never used.</summary>
    bool IsConfigured { get; }

    Task<DestinationTestResult> TestAsync(CancellationToken ct);

    /// <summary>Stores <paramref name="content"/> under <paramref name="name"/>. The name is a plain file name with no folders.</summary>
    Task SendAsync(string name, Stream content, long length, CancellationToken ct);

    Task<IReadOnlyList<DestinationBackup>> ListAsync(CancellationToken ct);

    Task<Stream> FetchAsync(string name, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct);
}

/// <summary>A destination could not do what it was asked. The message is plain words and is shown to the person.</summary>
public sealed class BackupDestinationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A destination that does not receive the plain backup file. It seals the backup first, keeps its own "keep the last N", and checks its own copy, so the
/// orchestrator hands it the plain archive and records what it kept (Tuvima Cloud backup, CB-WP2).
/// </summary>
internal interface ISealedBackupDestination : IBackupDestination
{
    /// <summary>How often the automatic backup sends here.</summary>
    TimeSpan Every { get; }

    /// <summary>After a failed attempt, how long the automatic backup waits before trying again.</summary>
    TimeSpan RetryAfter { get; }

    /// <summary>Seals <paramref name="plainArchive"/> and stores it, replacing the oldest when it already holds the most it keeps. Checks the stored copy.</summary>
    Task<SealedSendResult> SendSealedAsync(Stream plainArchive, CancellationToken ct);
}

/// <summary>
/// The "Tuvima Cloud" backup destination (spec tuvima-cloud-backup, CB-WP2): a thin adapter that gives the schedule the destination shape and turns the
/// cloud's plain-words failures into <see cref="BackupDestinationException"/>. The logic is <see cref="TuvimaCloudBackupService"/>.
/// </summary>
internal sealed class TuvimaCloudBackupDestination(TuvimaCloudBackupService cloud) : ISealedBackupDestination
{
    public const string DestinationId = TuvimaCloudBackupService.DestinationId;

    public string Id => DestinationId;

    public string Name => "Tuvima Cloud";

    public bool LeavesMachine => true;

    public bool IsConfigured => cloud.IsConfigured;

    public TimeSpan Every => cloud.Every;

    public TimeSpan RetryAfter => cloud.RetryAfter;

    public async Task<DestinationTestResult> TestAsync(CancellationToken ct)
    {
        var (success, message) = await cloud.TestAsync(ct).ConfigureAwait(false);
        return new DestinationTestResult(success, message);
    }

    public Task SendAsync(string name, Stream content, long length, CancellationToken ct) => SendSealedAsync(content, ct);

    public Task<SealedSendResult> SendSealedAsync(Stream plainArchive, CancellationToken ct) => Mapped(() => cloud.SendSealedAsync(plainArchive, ct));

    public async Task<IReadOnlyList<DestinationBackup>> ListAsync(CancellationToken ct) =>
        [.. (await Mapped(() => cloud.ListAsync(ct)).ConfigureAwait(false)).Select(item => new DestinationBackup(item.Name, item.SizeBytes, item.CreatedAt))];

    public Task<Stream> FetchAsync(string name, CancellationToken ct) => Mapped(() => cloud.FetchAsync(name, ct));

    public Task DeleteAsync(string name, CancellationToken ct) => Mapped(() => cloud.DeleteAsync(name, ct));

    private static async Task<T> Mapped<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (CloudBackupException ex)
        {
            throw new BackupDestinationException(ex.Message, ex);
        }
    }

    private static async Task Mapped(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (CloudBackupException ex)
        {
            throw new BackupDestinationException(ex.Message, ex);
        }
    }
}

/// <summary>
/// Gives the cloud backup the server's Tuvima ID private key to seal in with everything else (D5). It only reads: when no key has been made there is
/// nothing to carry, and a backup never makes one.
/// </summary>
internal sealed class TuvimaIdCloudBackupServerKeySource(ITuvimaIdServerKeys keys) : ICloudBackupServerKeySource
{
    public async Task<byte[]?> GetPrivateKeyAsync(CancellationToken ct)
    {
        using var key = await keys.LoadAsync(ct).ConfigureAwait(false);
        return key?.ExportPkcs8PrivateKey();
    }
}
