using System.Threading.RateLimiting;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Api;
using MediaEngine.Api.DependencyInjection;
#if DEBUG
using MediaEngine.Api.DevSupport;
#endif
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Middleware;
using MediaEngine.Api.Realtime;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.HealthChecks;
using MediaEngine.Api.Services.Vault;
using MediaEngine.Application.Backups;
using MediaEngine.Application.EngineLogs;
using MediaEngine.Application.ProviderStatus;
using MediaEngine.Application.Security;
using MediaEngine.Application.Setup;
using MediaEngine.Application.Upkeep;
using MediaEngine.Application.Vault;
using MediaEngine.Contracts.Startup;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.DependencyInjection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Configuration;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Schema.Upgrades;
using MediaEngine.Storage.Secrets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Options;
using Serilog;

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
#endif

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
});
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
if (File.Exists(Path.Combine(configDirectory, "real-media-harness.json")))
{
    throw new InvalidOperationException("A protected development corpus must be run with the Debug harness.");
}
#endif
Directory.CreateDirectory(dataProtectionDirectory);
Directory.CreateDirectory(logDirectory);

// -- Serilog ------------------------------------------------------------------
builder.Host.UseSerilog((context, services, loggerConfig) => loggerConfig
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    // A cast grant is a secret that sits in the URL path: no log event that spells a cast address is ever written anywhere.
    .Filter.ByExcluding(logEvent => logEvent.RenderMessage().Contains("/cast/v1/", StringComparison.Ordinal))
    // Nothing that spells the name or place of a file in the Vault is ever written to the console or the log files (Videos spec D17, D33).
    .Filter.ByExcluding(VaultLogLineFilter.NamesVaultLocation)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        path: Path.Combine(logDirectory, EngineLogLocation.SinkFileName),
        rollingInterval: RollingInterval.Day,
        // Our own nightly clean-up (LogFileRetentionService) applies the days and total-size limits set on the Logs page,
        // so Serilog's file-count retention is off to keep it the only rule.
        retainedFileCountLimit: null,
        fileSizeLimitBytes: 50 * 1024 * 1024,
        rollOnFileSizeLimit: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}{NewLine}  {Message:lj}{NewLine}{Exception}"));

builder.Host.UseWindowsService(options => options.ServiceName = "Tuvima Library");

// -- CORS ---------------------------------------------------------------------
string[] allowedOrigins = config
    .GetSection("MediaEngine:Cors:AllowedOrigins")
    .Get<string[]>() ?? [];
string? envCorsOrigins = Environment.GetEnvironmentVariable("TUVIMA_CORS_ORIGINS");
if (!string.IsNullOrWhiteSpace(envCorsOrigins))
{
    string[] extra = envCorsOrigins.Split(
        ",",
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    allowedOrigins = [.. allowedOrigins, .. extra];
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("BlazorWasm", policy =>
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});

// -- SignalR / API infrastructure ---------------------------------------------
builder.Services.AddSignalR(options =>
{
    options.AddFilter<IntercomAuthFilter>();
    // Matches the Dashboard's longer wait, so an idle or briefly starved connection is not dropped for nothing (issue 1255).
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(120);
});
builder.Services.AddSingleton<IEventPublisher, SignalREventPublisher>();
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionDirectory))
    .SetApplicationName("Tuvima.Library");
builder.Services.AddSingleton<ISecretStore, DataProtectionSecretStore>();
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new() { Title = "Library API", Version = "v1" });
    options.CustomSchemaIds(type => (type.FullName ?? type.Name).Replace('+', '.'));
});

// -- Storage bootstrap ---------------------------------------------------------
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

builder.Services.AddSingleton<IDatabaseConnection>(services =>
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
builder.Services.AddSingleton<IConfigSecretsStore>(configSecrets);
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
#if DEBUG
    if (realMediaRun is null)
    {
        configLoader.StartWatching();
    }
#else
    configLoader.StartWatching();
#endif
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

builder.Services.AddSingleton<IConfigurationLoader>(configLoader);

// -- Rate limiting -------------------------------------------------------------
{
    var rateLimits = configLoader.LoadCore().RateLimiting;
    // The light status checks the Dashboard repeats every few seconds are exempt, so a busy page can never turn the
    // whole app into "Engine unavailable".
    string[] globalLimiterExemptPaths =
    [
        "/system/status", "/health", "/health/live",
        "/auth/bootstrap/status", "/ingestion/queue-progress", "/api/v1/companion/devices",
    ];
    string[] globalLimiterExemptPrefixes =
    [
        "/swagger",
        "/stream",
        "/read",
        "/playback",
    ];

    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = (rejectedContext, _) =>
        {
            if (rejectedContext.Lease.TryGetMetadata(
                    MetadataName.RetryAfter,
                    out var retryAfter))
            {
                rejectedContext.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                        .ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return ValueTask.CompletedTask;
        };
        options.AddPolicy("key_generation", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimits.KeyGeneration.PermitLimit,
                    Window = TimeSpan.FromMinutes(rateLimits.KeyGeneration.WindowMinutes),
                }));
        options.AddPolicy("authentication", context => AuthenticationRateLimitPartition.For(context));
        options.AddPolicy("authentication-session", context => AuthenticationRateLimitPartition.ForSession(context));
        options.AddPolicy("oauth-token", context => AuthenticationRateLimitPartition.ForToken(context));
        // Live updates: the token mint and each hub keep separate budgets (see LiveUpdatesRateLimitPolicies).
        options.AddPolicy(LiveUpdatesRateLimitPolicies.TokenMint, LiveUpdatesRateLimitPolicies.ForTokenMint);
        options.AddPolicy(LiveUpdatesRateLimitPolicies.IntercomHub, LiveUpdatesRateLimitPolicies.ForHub);
        options.AddPolicy(LiveUpdatesRateLimitPolicies.ApplicationEventsHub, LiveUpdatesRateLimitPolicies.ForHub);
        // Starting a cast session mints a secret link, so it is limited per paired device (else per address).
        options.AddPolicy("cast_grants", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirst(MediaEngine.Api.Security.TuvimaClaimTypes.DeviceId)?.Value
                    ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        options.AddPolicy("streaming", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimits.Streaming.PermitLimit,
                    Window = TimeSpan.FromMinutes(rateLimits.Streaming.WindowMinutes),
                }));
        // A reader fetches many byte ranges per book; count them per signed-in session, not per shared Dashboard address.
        options.AddPolicy("reader_files", context =>
            ReaderFileRateLimitPartition.For(context, rateLimits.ReaderFiles, rateLimits.Streaming));
        // HLS uses many short segment/playlist requests. Bound simultaneous work
        // instead of exhausting the ordinary file-stream start quota mid-film.
        options.AddPolicy("adaptive_streaming", context =>
            RateLimitPartition.GetConcurrencyLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 8,
                    QueueLimit = 64,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                }));
        // Thumbnails are a bounded image-grid workload, not long-lived media streams.
        options.AddPolicy("view_images", context =>
            RateLimitPartition.GetConcurrencyLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 8,
                    QueueLimit = 128,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                }));
        options.AddPolicy("general", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                ReaderFileRateLimitPartition.SessionKey(context) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimits.General.PermitLimit,
                    Window = TimeSpan.FromMinutes(rateLimits.General.WindowMinutes),
                }));
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var path = context.Request.Path.Value ?? string.Empty;
            var isExempt =
                globalLimiterExemptPaths.Any(exempt =>
                    path.Equals(exempt, StringComparison.OrdinalIgnoreCase))
                || globalLimiterExemptPrefixes.Any(prefix =>
                    path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                // One piece of a resumable upload into the Import folder: a big file is hundreds of these, and the sender is already an
                // administrator (the other upload actions stay under the general limit).
                || ImportUploadEndpoints.IsPieceRoute(context);
            if (isExempt)
            {
                return RateLimitPartition.GetNoLimiter("exempt");
            }

            return RateLimitPartition.GetFixedWindowLimiter(
                ViewImageRateLimitPartition.Key(context),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimits.General.PermitLimit,
                    Window = TimeSpan.FromMinutes(rateLimits.General.WindowMinutes),
                });
        });
    });
}

// -- Composition roots ---------------------------------------------------------
builder.Services.AddTuvimaStorage();
builder.Services.AddSingleton<IPermissionRegistry, PermissionRegistry>();
builder.Services.AddScoped<IRequestAuthorityResolver, RequestAuthorityResolver>();
builder.Services.AddScoped<DashboardAuthorityProjector>();
builder.Services.AddScoped<IAccountAccessMutationService, AccountAccessMutationService>();
builder.Services.AddScoped<ApplicationAdministrationService>();
builder.Services.AddScoped<IntegrationHealthService>();
builder.Services.AddScoped<IGrantAdminUnlockService, GrantAdminUnlockService>();
builder.Services.AddSingleton<LibraryVisibilityRule>();
builder.Services.AddScoped<IAccountAccessDecisionService, AccountAccessDecisionService>();
builder.Services.AddScoped<ISelfServiceAuthorizationService>(sp => (AccountAccessDecisionService)sp.GetRequiredService<IAccountAccessDecisionService>());
builder.Services.AddScoped<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, MediaEngine.Api.Security.AuthorizationEvaluator>();
builder.Services.AddScoped<CatalogueResourceAuthorizationService>();
builder.Services.AddSingleton<IAuthorizationAuditWriter, AuthorizationAuditWriter>();
builder.Services.AddSingleton(new DashboardServiceCredentialOptions(configDirectory));
builder.Services.AddSingleton<DashboardServiceCredentialRecognizer>();
builder.Services.AddSingleton<DashboardServiceCredentialBootstrapper>();
builder.Services.AddSingleton<IntercomTokenService>();
builder.Services.AddSingleton<MediaEngine.Identity.Contracts.ITwoStepSecretProtector, DataProtectionTwoStepSecretProtector>();
builder.Services.AddSingleton<IntercomConnectionLimiter>();
builder.Services.AddAuthentication(TuvimaAuthDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, TuvimaAuthenticationHandler>(TuvimaAuthDefaults.Scheme, _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuthPolicies.Authenticated, policy => policy.RequireAuthenticatedUser());
    options.AddPolicy(AuthPolicies.Administrator, policy =>
        policy.RequireAuthenticatedUser().AddRequirements(new EffectiveAdministratorRequirement(true)));
    options.AddPolicy(AuthPolicies.AdministratorEligibility, policy =>
        policy.RequireAuthenticatedUser().AddRequirements(new EffectiveAdministratorRequirement(false)));
    options.AddPolicy(AuthPolicies.HumanSelfService, policy =>
        policy.RequireAuthenticatedUser().AddRequirements(new HumanSelfServiceRequirement()));
    options.AddPolicy(AuthPolicies.DashboardService, policy =>
        policy.RequireClaim(TuvimaClaimTypes.DashboardService, "true"));
    options.AddPolicy(AuthPolicies.DashboardInteractive, policy =>
        policy.RequireClaim(TuvimaClaimTypes.DashboardService, "true")
            .RequireClaim(TuvimaClaimTypes.ActiveProfileId));
    options.AddPolicy(AuthPolicies.IntercomConnect, policy =>
        policy.RequireClaim(TuvimaClaimTypes.DashboardService, "true"));
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
builder.Services.AddScoped<IAuthorizationHandler, EffectiveAdministratorHandler>();
builder.Services.AddScoped<IAuthorizationHandler, HumanSelfServiceHandler>();
builder.Services.AddScoped<IAuthorizationHandler, ApplicationPermissionHandler>();
builder.Services.AddScoped<IAuthorizationHandler, AdministratorOrApplicationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, HumanOrApplicationPermissionHandler>();
builder.Services.AddTuvimaPlayback();
builder.Services.AddTuvimaNetworking();
builder.Services.AddMediaEngineIngestion(config, configLoader);
#if DEBUG
builder.Services.AddSingleton<DevHarnessResetService>();
builder.Services.AddSingleton<DevelopmentTestService>();
builder.Services.AddSingleton<ViewPhotoHarnessService>();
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

builder.Services.AddSingleton<StartupReadinessService>();
builder.Services.AddHealthChecks()
    .AddCheck<SqliteHealthCheck>("database_integrity", tags: ["readiness", "database", "required"])
    .AddCheck<ConfigurationHealthCheck>("configuration_validity", tags: ["readiness", "configuration", "required"])
    .AddCheck<LibraryRootHealthCheck>("library_storage", tags: ["readiness", "storage", "required"])
    .AddCheck<WatchFolderHealthCheck>("watch_folders", tags: ["readiness", "storage"])
    .AddCheck<ModelReadinessHealthCheck>("ai_models", tags: ["readiness", "models"])
    .AddCheck<ProviderReadinessHealthCheck>("metadata_providers", tags: ["readiness", "providers"])
    .AddCheck<MediaRuntimeHealthCheck>("media_runtime", tags: ["readiness", "native", "media"])
    .AddCheck<WorkerReadinessHealthCheck>("background_workers", tags: ["readiness", "workers", "required"]);

WebApplication app = builder.Build();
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
    return;
}
catch (DataStoreUpgradeException exception)
{
    // The message names the data store, the step and where to find a backup; the data store is left as it was.
    Log.Fatal("{StartupFailure}", exception.Message);
    Environment.ExitCode = 75;
    await app.DisposeAsync().ConfigureAwait(false);
    return;
}

// A restored backup is imported into the fresh data store before anything is served; the previous data store was put aside as a pre-restore copy.
// The import step opens the restore gate when it ends, however it ends; the ingestion engine waits on that gate before its first scan (backup and restore spec D24).
app.Services.GetRequiredService<IPendingRestoreImportService>().ImportIfPending();

// The file-name cleaning rules (config/filename_cleaning.json) are installed before the first scan reads a name.
_ = app.Services.GetRequiredService<MediaEngine.Domain.Services.FilenameCleaningConfigurationProvider>().Current;

// The Vault's folders are known before anything is served, scanned or logged.
await app.Services.GetRequiredService<VaultLocationGuardRefreshService>().RefreshAsync().ConfigureAwait(false);

// -- Middleware pipeline -------------------------------------------------------
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var traceId = context.TraceIdentifier;
        // Even in development an error never echoes its text for the Vault mode and Vault routes or when it spells a Vault location
        // (Videos spec D17, D33); the trace id leads to the technical log, which leaves such lines out too.
        var isDevelopment = app.Environment.IsDevelopment()
            && !context.Request.Path.StartsWithSegments("/api/v1/nsfw", StringComparison.OrdinalIgnoreCase)
            && !context.Request.Path.StartsWithSegments("/api/v1/vault", StringComparison.OrdinalIgnoreCase)
            && !VaultLocationGuard.NamesVaultLocation(feature?.Error.ToString());
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "The Engine hit an unexpected error.",
            Detail = isDevelopment
                ? feature?.Error.Message
                : "The request failed. Check Engine logs with the trace id for details.",
            Instance = context.Request.Path,
        };
        problem.Extensions["traceId"] = traceId;

        app.Logger.LogError(feature?.Error, "Unhandled API exception for {Path} (trace {TraceId})",
            context.Request.Path, traceId);

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(problem);
    });
});
app.UseResponseCompression();
app.UseCors("BlazorWasm");
// SECURITY: rate limiting must run before authentication so credential floods are
// rejected before the first-party session or API-key stores are consulted.
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<PasswordChangeRequiredMiddleware>();
app.UseMiddleware<ProfilePendingMiddleware>();
app.UseAuthorization();
#if DEBUG
if (realMediaRun is not null)
{
    app.UseRealMediaProtection();
}
#endif
app.UseMiddleware<IntercomTokenAuthenticationMiddleware>();
app.UseMiddleware<InteractiveRequestTrackingMiddleware>();
// Vault routes answer "not found" to a locked caller before any query value or body is read (Videos spec D17).
app.UseMiddleware<VaultGateMiddleware>();

app.MapHealthChecks("/health").RequireAuthorization(AuthPolicies.Administrator);
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("readiness"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString().ToLowerInvariant(),
            checked_at = DateTimeOffset.UtcNow,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString().ToLowerInvariant(),
                description = entry.Value.Description,
                data = entry.Value.Data,
            }),
        });
    },
}).RequireAuthorization(AuthPolicies.Administrator);

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Library API v1"));
}

// -- Endpoint registration -----------------------------------------------------
app.MapEngineEndpoints();
app.MapDevelopmentEngineEndpoints();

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
