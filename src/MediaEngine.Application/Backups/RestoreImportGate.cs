using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Backups;

/// <summary>
/// The one <see cref="IRestoreImportGate"/> the Engine runs with. It starts closed and <see cref="PendingRestoreImportService"/> opens it when
/// the start-up import step ends, so the scan that begins with the Engine waits for a pending restore to finish and never runs ahead of it.
/// Opening is permanent and safe to repeat.
/// </summary>
public sealed class RestoreImportGate : IRestoreImportGate
{
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc/>
    public bool IsOpen => _opened.Task.IsCompleted;

    /// <inheritdoc/>
    public Task WaitUntilOpenAsync(CancellationToken ct = default) => _opened.Task.WaitAsync(ct);

    /// <summary>Lets everything that waits for the import carry on. Called once the import step has ended; calling it again does nothing.</summary>
    public void Open() => _opened.TrySetResult();
}
