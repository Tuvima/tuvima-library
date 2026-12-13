namespace MediaEngine.Api.Tests;

public sealed class EngineSmokeGuardrailTests
{
    [Fact]
    public void EngineProgram_RegistersHealthChecksAndEndpointGroups()
    {
        var repoRoot = FindRepoRoot();
        var program = File.ReadAllText(Path.Combine(repoRoot, "src", "MediaEngine.Api", "Program.cs"));
        var host = EngineStartupSources.Host;
        var pipeline = EngineStartupSources.Pipeline;

        Assert.Contains("AddEngineHealthChecks()", program);
        Assert.Contains("AddHealthChecks", host);
        Assert.Contains("SqliteHealthCheck", host);
        Assert.Contains("MapHealthChecks(\"/health\")", pipeline);
        Assert.Contains("MapHealthChecks(\"/health/live\",", pipeline);
        Assert.Contains("MapHealthChecks(\"/health/ready\",", pipeline);
        Assert.Contains("StartupReadinessService", host);
        Assert.Contains("WorkerReadinessHealthCheck", host);
        Assert.Contains("MediaRuntimeHealthCheck", host);
        Assert.Contains("MapEngineEndpoints()", program);
        Assert.Contains("AddTuvimaStorage()", program);
        Assert.Contains("AddTuvimaProviders(configLoader)", program);
        Assert.Contains("AddTuvimaIntelligence()", program);
        Assert.Contains("AddTuvimaAi(configLoader)", program);
        Assert.Contains("AddTuvimaPlayback()", program);
        Assert.Contains("AddTuvimaPlugins()", program);
        Assert.Contains("AddTuvimaScheduledTasks()", program);
        Assert.Contains("AddTuvimaDisplay()", program);
        Assert.Contains("AddTuvimaHostedServices()", program);
    }

    [Fact]
    public void EngineLiveness_IsPublicWhileReadinessDetailsRequireAdministratorPolicy()
    {
        var repoRoot = FindRepoRoot();
        var program = EngineStartupSources.Pipeline;
        // The Dashboard's start-up is Program.cs plus the modules in Startup/ (health pass WP29).
        var dashboard = string.Join(
            '\n',
            Directory.EnumerateFiles(Path.Combine(repoRoot, "src", "MediaEngine.Web", "Startup"), "*.cs").Select(File.ReadAllText));

        Assert.Contains("app.MapHealthChecks(\"/health/live\"", program);
        Assert.Contains(".AllowAnonymous()", program);
        Assert.Contains("app.MapHealthChecks(\"/health/ready\"", program);
        Assert.Contains(".RequireAuthorization(AuthPolicies.Administrator)", program);
        Assert.Contains("app.MapHealthChecks(\"/health/live\"", dashboard);
        Assert.Contains("app.MapHealthChecks(\"/health/ready\"", dashboard);
        Assert.Contains("DashboardEngineHealthCheck", dashboard);
    }

    [Fact]
    public void EngineStartup_AllowsTestConfigToBypassHeavyAiModelDownloads()
    {
        var repoRoot = FindRepoRoot();
        var program = File.ReadAllText(Path.Combine(repoRoot, "src", "MediaEngine.Api", "Program.cs"));
        var configuration = EngineStartupSources.Configuration;

        Assert.Contains("TUVIMA_DB_PATH", configuration);
        Assert.Contains("TUVIMA_CONFIG_DIR", program);
        Assert.Contains("TUVIMA_LIBRARY_ROOT", configuration);
        Assert.DoesNotContain("DownloadModel", program, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DownloadModel", configuration, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IdentityStartupRecovery_RunsBeforeIdentityWorkersCanLeaseJobs()
    {
        var repoRoot = FindRepoRoot();
        var hostedRegistrations = File.ReadAllText(Path.Combine(
            repoRoot,
            "src",
            "MediaEngine.Api",
            "DependencyInjection",
            "TuvimaHostedServiceCollectionExtensions.cs"));
        var recoverySource = File.ReadAllText(Path.Combine(repoRoot, "src", "MediaEngine.Application", "Pipeline", "HydrationStartupSweepService.cs"));

        var recoveryRegistration = hostedRegistrations.IndexOf("AddHostedService<HydrationStartupSweepService>", StringComparison.Ordinal);
        var retailRegistration = hostedRegistrations.IndexOf("AddHostedService<RetailMatchHostedService>", StringComparison.Ordinal);
        var bridgeRegistration = hostedRegistrations.IndexOf("AddHostedService<WikidataBridgeHostedService>", StringComparison.Ordinal);
        var hydrationRegistration = hostedRegistrations.IndexOf("AddHostedService<QuickHydrationHostedService>", StringComparison.Ordinal);

        Assert.True(recoveryRegistration >= 0);
        Assert.True(recoveryRegistration < retailRegistration);
        Assert.True(recoveryRegistration < bridgeRegistration);
        Assert.True(recoveryRegistration < hydrationRegistration);
        Assert.Contains("public override async Task StartAsync", recoverySource, StringComparison.Ordinal);
        Assert.Contains("RecoverInterruptedJobsAsync(cancellationToken)", recoverySource, StringComparison.Ordinal);
        Assert.DoesNotContain("AbandonRunningAsync", recoverySource, StringComparison.Ordinal);
        // Recovery runs first. Only a failed attempt may introduce bounded retry backoff.
        var firstAttempt = recoverySource.IndexOf("RecoverInterruptedJobsAsync(cancellationToken)", StringComparison.Ordinal);
        Assert.DoesNotContain("Task.Delay", recoverySource[..firstAttempt], StringComparison.Ordinal);
        Assert.Contains("attempt < 2 && ex is not OperationCanceledException", recoverySource, StringComparison.Ordinal);
    }

    [Fact]
    public void EngineProgram_PreservesSecurityCriticalMiddlewareOrder()
    {
        var repoRoot = FindRepoRoot();
        var program = EngineStartupSources.Pipeline;
        string[] orderedMarkers =
        [
            "app.UseExceptionHandler",
            "app.UseCors(\"BlazorWasm\")",
            "app.UseRateLimiter()",
            "app.UseAuthentication()",
            "app.UseAuthorization()",
            "app.MapHealthChecks(\"/health\")",
            "app.UseSwagger()",
        ];

        var previous = -1;
        foreach (var marker in orderedMarkers)
        {
            var current = program.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(current > previous, $"{marker} must remain after the preceding pipeline stage.");
            previous = current;
        }

        // Program.cs sets the pipeline up after the app is built and only then maps the Engine's actions.
        var startup = File.ReadAllText(Path.Combine(repoRoot, "src", "MediaEngine.Api", "Program.cs"));
        var pipelineCall = startup.IndexOf("app.UseEnginePipeline(", StringComparison.Ordinal);
        var mapActions = startup.IndexOf("app.MapEngineEndpoints()", StringComparison.Ordinal);
        Assert.True(pipelineCall >= 0 && mapActions > pipelineCall, "app.MapEngineEndpoints() must come after app.UseEnginePipeline().");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }
}
