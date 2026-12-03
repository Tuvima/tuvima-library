namespace MediaEngine.Application.TuvimaId;

/// <summary>How often the background loop looks at what is due, and how long it waits after start-up. Nothing is sent by looking: work is only due while linked.</summary>
public sealed record TuvimaIdSyncOptions(TimeSpan InitialDelay, TimeSpan Tick)
{
    public static TuvimaIdSyncOptions Default { get; } = new(TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1));
}

/// <summary>What one pass of <see cref="ITuvimaIdSync.RunDueWorkAsync"/> did.</summary>
public sealed record TuvimaIdSyncRun(bool Linked, bool ChangesPolled, bool PlanProofFetched)
{
    public static TuvimaIdSyncRun NotLinked { get; } = new(false, false, false);
}

/// <summary>How the last contact with Tuvima ID went. Reading this sends nothing.</summary>
public sealed record TuvimaIdSyncHealth(bool Unreachable, int FailedAttempts, DateTimeOffset? LastContactAt);

/// <summary>
/// Keeps the server in step with Tuvima ID (spec tuvima-id-sign-in, ID-WP5; contract 5, 6 and 10): reads the changes feed and the plan proof when
/// they are due. While the server is unlinked, or the feature is not configured, it does nothing and sends nothing.
/// </summary>
public interface ITuvimaIdSync
{
    /// <summary>
    /// Asks for one look at the changes feed soon: call it after each Tuvima ID sign-in to this server. It returns at once; the look happens in the
    /// background loop, never sooner than a minute after the last one.
    /// </summary>
    void RequestChangesCheck();

    /// <summary>Does whatever is due now (the changes feed every 15 minutes, a sign-in's look, the plan proof daily or after <c>plan_changed</c>), and nothing at all when unlinked.</summary>
    Task<TuvimaIdSyncRun> RunDueWorkAsync(CancellationToken ct = default);

    TuvimaIdSyncHealth Health { get; }
}
