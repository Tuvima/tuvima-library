using System.Reflection;
using System.Text.RegularExpressions;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.HealthChecks;
using MediaEngine.Application.EngineLogs;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Plugins.Trakt;
using MediaEngine.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins the names the stored-names audit found (health pass WP16, report in
/// <c>engineering/validation/baselines/health-pass-WP16-stored-names-audit.md</c>). A blueprint's own name or module
/// name must never reach the data store, a settings file, a log filter or a plugin contract by accident: each of these is
/// either fixed text (pinned here) or a snapshot a move shows up in.
/// </summary>
public sealed class StoredNamesTests
{
    private const string LogAreaFile = "engine-log-areas.approved.txt";
    private const string PluginContractFile = "engine-plugin-contract.approved.txt";

    [Fact]
    public void PeopleEnrichment_WritesAFixedLeaseOwnerToTheDataStore()
    {
        // media_operations.lease_owner: fixed text, so renaming or moving the worker changes no stored row.
        Assert.Equal("PeopleEnrichmentHostedService", PeopleEnrichmentHostedService.LeaseOwner);
    }

    [Fact]
    public async Task TheLaunchReadinessCheck_NamesFourRequiredWorkersAndEachIsAStartedBackgroundService()
    {
        var listed = (string[])typeof(WorkerReadinessHealthCheck)
            .GetField("RequiredWorkerNames", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
        Assert.Equal(
            ["LibraryReconciliationService", "RetailMatchHostedService", "WikidataBridgeHostedService", "QuickHydrationHostedService"],
            listed);

        // The check matches workers by their plain blueprint name, so a rename (not a move) would make readiness report them missing.
        await using var provider = EngineCompositionValidationTests.BuildFullComposition().BuildServiceProvider();
        var started = provider.GetServices<IHostedService>()
            .Select(service => service.GetType().Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(listed, name => Assert.Contains(name, started));
    }

    [Fact]
    public void ConventionRegisteredPlugins_KeepTheirApprovedOrder()
    {
        // AddSingletonImplementations sorts by the blueprint's full name, so a move between modules can reorder the plugin list.
        using var provider = EngineCompositionValidationTests.BuildFullComposition().BuildServiceProvider();

        Assert.Equal(
            [
                "DescriptionInsightsPlugin", "SeriesOrderPlugin", "SmartFilingPlugin", "TasteSummaryPlugin", "TraktPlugin",
                "CommercialSkipPlugin", "FandomLorePlugin", "ListenBrainzPlugin", "SkipMarkersPlugin",
            ],
            provider.GetServices<ITuvimaPlugin>().Select(plugin => plugin.GetType().Name));
    }

    [Fact]
    public void EveryDataProtectionPurpose_IsFixedText()
    {
        // A protector purpose decides whether stored secrets can be read back; it must never be derived from a type name.
        var literal = new Regex("CreateProtector\\(\\s*\"(?<text>[^\"]+)\"", RegexOptions.Compiled);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var viaConstant = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(FindRepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            foreach (var line in File.ReadAllLines(file).Where(line => line.Contains("CreateProtector(", StringComparison.Ordinal)))
            {
                var match = literal.Match(line);
                if (match.Success)
                {
                    found.Add(match.Groups["text"].Value);
                }
                else
                {
                    viaConstant.Add($"{Path.GetFileName(file)}: {line.Trim()}");
                }
            }
        }

        Assert.Equal(
            [
                "MediaEngine.ProviderSecrets.v1",
                "Tuvima.ApplicationWebhooks.v1",
                "Tuvima.DashboardEngineCredential.v1",
                "Tuvima.Intercom.Connection.v1",
                "Tuvima.Library.Playback.HlsAccess.v2",
                "Tuvima.TwoStep.Secret.v1",
            ],
            found);
        // The rest name a constant, and each constant is fixed text pinned here.
        Assert.Equal(
            [
                "CastAccessGrantService.cs: _protector = provider.CreateProtector(ProtectorPurpose);",
                "DashboardServiceCredentialBootstrapper.cs: var protector = protectionProvider.CreateProtector(DashboardServiceCredentialOptions.ProtectorPurpose);",
                "DataProtectionBackupPortableValueCodec.cs: return protection.CreateProtector(WebhookPurpose, webhookId.ToString(\"D\"));",
            ],
            viaConstant);
        Assert.Equal("Tuvima.DashboardEngineCredential.v1", MediaEngine.Api.Security.DashboardServiceCredentialOptions.ProtectorPurpose);
        Assert.Equal("Tuvima.Library.Playback.CastAccess.v1", MediaEngine.Api.Services.Playback.CastAccessGrantService.ProtectorPurpose);
        var webhookPurpose = typeof(MediaEngine.Api.Security.DataProtectionBackupPortableValueCodec)
            .GetField("WebhookPurpose", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue();
        Assert.Equal("Tuvima.ApplicationWebhooks.v1", webhookPurpose);
    }

    [Fact]
    public void EveryLoggerCategoryTheEngineNamesAfterABlueprint_KeepsItsLogArea()
    {
        // The Logs page groups loggers into areas by the module part of the logger's name (LogAreas), so moving a blueprint can
        // move its lines to another area. A move must show here with the area column unchanged. Loggers are found in the source
        // (a constructor, a lookup, CreateLogger<T> or CreateLogger(typeof(T).FullName)) and matched to the blueprint of that name.
        var named = new Regex("ILogger<(?<name>[A-Za-z0-9_.]+)>|CreateLogger<(?<name>[A-Za-z0-9_.]+)>|typeof\\((?<name>[A-Za-z0-9_.]+)\\)\\.FullName", RegexOptions.Compiled);
        var wanted = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(FindRepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !path.Contains($"{Path.DirectorySeparatorChar}MediaEngine.Web{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            foreach (Match match in named.Matches(File.ReadAllText(file)))
            {
                wanted.Add(match.Groups["name"].Value);
            }
        }

        var types = EngineAssemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsGenericTypeDefinition && !type.IsNested && type.FullName is not null)
            .ToList();
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in wanted)
        {
            var matches = types.Where(type => type.FullName!.EndsWith("." + name, StringComparison.Ordinal) || type.FullName == name).ToList();
            if (matches.Count == 0)
            {
                // A name no blueprint carries (a type parameter such as T, or a framework type): listed so nothing is skipped silently.
                lines.Add($"unresolved\t{name}");
                continue;
            }

            foreach (var type in matches)
            {
                lines.Add($"{LogAreas.Classify(type.FullName)}\t{type.FullName}");
            }
        }

        EngineSnapshotApproval.Verify(LogAreaFile, string.Join('\n',
        [
            "# The log area (Logs page filter) of every blueprint that asks for a logger of its own name: area, then logger name.",
            "# A move changes the name; the area must stay the same unless the change is planned.",
            "# 'unresolved' names are type parameters or framework types, listed so nothing is skipped silently.",
            "# Accept an intended change with tools/Update-EngineSnapshots.ps1 (see its header for the manual copy).",
            $"# {lines.Count} logger names",
            .. lines,
        ]));
    }

    [Fact]
    public void ThePluginContractAssembly_KeepsItsNameAndPublicTypeNames()
    {
        // Plugin programs reference this assembly by name and its types by full name; moving one breaks every installed plugin.
        var assembly = typeof(ITuvimaPlugin).Assembly;
        var types = assembly.GetExportedTypes()
            .Select(type => $"{Kind(type)} {EngineSnapshotTests.TypeText(type)}")
            .Order(StringComparer.Ordinal)
            .ToList();

        EngineSnapshotApproval.Verify(PluginContractFile, string.Join('\n',
        [
            "# The plugin contract: the assembly plugins reference and its public types (kind and full name).",
            "# Manifest keys that name a plugin's own entry point (entry_assembly, entry_type) are in PluginManifest.",
            "# Accept an intended change with tools/Update-EngineSnapshots.ps1 (see its header for the manual copy).",
            $"assembly {assembly.GetName().Name}",
            $"# {types.Count} public types",
            .. types,
        ]));
    }

    [Fact]
    public void ThePluginManifest_KeepsTheTextNamesThatPointAtAPluginsEntryPoint()
    {
        var properties = typeof(PluginManifest).GetProperties()
            .Where(property => property.Name is nameof(PluginManifest.EntryAssembly) or nameof(PluginManifest.EntryType))
            .ToDictionary(
                property => property.Name,
                property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name);

        Assert.Equal("entry_assembly", properties[nameof(PluginManifest.EntryAssembly)]);
        Assert.Equal("entry_type", properties[nameof(PluginManifest.EntryType)]);
    }

    private static string Kind(Type type) =>
        type.IsInterface ? "interface" : type.IsEnum ? "enum" : type.IsValueType ? "struct" : type.IsAbstract && type.IsSealed ? "static class" : "class";

    // Every Engine module the Engine project builds on, loaded by name so the list does not depend on what a test touched first.
    private static IEnumerable<Assembly> EngineAssemblies()
    {
        // The shell assembly (LogAreas moved to the Application module with the Engine logs area, so it no longer names the shell).
        var api = typeof(MediaEngine.Api.Security.DashboardServiceCredentialOptions).Assembly;
        return api.GetReferencedAssemblies()
            .Where(name => name.Name?.StartsWith("MediaEngine.", StringComparison.Ordinal) == true)
            .Select(Assembly.Load)
            .Append(api)
            .DistinctBy(assembly => assembly.GetName().Name)
            .OrderBy(assembly => assembly.GetName().Name, StringComparer.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
