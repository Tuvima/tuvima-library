using MediaEngine.AI.Infrastructure;
using MediaEngine.Api;
using MediaEngine.Api.DependencyInjection;
#if DEBUG
using MediaEngine.Api.DevSupport;
#endif
using MediaEngine.Api.Endpoints;
using MediaEngine.Application.Backups;
using MediaEngine.Application.EngineLogs;
using MediaEngine.Application.Setup;
using MediaEngine.Application.Upkeep;
using MediaEngine.Contracts.Startup;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.DependencyInjection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Configuration;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Options;

#if DEBUG
if (args.Length is 2 or 3 && args[0] == "--repair-contributor-editions")
{
    await ContributorEditionRepair.RunAsync(args[1], args.Length == 3 && args[2] == "--apply");
    return;
}
if (args.Length is 2 or 3 && args[0] == "--repair-real-media")
{
    await RealMediaRepair.RunAsync(args[1], args.Length == 3 && args[2] == "--apply");
    return;
}
// Read-only audit intentionally works while the Engine owns its process lease.
if (args.Length >= 2 && args[0] == "--audit-real-media")
{
    await RealMediaAudit.RunAsync(args[1], args.Contains("--verify"));
    return;
}
// Repeatable ingestion baseline: isolated-run helpers. None of them starts the Engine, so none needs its process lease.
if (args.Length >= 1 && args[0] == "--run-baseline")
{
    Environment.ExitCode = await BaselineRun.RunAsync(args[1..]);
    return;
}
if (args.Length == 2 && args[0] == "--generate-baseline-samples")
{
    await BaselineSampleGenerator.RunAsync(args[1]);
    return;
}
if (args.Length == 3 && args[0] == "--prepare-baseline")
{
    await BaselinePrepare.RunAsync(args[1], args[2]);
    return;
}
if (args.Length >= 2 && args[0] == "--open-baseline-store")
{
    Environment.ExitCode = await BaselineOpenStore.RunAsync(args[1..], Directory.GetCurrentDirectory());
    return;
}
if (args.Length >= 2 && args[0] == "--wait-baseline")
{
    Environment.ExitCode = await BaselineWait.RunAsync(args[1], args[2..]);
    return;
}
if (args.Length == 3 && args[0] == "--export-baseline")
{
    await BaselineExport.RunAsync(args[1], args[2]);
    return;
}
if (args.Length >= 4 && args[0] == "--compare-baseline")
{
    Environment.ExitCode = await BaselineComparer.RunAsync(args[1], args[2], args[3], args[4..]);
    return;
}
#endif
using var processInstanceLease = ProcessInstanceLease.TryAcquire(ProcessInstanceLease.EngineLeaseName);
if (!processInstanceLease.IsAcquired)
{
    Console.WriteLine("Library Engine is already running; the duplicate launch will exit without replacing it.");
    Environment.ExitCode = 73;
    return;
}

#if DEBUG
if (args.Length == 2 && args[0] == "--resume-real-media-directory-timestamps")
{
    await RealMediaHarness.RecordDirectoryProbeRecoveryAsync(args[1]);
    return;
}
if (args.Length > 0 && args[0] == "--prepare-real-media")
{
    if (args.Length is < 4 or > 5)
    {
        throw new ArgumentException("Usage: --prepare-real-media <config-dir> <source-root> <report-dir> [profile-id]");
    }
    await RealMediaHarness.PrepareAsync(args[1], args[2], args[3], args.Length == 5 ? Guid.Parse(args[4]) : null);
    return;
}

const string sampleOption = "--launch-samples=";
var launchingSamples = args.Length == 1 && args[0].StartsWith(sampleOption, StringComparison.Ordinal);
var resetting = args.Length == 1 && args[0] is "--reingest-confirmed" or "--fresh-database-confirmed";
if (launchingSamples || resetting)
{
    if (Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") != "Development"
        || Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") != "Development")
    {
        throw new InvalidOperationException("Use the local development launcher.");
    }

    var launchConfig = Environment.GetEnvironmentVariable("TUVIMA_CONFIG_DIR")
        ?? throw new InvalidOperationException("The local launcher must set the configuration directory.");
    if (launchingSamples)
    {
        await LocalTestLibrary.PrepareAsync(launchConfig, args[0][sampleOption.Length..]);
    }
    else
    {
        MediaEngine.Storage.LocalLibraryReset.Prepare(launchConfig, fresh: args[0] == "--fresh-database-confirmed");
    }

    args = [];
}
#endif
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
ConfigurationManager config = builder.Configuration;
string configDirectory =
    Environment.GetEnvironmentVariable("TUVIMA_CONFIG_DIR")
    ?? config["MediaEngine:ConfigDirectory"]
    ?? "config";
string backupDirectory =
    Environment.GetEnvironmentVariable("TUVIMA_BACKUP_DIR")
    ?? Path.Combine(configDirectory, "backups");
string dataProtectionDirectory =
    Environment.GetEnvironmentVariable("TUVIMA_DATA_PROTECTION_DIR")
    ?? Path.Combine(configDirectory, ".keys");
string logDirectory = EngineLogLocation.FromEnvironment().Directory;
#if DEBUG
var realMediaRun = RealMediaHarness.Load(configDirectory);
bool protectedRealMediaRun = realMediaRun is not null;
if (realMediaRun is not null)
{
    RealMediaHarness.ValidateConfiguration(configDirectory, realMediaRun);
    foreach (var path in new[] { logDirectory, backupDirectory, dataProtectionDirectory })
    {
        RealMediaHarness.RequireSeparate(realMediaRun.SourceRoot, Path.GetFullPath(path));
    }
    builder.Services.AddSingleton(realMediaRun);
    builder.Services.AddSingleton<RealMediaProtectionService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<RealMediaProtectionService>());
}
#else
const bool protectedRealMediaRun = false;
if (File.Exists(Path.Combine(configDirectory, "real-media-harness.json")))
{
    throw new InvalidOperationException("A protected development corpus must be run with the Debug harness.");
}
#endif
Directory.CreateDirectory(dataProtectionDirectory);
Directory.CreateDirectory(logDirectory);

builder.Host.UseEngineLogging(logDirectory);
builder.Host.UseWindowsService(options => options.ServiceName = "Tuvima Library");
builder.Services.AddEngineHost(config, dataProtectionDirectory);

// -- Configuration and the data store ------------------------------------------
var engineConfiguration = builder.Services.AddEngineConfiguration(configDirectory, backupDirectory, watchConfiguration: !protectedRealMediaRun);
var configLoader = engineConfiguration.Loader;
string dbPath = engineConfiguration.DatabasePath;
builder.Services.AddEngineRateLimiting(configLoader.LoadCore().RateLimiting);

// -- Composition roots ---------------------------------------------------------
builder.Services.AddTuvimaStorage();
builder.Services.AddTuvimaApiSecurity(configDirectory);
builder.Services.AddTuvimaPlayback();
builder.Services.AddTuvimaNetworking();
builder.Services.AddMediaEngineIngestion(config, configLoader);
#if DEBUG
builder.Services.AddSingleton<DevHarnessResetService>();
builder.Services.AddSingleton<DevelopmentTestService>();
builder.Services.AddSingleton<ViewPhotoHarnessService>();
if (builder.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("TUVIMA_WORLD_DRAFT_SIMULATION") == "1")
{
    builder.Services.AddSingleton<MediaEngine.Application.Enrichment.WorldDrafts.IWorldDraftSimulation>(
        MediaEngine.Application.Enrichment.WorldDrafts.WorldDraftSimulation.Load(
            Path.Combine(configDirectory, "world-draft.simulated.json")));
}
// Ingestion baseline only (--run-baseline sets the variables): record every outside answer, or replay a recording.
if (builder.Environment.IsDevelopment() && ProviderAnswerStore.FromEnvironment(configDirectory) is { } providerAnswers)
{
    builder.Services.AddSingleton(providerAnswers);
    builder.Services.ConfigureHttpClientDefaults(client =>
        client.AddHttpMessageHandler(() => new ProviderAnswerHandler(providerAnswers)));
    Console.WriteLine($"Provider answers: {providerAnswers.Mode} ({providerAnswers.Folder})");
}
#endif
builder.Services.AddSingleton(sp => new DatabaseBackupService(
    sp.GetRequiredService<PersonalStateBackupRepository>(),
    configDirectory,
    backupDirectory,
    sp.GetRequiredService<IConfigSecretsStore>()));
builder.Services.AddSingleton<IPendingRestoreImportService>(sp => new PendingRestoreImportService(
    sp.GetRequiredService<BackupRestoreRepository>(),
    sp.GetRequiredService<IBackupPortableValueCodec>(),
    configDirectory,
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<PendingRestoreImportService>>(),
    sp.GetRequiredService<ICloudRestoredServerKey>(),
    sp.GetRequiredService<RestoreImportGate>()));
builder.Services.AddSingleton(sp => new SystemResourcesService(
    sp.GetRequiredService<ResourceMonitorService>(),
    sp.GetRequiredService<IOptions<IngestionOptions>>(),
    dbPath));
builder.Services.AddTuvimaDisplay();
builder.Services.AddTuvimaSmallExtras();
builder.Services.AddTuvimaLibraryMoves();
builder.Services.AddTuvimaIntelligence();
builder.Services.AddTuvimaProviders(configLoader);
builder.Services.AddTuvimaAi(configLoader);
builder.Services.AddTuvimaPlugins();
builder.Services.AddTuvimaImport();
builder.Services.AddTuvimaScheduledTasks();
builder.Services.AddPluginApplicationServices();
builder.Services.AddApplicationEvents();
builder.Services.AddApplicationWebhooks();
builder.Services.AddTuvimaApprovals();
builder.Services.AddTuvimaHostedServices();
builder.Services.AddTuvimaToolRequirements();
builder.Services.AddTuvimaNotifications();
builder.Services.AddTuvimaWatchTogether();
builder.Services.AddTuvimaId();
builder.Services.AddTuvimaBackupDestinations();
builder.Services.AddTuvimaLiveTv();
builder.Services.AddTuvimaMusicRadio();
builder.Services.AddTuvimaMobileVersions();

builder.Services.AddEngineHealthChecks();

WebApplication app = builder.Build();
if (!await EngineStartup.PrepareAsync(app))
{
    return;
}

#if DEBUG
if (launchingSamples)
{
    await LocalTestLibrary.CreateOwnerAsync(app.Services);
}
#endif
app.UseEnginePipeline(useRealMediaProtection: protectedRealMediaRun);
app.MapEngineEndpoints();
app.MapDevelopmentEngineEndpoints();
EngineStartup.Run(app);
