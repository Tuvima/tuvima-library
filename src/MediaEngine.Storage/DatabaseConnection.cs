using System.Runtime.CompilerServices;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Schema;
using MediaEngine.Storage.Schema.Upgrades;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

/// <summary>
/// Facade for the SQLite database lifecycle.
/// Owns the shared startup connection and delegates focused lifecycle work to
/// connection, upgrade-step runner, reference-data top-up, integrity, and maintenance collaborators.
/// </summary>
public sealed class DatabaseConnection : IDatabaseConnection
{
    private readonly string _databasePath;
    private readonly DataStoreStartupOptions _startupOptions;
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ReferenceDataTopUp _referenceDataTopUp;
    private readonly DatabaseIntegrityChecker _integrityChecker;
    private readonly SqliteMaintenanceService _maintenanceService;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private WriteLockHolder? _writeLockHolder;
    private readonly List<string> _startupNotes = [];
    private readonly IReadOnlyList<DataStoreUpgradeStep>? _upgradeSteps;
    private readonly Func<string, long>? _freeSpaceLookup;
    private SqliteConnection? _connection;

    /// <summary>Where each write's wait and hold are recorded (health pass D18). Tests give their own.</summary>
    internal WriteQueueMeasurements WriteQueue { get; init; } = WriteQueueMeasurements.Shared;

    /// <summary>
    /// Where work that a write added is announced once the write is committed (see <see cref="PostCommitWakes"/>). Left empty, writes announce nothing and workers rely on their safety timers.
    /// </summary>
    public WorkSignal? Signals { get; init; }

    /// <param name="databasePath">
    /// Absolute or relative path to the <c>.db</c> file.
    /// Typically sourced from <c>config/core.json</c>.
    /// </param>
    public DatabaseConnection(string databasePath)
        : this(databasePath, new DataStoreStartupOptions())
    {
    }

    /// <param name="databasePath">Absolute or relative path to the <c>.db</c> file.</param>
    /// <param name="options">Host settings such as the backups folder named in upgrade messages.</param>
    public DatabaseConnection(string databasePath, DataStoreStartupOptions options)
        : this(
            databasePath,
            options,
            new SqliteConnectionFactory(databasePath),
            new ReferenceDataTopUp(),
            new DatabaseIntegrityChecker(),
            new SqliteMaintenanceService())
    {
    }

    internal DatabaseConnection(
        string databasePath,
        DataStoreStartupOptions options,
        SqliteConnectionFactory connectionFactory,
        ReferenceDataTopUp referenceDataTopUp,
        DatabaseIntegrityChecker integrityChecker,
        SqliteMaintenanceService maintenanceService,
        IReadOnlyList<DataStoreUpgradeStep>? upgradeSteps = null,
        Func<string, long>? freeSpaceLookup = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(options);
        DapperConfiguration.Configure();
        _databasePath = databasePath;
        _startupOptions = options;
        _connectionFactory = connectionFactory;
        _referenceDataTopUp = referenceDataTopUp;
        _integrityChecker = integrityChecker;
        _maintenanceService = maintenanceService;
        _upgradeSteps = upgradeSteps;
        _freeSpaceLookup = freeSpaceLookup;
    }

    /// <summary>
    /// Lines describing the data store upgrade steps the last <see cref="InitializeSchema"/> applied (and where the
    /// safety copy is, when there is one), for the host to log. Empty when nothing was applied.
    /// </summary>
    public IReadOnlyList<string> StartupNotes => _startupNotes;

    /// <inheritdoc/>
    public SqliteConnection Open()
    {
        if (_connection is not null)
        {
            return _connection;
        }

        _connection = _connectionFactory.OpenSharedConnection();
        return _connection;
    }

    /// <inheritdoc/>
    public SqliteConnection CreateConnection()
        => _connectionFactory.CreateOperationConnection();

    /// <inheritdoc/>
    /// <exception cref="DataStoreUpgradeException">
    /// Thrown when an upgrade step fails, or the data store is newer than this Engine or no longer matches the recorded steps.
    /// </exception>
    public void InitializeSchema()
    {
        // Test processes opt in (see SchemaTemplate): a brand-new default data store starts as a copy of one
        // already-upgraded file, then goes through the normal checks below, which find nothing left to apply.
        if (_upgradeSteps is null
            && string.IsNullOrWhiteSpace(_startupOptions.BackupDirectory)
            && SchemaTemplate.Enabled
            && IsBrandNewStore())
        {
            // A test often calls Open() first, which leaves an empty file behind; release it so the copy replaces it.
            _connection?.Dispose();
            _connection = null;
            _connectionFactory.ClearPool();
            SchemaTemplate.DeleteEmptyStoreFiles(_databasePath);
            SchemaTemplate.TryCopyTo(_databasePath);
        }

        InitializeSchemaCore();
    }

    // Brand new means no file yet, or a file that was only opened (no tables), so nothing is lost by replacing it.
    private bool IsBrandNewStore()
    {
        if (!File.Exists(_databasePath))
        {
            return true;
        }

        return _connection is not null && !StorageStructure.HasUserTables(_connection);
    }

    internal void InitializeSchemaCore()
    {
        // The epoch guard may need to move an incompatible pre-beta database.
        // Release the shared connection first so Windows does not keep the file locked.
        _connection?.Dispose();
        _connection = null;
        _startupNotes.Clear();
        StorageEpochGuard.EnsureCurrentOrReset(_databasePath);
        var conn = Open();
        _integrityChecker.EnsureWritable(conn, _databasePath);
        if (StorageStructure.HasUserTables(conn))
        {
            // Before any step runs, so a damaged file is reported as damaged rather than as a failed step.
            _integrityChecker.EnsureIntact(conn, _databasePath);
        }

        var hasBackupFolder = !string.IsNullOrWhiteSpace(_startupOptions.BackupDirectory);
        var safetyCopy = hasBackupFolder
            ? new DataStoreSafetyCopy(_databasePath, _startupOptions.BackupDirectory!, freeSpaceLookup: _freeSpaceLookup)
            : null;
        var upgradeOptions = new DataStoreUpgradeOptions
        {
            BackupLocationHint = hasBackupFolder
                ? $"the backups folder '{Path.GetFullPath(_startupOptions.BackupDirectory!)}' "
                  + $"or the safety copies the Engine makes before an upgrade in '{DataStoreSafetyCopy.FolderFor(_startupOptions.BackupDirectory!)}'"
                : "your backups folder",
            BeforeFirstPendingStep = safetyCopy?.AsHook(conn),
        };

        var result = new DataStoreUpgradeRunner().Run(conn, _upgradeSteps ?? DataStoreUpgradeCatalog.ForProduct(), upgradeOptions);
        _startupNotes.AddRange(result.DescribeForLog());
        if (safetyCopy is not null)
        {
            _startupNotes.AddRange(safetyCopy.Warnings);
        }
        else if (result.FromNumber > 0 && result.Applied.Count > 0)
        {
            _startupNotes.Add("No backup folder configured, so no safety copy was made.");
        }
    }

    /// <inheritdoc/>
    public void RunStartupChecks()
    {
        var conn = Open();
        _integrityChecker.EnsureWritable(conn, _databasePath);
        _referenceDataTopUp.Run(conn);
        _integrityChecker.Optimize(conn);
    }

    /// <summary>
    /// Executes a VACUUM to reclaim unused pages.
    /// Spec: "SHOULD perform a VACUUM during low-activity maintenance windows."
    /// Call when <c>MaintenanceSettings.VacuumOnStartup</c> is <c>true</c>.
    /// </summary>
    public void Vacuum()
        => _maintenanceService.Vacuum(Open());

    /// <inheritdoc/>
    public async Task AcquireWriteLockAsync(
        CancellationToken ct = default,
        [CallerFilePath] string holderFile = "",
        [CallerMemberName] string holderMember = "")
    {
        var queuedAt = WriteQueue.Clock.GetTimestamp();
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        var acquiredAt = WriteQueue.Clock.GetTimestamp();
        Volatile.Write(
            ref _writeLockHolder,
            new WriteLockHolder(
                $"{SourceFileName(holderFile)}.{holderMember}",
                DateTimeOffset.UtcNow,
                acquiredAt,
                WriteQueue.Clock.GetElapsedTime(queuedAt, acquiredAt)));
    }

    // The caller's path was captured where the Engine was built, so either separator can appear in it.
    private static string SourceFileName(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    /// <inheritdoc/>
    public void ReleaseWriteLock()
    {
        var holder = Volatile.Read(ref _writeLockHolder);
        var hold = holder is null ? TimeSpan.Zero : WriteQueue.Clock.GetElapsedTime(holder.AcquiredAt);
        Volatile.Write(ref _writeLockHolder, null);
        _writeLock.Release();

        // Measurement only, and after the turn is handed on, so it never lengthens the hold.
        if (holder is not null)
        {
            WriteQueue.Record(holder.Name, holder.Wait, hold);
        }
    }

    /// <inheritdoc/>
    public string? DescribeWriteLockHolder()
    {
        var holder = Volatile.Read(ref _writeLockHolder);
        return holder is null
            ? null
            : $"{holder.Name}, held for {(DateTimeOffset.UtcNow - holder.Since).TotalSeconds:0} s";
    }

    internal static void ExecuteStartupTransaction(SqliteConnection conn, Action<SqliteTransaction> body)
    {
        using var transaction = conn.BeginTransaction();
        body(transaction);
        transaction.Commit();
    }

    /// <inheritdoc/>
    public Task<T> ExecuteReadAsync<T>(
        Func<SqliteConnection, SqliteTransaction, CancellationToken, T> body,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        ct.ThrowIfCancellationRequested();
        using var conn = CreateConnection();
        using var transaction = conn.BeginTransaction();
        var result = body(conn, transaction, ct);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return Task.FromResult(result);
    }

    /// <inheritdoc/>
    public async Task<T> ExecuteWriteAsync<T>(
        Func<SqliteConnection, SqliteTransaction, CancellationToken, T> body,
        CancellationToken ct = default,
        [CallerFilePath] string holderFile = "",
        [CallerMemberName] string holderMember = "")
    {
        ArgumentNullException.ThrowIfNull(body);
        await AcquireWriteLockAsync(ct, holderFile, holderMember).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var conn = CreateConnection();
            using var tx = conn.BeginTransaction();
            PostCommitWakes.Discard();
            var result = body(conn, tx, ct);
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            PostCommitWakes.Publish(Signals);
            return result;
        }
        finally
        {
            PostCommitWakes.Discard();
            ReleaseWriteLock();
        }
    }

    /// <inheritdoc/>
    public Task ExecuteWriteAsync(
        Action<SqliteConnection, SqliteTransaction, CancellationToken> body,
        CancellationToken ct = default,
        [CallerFilePath] string holderFile = "",
        [CallerMemberName] string holderMember = "")
    {
        ArgumentNullException.ThrowIfNull(body);
        return ExecuteWriteAsync<object?>(
            (conn, tx, token) =>
            {
                body(conn, tx, token);
                return null;
            },
            ct,
            holderFile,
            holderMember);
    }

    /// <summary>
    /// Closes the idle pooled connections to one data file so it can be replaced or moved
    /// before the Engine opens it. Only that file's pool is cleared: clearing every pool in the
    /// process can dispose a connection another thread is opening at that moment.
    /// </summary>
    public static void ReleasePooledConnections(string databasePath) =>
        SqliteConnectionFactory.ClearPool(databasePath);

    /// <inheritdoc/>
    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
        // Release pooled handles so the data file can be moved or deleted after shutdown.
        _connectionFactory.ClearPool();
        _writeLock.Dispose();
    }

    private sealed record WriteLockHolder(string Name, DateTimeOffset Since, long AcquiredAt, TimeSpan Wait);
}
