using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Tests;

/// <summary>Hand-written spy for <see cref="IActivityRunRecorder"/>: keeps every call it was given and can be told to fail.</summary>
internal sealed class RecordingActivityRunRecorder : IActivityRunRecorder
{
    private readonly List<(Guid AssetId, Guid? LibraryId, string FilePath)> _removed = [];
    private int _quietCloses;

    public Exception? FailWith { get; set; }

    public IReadOnlyList<(Guid AssetId, Guid? LibraryId, string FilePath)> Removed
    {
        get
        {
            lock (_removed)
            {
                return [.. _removed];
            }
        }
    }

    public int QuietCloses => Volatile.Read(ref _quietCloses);

    public Task RecordAddedAsync(
        Guid workId, Guid? assetId, string mediaType, string title, string? groupTitle, Guid? groupWorkId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task RecordRemovedAsync(Guid assetId, Guid? libraryId, string filePath, CancellationToken ct = default)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        lock (_removed)
        {
            _removed.Add((assetId, libraryId, filePath));
        }

        return Task.CompletedTask;
    }

    public Task RecordTouchedAsync(
        string kind, Guid libraryId, Guid workId, string mediaType, string title, string? groupTitle, Guid? groupWorkId, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task<int> CloseQuietRunsAsync(TimeSpan quiet, CancellationToken ct = default)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Interlocked.Increment(ref _quietCloses);
        return Task.FromResult(0);
    }

    public Task<int> CloseLeftOpenRunsAsync(CancellationToken ct = default) => Task.FromResult(0);
}
