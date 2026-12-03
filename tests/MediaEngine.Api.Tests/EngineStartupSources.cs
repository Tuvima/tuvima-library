namespace MediaEngine.Api.Tests;

/// <summary>
/// The Engine's start-up code is split across <c>Program.cs</c> and a few focused modules (health pass WP29). Guardrails that
/// used to read the one file read the module that now holds the thing they guard, through this helper.
/// </summary>
internal static class EngineStartupSources
{
    public static string Program => Read("src/MediaEngine.Api/Program.cs");

    /// <summary>The request pipeline: error answer, rate limiter, sign-in, authorization, Vault gate, health checks, developer API page.</summary>
    public static string Pipeline => Read("src/MediaEngine.Api/DependencyInjection/EnginePipelineExtensions.cs");

    public static string RateLimiting => Read("src/MediaEngine.Api/DependencyInjection/EngineRateLimitingServiceCollectionExtensions.cs");

    /// <summary>Compression, CORS, live updates, key storage, problem details, Swagger, health check registration and the log setup.</summary>
    public static string Host => Read("src/MediaEngine.Api/DependencyInjection/EngineHostExtensions.cs");

    /// <summary>Data store path, pending restore, key files and the configuration folder loader.</summary>
    public static string Configuration => Read("src/MediaEngine.Api/DependencyInjection/EngineConfigurationExtensions.cs");

    /// <summary>Everything after the app is built and before it serves, and the start-up failure exit codes.</summary>
    public static string Startup => Read("src/MediaEngine.Api/EngineStartup.cs");

    public static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepoRoot(), relativePath));

    public static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
