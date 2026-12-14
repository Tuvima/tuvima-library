#if DEBUG
using System.Text.Json;
using Dapper;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Backup;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

/// <summary>Runs under the Engine process lease, before any hosted worker or watcher has opened the store.</summary>
public static class LocalLibraryReset
{
    public static void Prepare(string config, bool fresh)
    {
        if (!File.Exists(Path.Combine(config, "core.json")) ||
            File.Exists(Path.Combine(config, "real-media-harness.json")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TUVIMA_DB_PATH")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TUVIMA_LIBRARY_ROOT")))
        {
            throw new InvalidOperationException("Reset requires a normal local library without path overrides.");
        }

        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(config, "core.json")));
        if (!settings.RootElement.TryGetProperty("library_root", out var root) || string.IsNullOrWhiteSpace(root.GetString()))
        {
            throw new InvalidOperationException("Configure a library root before resetting.");
        }

        var path = Path.GetFullPath(TuvimaDataPathResolver.ResolveDatabasePath(config, null, null));
        var directory = Directory.GetParent(path)!;
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidOperationException("No existing local Library database was found. Use a normal launch.");
        }

        for (var parent = directory; parent is not null; parent = parent.Parent)
        {
            if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException("Reset cannot operate through a linked database folder.");
            }
        }

        var backup = Path.Combine(directory.Parent!.FullName, $"database-before-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            ForeignKeys = true,
        }.ToString()))
        {
            db.Open();
            if (db.ExecuteScalar<int>("SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('works','accounts','media_assets','profiles')") != 4)
            {
                throw new InvalidOperationException("Unrecognized database. Nothing was reset.");
            }

            if (!fresh)
            {
                var json = TuvimaDataPaths.ExpandConfigTokens(File.ReadAllText(Path.Combine(config, "libraries.json")));
                var libraries = JsonSerializer.Deserialize<LibrariesConfiguration>(json)!.Libraries;
                var sources = libraries.SelectMany(library => library.ScannableSources).ToList();
                if (sources.Count == 0 || sources.Any(source => !Directory.Exists(source.Path)))
                {
                    throw new InvalidOperationException("Re-ingestion requires all configured scan folders to be available.");
                }

                Directory.CreateDirectory(backup);
                using var copy = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(backup, "library.db"),
                    Pooling = false,
                }.ToString());
                copy.Open();
                db.BackupDatabase(copy);
                Console.WriteLine($"Database backup: {backup}");
                ClearCatalogue(db);
                return;
            }
        }

        // Move the whole SQLite family together, including any WAL. Never move unrelated files or folders.
        if (directory.EnumerateFileSystemInfos().Any(file => file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || file is not FileInfo || file.Name is not ("library.db" or "library.db-wal" or "library.db-shm" or "library.db-journal")))
        {
            throw new InvalidOperationException("Unexpected files in the database directory. Nothing was moved.");
        }

        Directory.Move(directory.FullName, backup);
        Console.WriteLine($"Previous database: {backup}");
    }

    internal static void ClearCatalogue(SqliteConnection db) =>
        DatabaseConnection.ExecuteStartupTransaction(db, transaction => ClearCatalogue(db, transaction));

    private static void ClearCatalogue(SqliteConnection db, SqliteTransaction transaction)
    {
        // Keep foreign keys active. Cascades clear dependent credits, bookmarks and track rows.
        // Only catalogue state is disposable. Unknown tables, authentication, settings and View are left alone.
        // Use the same list of rebuildable records as backup/restore. View and its documents,
        // the TV guide and the private gallery have separate scanners and are not reset here.
        // entity_artwork_links restricts deletion of any image that is still referenced.
        foreach (var rule in BackupTableClassification.OfKind(BackupDataKind.Catalogue)
            .OrderBy(rule => rule.Table == "artwork_assets"))
        {
            var table = rule.Table;
            if (table.StartsWith("local_", StringComparison.Ordinal) || table.StartsWith("vault_", StringComparison.Ordinal)
                || table is "view_shared_assets" or "doc_item_field_sources" or "personal_activity_artwork" or "live_tv_guide_entries")
            {
                continue;
            }

            db.Execute($"DELETE FROM [{table}]", transaction: transaction);
        }

        db.Execute("""
            DELETE FROM media_operations;
            DELETE FROM collections;
            DELETE FROM ingestion_log;
            DELETE FROM folder_first_checks;
            DELETE FROM search_index;
            """, transaction: transaction);
    }
}
#endif
