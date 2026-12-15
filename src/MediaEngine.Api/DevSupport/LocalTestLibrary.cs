using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Services;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Api.DevSupport;

/// <summary>Builds a disposable Dashboard library from the same files as the ingestion baseline.</summary>
internal static class LocalTestLibrary
{
    internal static async Task PrepareAsync(string config, string media)
    {
        var repo = Directory.GetCurrentDirectory();
        var run = Directory.GetParent(Path.GetFullPath(config))!;
        if (!Guid.TryParseExact(run.Name, "N", out _) ||
            !string.Equals(Path.GetFullPath(config), Path.Combine(repo, ".tmp", "launch", run.Name, "config"), StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(config) || Directory.Exists(Path.Combine(run.FullName, "data")))
        {
            throw new InvalidOperationException("Test mode requires a new isolated launch folder.");
        }

        foreach (var folder in new[] { run, run.Parent!, run.Parent!.Parent! })
        {
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException("Test mode requires a local launch folder without links.");
            }
        }

        var source = Path.Combine(repo, "config");
        var tools = Path.Combine(new TuvimaDataPaths().Root, "tools");
        BaselineKeys.PointAtInstallKey();
        Environment.SetEnvironmentVariable("TUVIMA_DATA_DIR", BaselinePrepare.DataDirectoryFor(config));
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(run.FullName, BaselinePrepare.RunMarkerFile), run.Name);

        // Never copy the workstation's library paths, accounts, service credentials or network settings.
        foreach (var name in new[] { "library_kinds", "media_types", "field_priorities", "disambiguation", "scoring",
            "maintenance", "pipelines", "pipeline-priority-defaults", "hydration", "writeback-fields", "filename_cleaning", "wikidata_match" })
        {
            File.Copy(Path.Combine(source, name + ".json"), Path.Combine(config, name + ".json"));
        }

        var templates = JsonSerializer.Deserialize<CoreConfiguration>(File.ReadAllText(Path.Combine(source, "core.json")))!.OrganizationTemplates;
        var core = new CoreConfiguration { ServerName = "Tuvima Test Library", OrganizationTemplates = templates };
        core.PluginCatalog.Enabled = false;
        File.WriteAllText(Path.Combine(config, "core.json"), JsonSerializer.Serialize(core));
        File.WriteAllText(Path.Combine(config, "libraries.json"), JsonSerializer.Serialize(new LibrariesConfiguration()));
        var network = new NetworkSettings();
        network.Local.ReachOtherDevices = false;
        network.Local.DiscoveryEnabled = false;
        network.Local.FirewallPromptAnswered = true;
        File.WriteAllText(Path.Combine(config, "network.json"), JsonSerializer.Serialize(network));
        var ai = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "ai.json")))!;
        ai["dev_skip_download"] = true;
        ai["models_directory"] = Path.Combine(run.FullName, "models");
        File.WriteAllText(Path.Combine(config, "ai.json"), ai.ToJsonString());

        // Don't fetch hundreds of MB of tool installers on every disposable run.
        var downloads = JsonNode.Parse(File.ReadAllText(Path.Combine(source, "tool_downloads.json")))!;
        // Allow the usual missing-FFmpeg repair on machines without a working installation.
        foreach (var tool in new[] { "tesseract", "exiftool" })
        {
            downloads[tool]!["auto_install"] = false;
        }

        File.WriteAllText(Path.Combine(config, "tool_downloads.json"), downloads.ToJsonString());
        var ffmpeg = Path.Combine(tools, "ffmpeg");
        if (File.Exists(Path.Combine(ffmpeg, "ffmpeg.exe")))
        {
            Environment.SetEnvironmentVariable("PATH", Environment.GetEnvironmentVariable("PATH") + Path.PathSeparator + ffmpeg);
        }

        var providers = Directory.CreateDirectory(Path.Combine(config, "providers"));
        foreach (var path in Directory.GetFiles(Path.Combine(source, "providers"), "*.json"))
        {
            if (!BundledProviderPlugins.IsManaged(Path.GetFileNameWithoutExtension(path)))
            {
                continue;
            }

            var name = Path.GetFileName(path);
            File.Copy(path, Path.Combine(providers.FullName, name));
            var credential = Path.Combine(source, "secrets", name);
            if (File.Exists(credential))
            {
                Directory.CreateDirectory(Path.Combine(config, "secrets"));
                File.Copy(credential, Path.Combine(config, "secrets", name));
            }
        }

        BaselinePrepare.ConfigureGeneratedMedia(config);
        var samples = await GenerateAsync(run.FullName, media);
        await BaselinePrepare.RunAsync(config, samples, expanded: media == "all");
        var states = BaselineKeys.Inspect(config);
        foreach (var held in BaselineKeys.FindHeldKinds(config, samples, BaselinePrepare.CatalogueFoldersPresent(samples), states))
        {
            Console.WriteLine($"Some test files may wait for provider setup: {held.Kind} - {held.Reason}");
        }
    }

    internal static async Task<string> GenerateAsync(string run, string media)
    {
        if (media != "all" && !BaselineSampleGenerator.Folders.Contains(media, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown sample type.", nameof(media));
        }

        var samples = Path.Combine(run, "samples");
        var files = await BaselineSampleGenerator.GenerateAsync(samples, expanded: media == "all");
        if (media != "all")
        {
            // The generator only writes to an empty directory. Discard only its own known fixtures.
            var selected = files.Where(file => file.Path.StartsWith(media + "/", StringComparison.Ordinal)).ToList();
            foreach (var file in files.Except(selected))
            {
                File.Delete(Path.Combine(samples, file.Path));
            }

            foreach (var directory in Directory.GetDirectories(samples, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length))
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }

            File.WriteAllText(Path.Combine(samples, BaselineSampleGenerator.ManifestFile), JsonSerializer.Serialize(selected));
        }

        return samples;
    }

    internal static async Task CreateOwnerAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<IFirstPartyIdentityService>();
        await identity.BootstrapThisComputerAdministratorAsync("Test Owner", "Test Owner",
            Guid.NewGuid().ToString("D"), "Local test library", "Library Setup");
    }
}
