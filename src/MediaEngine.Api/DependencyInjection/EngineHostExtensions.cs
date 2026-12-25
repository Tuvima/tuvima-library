using MediaEngine.Api.Realtime;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.HealthChecks;
using MediaEngine.Api.Services.Vault;
using MediaEngine.Application.EngineLogs;
using MediaEngine.Application.Security;
using MediaEngine.Application.Setup;
using MediaEngine.Application.Vault;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Secrets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.SignalR;
using Serilog;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>
/// The web host's own plumbing, kept out of <c>Program.cs</c>: response compression, cross-origin rules, live updates (SignalR),
/// key storage, structured errors and the developer API page, plus the log setup. None of it is part of the app's ingredient
/// list that the composition tests compare, so these methods are not named like the <c>AddTuvima*</c> modules.
/// </summary>
public static class EngineHostExtensions
{
    public static IServiceCollection AddEngineHost(this IServiceCollection services, IConfiguration config, string dataProtectionDirectory)
    {
        services.AddMemoryCache();
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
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

        services.AddCors(options =>
        {
            options.AddPolicy("BlazorWasm", policy =>
                policy.WithOrigins(allowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials());
        });

        // -- SignalR / API infrastructure ---------------------------------------------
        services.AddSignalR(options =>
        {
            options.AddFilter<IntercomAuthFilter>();
            // Matches the Dashboard's longer wait, so an idle or briefly starved connection is not dropped for nothing (issue 1255).
            options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            options.ClientTimeoutInterval = TimeSpan.FromSeconds(120);
        });
        services.AddSingleton<IEventPublisher, SignalREventPublisher>();
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionDirectory))
            .SetApplicationName("Tuvima.Library");
        services.AddSingleton<ISecretStore, DataProtectionSecretStore>();
        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
            };
        });
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new() { Title = "Library API", Version = "v1" });
            options.CustomSchemaIds(type => (type.FullName ?? type.Name).Replace('+', '.'));
        });
        return services;
    }

    public static IHostBuilder UseEngineLogging(this IHostBuilder host, string logDirectory)
    {
        var hostingDiagnostics = Serilog.Filters.Matching.FromSource("Microsoft.AspNetCore.Hosting.Diagnostics");
        return host.UseSerilog((context, services, loggerConfig) => loggerConfig
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            // Framework request diagnostics include the full query string. Filter before every sink.
            .Filter.ByExcluding(logEvent => logEvent.Level < Serilog.Events.LogEventLevel.Warning
                && hostingDiagnostics(logEvent))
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
    }

    /// <summary>The start-up readiness record and the health checks behind <c>/health</c> and <c>/health/ready</c>.</summary>
    public static IServiceCollection AddEngineHealthChecks(this IServiceCollection services)
    {
        services.AddSingleton<StartupReadinessService>();
        services.AddHealthChecks()
            .AddCheck<SqliteHealthCheck>("database_integrity", tags: ["readiness", "database", "required"])
            .AddCheck<ConfigurationHealthCheck>("configuration_validity", tags: ["readiness", "configuration", "required"])
            .AddCheck<LibraryRootHealthCheck>("library_storage", tags: ["readiness", "storage", "required"])
            .AddCheck<WatchFolderHealthCheck>("watch_folders", tags: ["readiness", "storage"])
            .AddCheck<ModelReadinessHealthCheck>("ai_models", tags: ["readiness", "models"])
            .AddCheck<ProviderReadinessHealthCheck>("metadata_providers", tags: ["readiness", "providers"])
            .AddCheck<MediaRuntimeHealthCheck>("media_runtime", tags: ["readiness", "native", "media"])
            .AddCheck<WorkerReadinessHealthCheck>("background_workers", tags: ["readiness", "workers", "required"]);
        return services;
    }
}
