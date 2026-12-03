namespace MediaEngine.Domain.Contracts;

/// <summary>
/// The explicit "the restore is imported" gate (backup and restore spec D24). A restored backup is imported into the fresh data store before the
/// first scan identifies anything, so the title-by-title matching of kept state and fixes never races a file being identified. Whatever starts
/// a scan awaits <see cref="WaitUntilOpenAsync"/> first. The gate opens when the start-up import step ends, however it ends (imported, failed
/// or nothing waiting), so a Library that was never restored is held back for no time at all.
/// </summary>
public interface IRestoreImportGate
{
    /// <summary>True once the start-up import step has ended.</summary>
    bool IsOpen { get; }

    /// <summary>Completes when the start-up import step has ended; completes at once when it already has.</summary>
    Task WaitUntilOpenAsync(CancellationToken ct = default);
}
