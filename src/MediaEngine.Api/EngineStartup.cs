using MediaEngine.Api.Security;
using MediaEngine.Application.Backups;
using MediaEngine.Application.Vault;
using MediaEngine.Contracts.Startup;
using MediaEngine.Storage;
using MediaEngine.Storage.Schema.Upgrades;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Serilog;

namespace MediaEngine.Api;

/// <summary>
/// What the Engine does between building the app and serving requests, and how it ends when it cannot start. Moved out of
/// <c>Program.cs</c> without changing a step or an exit code: 74 when the data store cannot be written, 75 when its upgrade
/// stops, 98 when the addresses are taken and 77 when a configured path is not accessible.
/// </summary>
internal static class EngineStartup
{
    /// <summary>Returns false when the Engine must not go on (the exit code is set and the app is disposed).</summary>
    public static async Task<bool> PrepareAsync(WebApplication app)
    {
        try
        {
            await app.Services.GetRequiredService<DashboardServiceCredentialBootstrapper>()
                .EnsureAsync()
                .ConfigureAwait(false);
        }
        catch (DatabaseWriteAccessException exception)
        {
            Log.Error("{StartupFailure}", exception.Message);
            Environment.ExitCode = 74;
            await app.DisposeAsync().ConfigureAwait(false);
            return false;
        }
        catch (DataStoreUpgradeException exception)
        {
            // The message names the data store, the step and where to find a backup; the data store is left as it was.
            Log.Fatal("{StartupFailure}", exception.Message);
            Environment.ExitCode = 75;
            await app.DisposeAsync().ConfigureAwait(false);
            return false;
        }

        // A restored backup is imported into the fresh data store before anything is served; the previous data store was put aside as a pre-restore copy.
        // The import step opens the restore gate when it ends, however it ends; the ingestion engine waits on that gate before its first scan (backup and restore spec D24).
        app.Services.GetRequiredService<IPendingRestoreImportService>().ImportIfPending();

        var switches = app.Services.GetRequiredService<MediaEngine.AI.Infrastructure.IAiFeatureSwitches>();
        var routing = app.Services.GetRequiredService<AiRoutingRepository>();
        await routing.InitializeAsync(switches.InsightsEnabled).ConfigureAwait(false);
        await routing.InitializeTasksAsync(
            switches.Approved(MediaEngine.AI.Infrastructure.AiFeature.SeriesAlignment),
            switches.Approved(MediaEngine.AI.Infrastructure.AiFeature.TasteSummary),
            switches.InsightsEnabled).ConfigureAwait(false);

        // The file-name cleaning rules (config/filename_cleaning.json) are installed before the first scan reads a name.
        _ = app.Services.GetRequiredService<MediaEngine.Domain.Services.FilenameCleaningConfigurationProvider>().Current;

        // The Vault's folders are known before anything is served, scanned or logged.
        await app.Services.GetRequiredService<VaultLocationGuardRefreshService>().RefreshAsync().ConfigureAwait(false);

        return true;
    }

    public static void Run(WebApplication app)
    {
        var json = app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        app.Lifetime.ApplicationStarted.Register(() => DetailJsonWarmup.Schedule(
            json, app.Lifetime.ApplicationStopping, ex => Log.Warning(ex, "Could not prepare detail JSON")));

        try
        {
            app.Run();
        }
        catch (IOException ex) when (StartupFailureClassifier.IsAddressAlreadyInUse(ex))
        {
            Log.Error(ex, "Library Engine could not start because one of its configured addresses is already in use");
            Console.Error.WriteLine("Library Engine could not start because ports 61494/61495 are already in use. Stop the process using those ports, then start Library again.");
            Environment.ExitCode = 98;
        }
        catch (Exception exception) when (StartupFailureClassifier.FindPathAccessDenied(exception) is { } denied)
        {
            Log.Error("Library Engine could not start because a configured path is not accessible: {AccessFailure}", denied.Message);
            Environment.ExitCode = 77;
        }
    }
}
