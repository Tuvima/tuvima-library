using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// Every account has a sign-in name (shown) and a normalised copy (compared), and no two accounts may share the normalised one.
/// There is no email column: email is no longer anyone's sign-in identity.
/// </summary>
public sealed class AccountSignInNameSchemaTests : IDisposable
{
    private readonly List<string> _paths = [];

    [Fact]
    public void ANewDataStoreRequiresASignInName_AndHasNoEmailColumn()
    {
        var path = NewPath();
        using (var database = new DatabaseConnection(path))
        {
            database.InitializeSchema();
            database.RunStartupChecks();
        }

        Assert.Equal(1, NotNull(path, "sign_in_name"));
        Assert.Equal(1, NotNull(path, "normalized_sign_in_name"));
        Assert.Equal(0, Scalar(path, "SELECT COUNT(*) FROM pragma_table_info('accounts') WHERE name IN ('email', 'normalized_email');"));
    }

    [Fact]
    public void TwoAccountsMayNotShareASignInName_WhateverTheCase()
    {
        var path = NewPath();
        using (var database = new DatabaseConnection(path))
        {
            database.InitializeSchema();
            database.RunStartupChecks();
        }

        TestTemp.ReleaseSqlitePool(path);
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var raw = new SqliteConnection($"Data Source={path};Pooling=False");
        raw.Open();
        InsertAccount(raw, "Owner", "OWNER", now);
        InsertAccount(raw, "Sam", "SAM", now);
        Assert.Throws<SqliteException>(() => InsertAccount(raw, "owner", "OWNER", now));
        Assert.Equal(2, Scalar(path, "SELECT COUNT(*) FROM accounts;"));
    }

    [Fact]
    public void AnAccountWithABlankSignInName_IsRefused()
    {
        var path = NewPath();
        using (var database = new DatabaseConnection(path))
        {
            database.InitializeSchema();
            database.RunStartupChecks();
        }

        TestTemp.ReleaseSqlitePool(path);
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var raw = new SqliteConnection($"Data Source={path};Pooling=False");
        raw.Open();
        Assert.Throws<SqliteException>(() => InsertAccount(raw, "  ", "  ", now));
        Assert.Equal(0, Scalar(path, "SELECT COUNT(*) FROM accounts;"));
    }

    private static void InsertAccount(SqliteConnection raw, string signInName, string normalizedSignInName, string now)
    {
        using var command = raw.CreateCommand();
        command.CommandText = "INSERT INTO profiles(id, display_name, avatar_color, role, created_at) VALUES(@profile, 'Person', '#000000', 'StandardUser', @now); " +
            "INSERT INTO accounts(id, sign_in_name, normalized_sign_in_name, created_at, updated_at, profile_id) VALUES(@id, @name, @normalized, @now, @now, @profile);";
        command.Parameters.AddWithValue("@profile", GuidSql.ToBlob(Guid.NewGuid()));
        command.Parameters.AddWithValue("@id", GuidSql.ToBlob(Guid.NewGuid()));
        command.Parameters.AddWithValue("@name", signInName);
        command.Parameters.AddWithValue("@normalized", normalizedSignInName);
        command.Parameters.AddWithValue("@now", now);
        command.ExecuteNonQuery();
    }

    private string NewPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tuvima-account-sign-in-name-{Guid.NewGuid():N}.db");
        _paths.Add(path);
        return path;
    }

    private static long NotNull(string path, string column) =>
        Scalar(path, $"SELECT \"notnull\" FROM pragma_table_info('accounts') WHERE name = '{column}';");

    private static long Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        foreach (var path in _paths)
        {
            TestTemp.ReleaseSqlitePool(path);
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                var file = path + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
        }
    }
}
