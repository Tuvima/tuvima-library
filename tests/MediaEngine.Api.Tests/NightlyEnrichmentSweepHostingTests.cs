using MediaEngine.Providers.Services;

namespace MediaEngine.Api.Tests;

public sealed class NightlyEnrichmentSweepHostingTests
{
    [Fact]
    public void EngineRegistration_RunsTheNightlySweepAsAHostedService()
    {
        var hostedRegistrations = File.ReadAllText(GetRepoFilePath(
            @"src/MediaEngine.Api/DependencyInjection/TuvimaHostedServiceCollectionExtensions.cs"));

        Assert.Contains($"AddHostedService<{nameof(NightlyEnrichmentSweepService)}>()", hostedRegistrations, StringComparison.Ordinal);
    }

    [Fact]
    public void EngineRegistration_NoLongerRegistersTheDeferredEnrichmentList()
    {
        var registrations = string.Concat(
            File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/DependencyInjection/TuvimaProviderServiceCollectionExtensions.cs")),
            File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/DependencyInjection/TuvimaStorageServiceCollectionExtensions.cs")),
            File.ReadAllText(GetRepoFilePath(@"src/MediaEngine.Api/DependencyInjection/TuvimaHostedServiceCollectionExtensions.cs")));

        Assert.DoesNotContain("DeferredEnrichment", registrations, StringComparison.Ordinal);
    }

    private static string GetRepoFilePath(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not find {relativePath} from {AppContext.BaseDirectory}");
    }
}
