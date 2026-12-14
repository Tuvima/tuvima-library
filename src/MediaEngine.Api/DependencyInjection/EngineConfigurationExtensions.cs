using MediaEngine.Application.Backups;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Configuration;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Schema.Upgrades;
using MediaEngine.Storage.Secrets;
using Serilog;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>What <see cref="EngineConfigurationExtensions.AddEngineConfiguration"/> works out that later start-up steps need.</summary>
public sealed record EngineConfiguration(string DatabasePath, ConfigurationDirectoryLoader Loader);

/// <summary>
/// The Engine's first start-up steps: find the data store, put a pending restore in place, register the data store connection,
/// lock key files, and load and check the configuration folder. The order here is the order <c>Program.cs</c> always had.
/// </summary>
public static class EngineConfigurationExtensions
{
    public static EngineConfiguration AddEngineConfiguration(
        this IServiceCollection services,
        string configDirectory,
        string backupDirectory,
        bool watchConfiguration)
    {
        DapperConfiguration.Configure();
        string dbPath = TuvimaDataPathResolver.ResolveDatabasePath(
            configDirectory,
            Environment.GetEnvironmentVariable("TUVIMA_DB_PATH"),
            Environment.GetEnvironmentVariable("TUVIMA_LIBRARY_ROOT"));
        {
            var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(dbPath));
            if (!string.IsNullOrEmpty(databaseDirectory))
            {
                Directory.CreateDirectory(databaseDirectory);
            }
        }

        DatabaseBackupService.ApplyPendingRestore(configDirectory, dbPath, backupDirectory);

        services.AddSingleton<IDatabaseConnection>(services =>
        {
            var database = new DatabaseConnection(dbPath, new DataStoreStartupOptions { BackupDirectory = backupDirectory })
            {
                Signals = services.GetRequiredService<WorkSignal>(),
            };
            database.InitializeSchema();
            database.RunStartupChecks();
            foreach (var note in database.StartupNotes)
            {
                Log.Information("Data store upgrade: {Detail}", note);
            }

            return database;
        });

        // One secrets store for provider and plugin keys, kept in the config folder so it survives a data store wipe.
        var configSecrets = new ConfigFolderSecretsStore(configDirectory);
        services.AddSingleton<IConfigSecretsStore>(configSecrets);
        {
            // Key files written by an earlier version are plain text. Lock them once; each original is removed only after the
            // locked copy reads back correctly, and a file that cannot be converted stays as it was and is retried next start.
            var conversion = configSecrets.ConvertPlainFiles();
            if (conversion.Converted.Count > 0)
            {
                Log.Information("Locked {Count} key file(s) with the Library's root key: {Owners}", conversion.Converted.Count, string.Join(", ", conversion.Converted));
            }

            foreach (var owner in conversion.Failed)
            {
                Log.Warning("The key file for {Owner} could not be locked yet; it was left as it was and will be retried at the next start", owner);
            }
        }

        ConfigurationDirectoryLoader configLoader;
        try
        {
            // A provider file that ships with the Library and has gone missing or cannot be read is put back before anything reads it.
            MediaEngine.Api.Services.Plugins.Sources.ShippedProviderFiles.Repair(configDirectory, Log.Logger);
            configLoader = new ConfigurationDirectoryLoader(configDirectory, configSecrets);
            // Library kinds refer to providers and naming templates in other files; a typo in a user-edited kinds file stops start-up here
            // with the entry named, like any other invalid configuration file.
            configLoader.CheckLibraryKindReferences();
            // A protected real-media run (Debug harness) leaves the configuration folder as it is.
            if (watchConfiguration)
            {
                configLoader.StartWatching();
            }
            configLoader.ConfigurationChanged += (_, change) =>
            {
                if (change.Applied)
                {
                    Log.Information("Configuration reloaded: {ConfigFile}", change.RelativePath);
                }
                else
                {
                    Log.Warning(
                        change.Error,
                        "Configuration reload rejected for {ConfigFile}; keeping last-known-good values.",
                        change.RelativePath);
                }
            };
        }
        catch (ConfigValidationException ex)
        {
            Log.Fatal(
                ex,
                "Invalid Library configuration: {ConfigFile} failed {SchemaName}",
                ex.FilePath,
                ex.SchemaName);
            throw;
        }

        foreach (var warning in LegacyAccessSettingsCheck.Find(configDirectory))
        {
            Log.Warning("Access settings: {Detail}", warning);
        }

        services.AddSingleton<IConfigurationLoader>(configLoader);

        return new EngineConfiguration(dbPath, configLoader);
    }
}
