using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Schema.Upgrades;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// The deferred enrichment list (deferred_enrichment_queue) is dropped by step "drop_deferred_enrichment_queue": an upgraded data store
/// loses it (and its own indexes) while its other rows stay, a fresh one never has it, and the backup list no longer names it.
/// </summary>
public sealed class DropDeferredEnrichmentQueueUpgradeTests : IDisposable
{
    private const string StepName = "drop_deferred_enrichment_queue";
    private const string DroppedTable = "deferred_enrichment_queue";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_drop_deferred_{Guid.NewGuid():N}.db");
    private readonly SqliteConnection _connection;
    private readonly DataStoreUpgradeRunner _runner = new();

    public DropDeferredEnrichmentQueueUpgradeTests()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        _connection.Open();
        Execute("PRAGMA foreign_keys = ON;");
    }

    public void Dispose()
    {
        _connection.Dispose();
        TestTemp.DeleteDatabase(_dbPath);
    }

    [Fact]
    public void UpgradedDataStore_WithRowsInTheDeferredEnrichmentList_LosesIt_AndItsIndexes_AndKeepsEveryOtherRow()
    {
        var all = DataStoreUpgradeCatalog.ForProduct();
        var step = all.Single(candidate => candidate.Name == StepName);
        _runner.Run(_connection, all.Where(candidate => candidate.Number < step.Number).ToList(), Options());

        Assert.Equal(1, TableCount(DroppedTable));
        Assert.NotEmpty(Query<string>($"SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = '{DroppedTable}';"));

        Execute("INSERT INTO deferred_enrichment_queue (id, entity_id, media_type, created_at) VALUES (randomblob(16), randomblob(16), 'Books', '2026-11-01');");
        Execute("INSERT INTO qid_labels (qid, label, fetched_at, updated_at) VALUES ('Q1', 'Universe', '2026-11-01', '2026-11-01');");
        Assert.Equal(1, Scalar<long>($"SELECT COUNT(*) FROM {DroppedTable};"));

        var result = _runner.Run(_connection, all, Options());

        Assert.Contains(result.Applied, applied => applied.Number == step.Number);
        Assert.Equal(0, TableCount(DroppedTable));
        Assert.Empty(Query<string>($"SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = '{DroppedTable}';"));
        Assert.Equal("Universe", Query<string>("SELECT label FROM qid_labels WHERE qid = 'Q1';").Single());
    }

    [Fact]
    public void FreshDataStore_NeverHasTheDeferredEnrichmentList()
    {
        _runner.Run(_connection, DataStoreUpgradeCatalog.ForProduct(), Options());

        Assert.Equal(0, TableCount(DroppedTable));
    }

    [Fact]
    public void BackupList_NoLongerNamesTheDeferredEnrichmentList()
    {
        Assert.DoesNotContain(DroppedTable, BackupTableClassification.Rules.Keys);
    }

    private static DataStoreUpgradeOptions Options()
        => new() { Clock = TimeProvider.System, EngineVersion = "test" };

    private long TableCount(string table)
        => Scalar<long>($"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}';");

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private T Scalar<T>(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType(command.ExecuteScalar()!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    private List<T> Query<T>(string sql)
    {
        var rows = new List<T>();
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((T)reader.GetValue(0));
        }

        return rows;
    }
}
