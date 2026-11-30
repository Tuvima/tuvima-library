using MediaEngine.Storage.Schema.Upgrades;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// The four tables nothing used (alignment_jobs, audio_fingerprints, pending_person_signals, resolver_cache) are dropped by step
/// "drop_unused_tables": an upgraded data store loses them (and their own indexes) while its other rows stay, and a fresh one never has them.
/// </summary>
public sealed class DropUnusedTablesUpgradeTests : IDisposable
{
    private const string StepName = "drop_unused_tables";

    private static readonly string[] DroppedTables = ["alignment_jobs", "audio_fingerprints", "pending_person_signals", "resolver_cache"];

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_drop_unused_{Guid.NewGuid():N}.db");
    private readonly SqliteConnection _connection;
    private readonly DataStoreUpgradeRunner _runner = new();

    public DropUnusedTablesUpgradeTests()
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
    public void UpgradedDataStore_LosesTheFourUnusedTables_AndTheirIndexes_AndKeepsEveryOtherRow()
    {
        var all = DataStoreUpgradeCatalog.ForProduct();
        var step = all.Single(candidate => candidate.Name == StepName);
        _runner.Run(_connection, all.Where(candidate => candidate.Number < step.Number).ToList(), Options());

        foreach (var table in DroppedTables)
        {
            Assert.Equal(1, TableCount(table));
        }

        Execute("INSERT INTO resolver_cache (cache_key, normalized_title, media_type, created_at, expires_at) VALUES ('k', 't', 'Books', '2026-11-01', '2026-11-08');");
        Execute("INSERT INTO qid_labels (qid, label, fetched_at, updated_at) VALUES ('Q1', 'Universe', '2026-11-01', '2026-11-01');");

        var result = _runner.Run(_connection, all, Options());

        Assert.Contains(result.Applied, applied => applied.Number == step.Number);
        foreach (var table in DroppedTables)
        {
            Assert.Equal(0, TableCount(table));
        }

        Assert.Empty(Query<string>("SELECT name FROM sqlite_master WHERE type = 'index' AND (tbl_name IN ('alignment_jobs', 'audio_fingerprints', 'pending_person_signals', 'resolver_cache'));"));
        Assert.Equal("Universe", Query<string>("SELECT label FROM qid_labels WHERE qid = 'Q1';").Single());
    }

    [Fact]
    public void FreshDataStore_NeverHasTheFourUnusedTables()
    {
        _runner.Run(_connection, DataStoreUpgradeCatalog.ForProduct(), Options());

        foreach (var table in DroppedTables)
        {
            Assert.Equal(0, TableCount(table));
        }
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
