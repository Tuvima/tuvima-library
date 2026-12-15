using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.Plugins;
using MediaEngine.Application.Plugins.AiFeatures;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Api.DevSupport;

/// <summary>
/// Offline preparation of one isolated ingestion-baseline run. Works only inside the run's own config folder
/// and data folder; the sample root is only ever read. Layout: <c>&lt;run&gt;/config</c>, <c>&lt;run&gt;/data</c>.
/// </summary>
public static class BaselinePrepare
{
    public const string RunInfoFile = "run-info.json";

    /// <summary>Sample folder to library category. A library is created only for folders that exist.</summary>
    public static readonly (string Folder, string Category)[] CatalogueFolders =
    [
        ("books", "Books"),
        ("audiobooks", "Audiobooks"),
        ("movies", "Movies"),
        ("tv", "TV"),
        ("music", "Music"),
        ("comics", "Comics"),
        ("videos", "Videos"),
        ("youtube", "YouTube"),
    ];

    /// <summary>The library kind (<c>library_kinds.json</c>) each catalogue category is made from on a checkout that ships no libraries.</summary>
    private static readonly Dictionary<string, string> KindKeyByCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Books"] = "books",
        ["Audiobooks"] = "audiobooks",
        ["Movies"] = "movies",
        ["TV"] = "tv",
        ["Music"] = "music",
        ["Comics"] = "comics",
        ["Videos"] = "other_videos",
        ["YouTube"] = "youtube",
    };

    /// <summary>The sample folders (<see cref="CatalogueFolders"/>) that exist under <paramref name="sampleRoot"/>.</summary>
    public static IReadOnlyList<string> CatalogueFoldersPresent(string sampleRoot) =>
        CatalogueFolders.Where(entry => Directory.Exists(Path.Combine(sampleRoot, entry.Folder))).Select(entry => entry.Folder).ToList();

    /// <summary>
    /// The library for <paramref name="category"/> from the copied libraries.json, or, on a fresh checkout whose shipped
    /// config has no libraries, a new empty one built from <c>library_kinds.json</c> (the same shape the setup wizard makes).
    /// </summary>
    internal static LibraryFolderConfig FindOrCreateLibrary(LibrariesConfiguration libraries, string configDirectory, string category)
    {
        var existing = libraries.Libraries.FirstOrDefault(l => category == "YouTube"
            ? l.KindKey == "youtube"
            : l.KindKey != "youtube" && string.Equals(l.Category, category, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        var kindsPath = Path.Combine(configDirectory, "library_kinds.json");
        if (!KindKeyByCategory.TryGetValue(category, out var kindKey) || !File.Exists(kindsPath))
        {
            throw new InvalidOperationException($"The copied libraries.json has no {category} library and library_kinds.json cannot supply one.");
        }

        var kind = JsonNode.Parse(File.ReadAllText(kindsPath))!["kinds"]!.AsArray()
            .FirstOrDefault(k => string.Equals(k?["key"]?.GetValue<string>(), kindKey, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"library_kinds.json has no '{kindKey}' kind, so no {category} library can be made.");
        var created = new LibraryFolderConfig
        {
            // A fixed id per category keeps two runs of the same samples comparable.
            Id = new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("baseline-library/" + kindKey))).ToString(),
            Name = category,
            Category = category == "YouTube" ? "Videos" : category,
            Kind = LibraryKinds.Catalogued,
            KindKey = kindKey,
            Area = kind["area"]!.GetValue<string>(),
            MetadataPolicy = category is "Videos" or "YouTube" ? LibraryMetadataPolicies.LocalOnly : LibraryMetadataPolicies.Enriched,
            MediaTypes = [kind["format"]!.GetValue<string>()],
            YoutubeLookup = kindKey == "youtube",
        };
        libraries.Libraries.Add(created);
        return created;
    }

    public static readonly string[] ViewFolders = ["personal_photos", "personal_videos"];

    /// <summary>Written by <c>--run-baseline</c> into its run folder; prepare refuses any folder without it.</summary>
    public const string RunMarkerFile = ".baseline-run";

    public static void ConfigureGeneratedMedia(string configDirectory)
    {
        if (!File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configDirectory))!, RunMarkerFile)))
        {
            throw new InvalidOperationException("Synthetic preview settings require an isolated baseline directory.");
        }

        var path = Path.Combine(configDirectory, "transcoding.json");
        var config = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject()
            : new JsonObject();
        config["scrub_previews"] ??= new JsonObject();
        config["scrub_previews"]!["enabled"] = false;
        File.WriteAllText(path, config.ToJsonString());
    }

    public static string DataDirectoryFor(string configDirectory) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configDirectory))!, "data");

    public static string RunInfoPathFor(string configDirectory) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configDirectory))!, RunInfoFile);

    /// <summary>Seed only still-valid provider responses from a completed isolated replay.</summary>
    internal static async Task<int> WarmResponsesAsync(string run, string sourceId)
    {
        var root = Directory.GetParent(run)!.FullName;
        if (string.IsNullOrWhiteSpace(sourceId) || sourceId is "." or ".."
            || sourceId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
        {
            throw new ArgumentException("Give the run ID of a completed replay.");
        }

        var source = Path.Combine(root, sourceId);
        if (File.ReadAllText(Path.Combine(source, RunMarkerFile)) != sourceId
            || File.ReadAllText(Path.Combine(run, RunMarkerFile)) != Path.GetFileName(run))
        {
            throw new InvalidOperationException("Both stores must be isolated baseline runs.");
        }

        var facts = JsonNode.Parse(File.ReadAllText(Path.Combine(source, RunInfoFile)))!;
        if (facts["settled"]?.GetValue<bool>() != true
            || facts["provider_answers"]?.GetValue<string>().StartsWith("replay:", StringComparison.Ordinal) != true)
        {
            throw new InvalidOperationException("The cache source must be a settled replay.");
        }

        // No path from copied configuration is allowed to select a database. Never import
        // identities, links, assets, authentication settings or the original job state.
        static string Store(string folder) => Path.Combine(folder, "data", "library", ".data", "database", "library.db");
        using var input = BaselineWait.OpenReadOnly(Store(source));
        if (!File.Exists(Store(run)))
        {
            throw new InvalidOperationException("The destination store has not been prepared.");
        }

        using var database = new DatabaseConnection(Store(run));
        return await database.ExecuteWriteAsync((output, tx, _) =>
        {
            var rows = input.Query<ResponseRow>("""
                SELECT cache_key AS CacheKey, provider_id AS Provider, query_hash AS Hash, response_json AS Body,
                       etag AS Tag, fetched_at AS Fetched, expires_at AS Expires
                FROM provider_response_cache WHERE expires_at > @now AND json_valid(response_json)
                """, new { now = DateTimeOffset.UtcNow.ToString("O") }, buffered: false);
            return output.Execute("""
                INSERT INTO provider_response_cache(cache_key, provider_id, query_hash, response_json, etag, fetched_at, expires_at)
                VALUES (@CacheKey, @Provider, @Hash, @Body, @Tag, @Fetched, @Expires)
                """, rows, tx);
        }).ConfigureAwait(false);
    }

    private sealed record ResponseRow(string CacheKey, string Provider, string Hash, string Body,
        string? Tag, string Fetched, string Expires);

    /// <summary>Offline command: <c>--prepare-baseline &lt;config-dir&gt; &lt;sample-root&gt;</c>.</summary>
    public static async Task RunAsync(string configDirectory, string sampleRoot, bool expanded = false)
    {
        configDirectory = Path.GetFullPath(configDirectory);
        sampleRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sampleRoot));
        var dataDirectory = DataDirectoryFor(configDirectory);
        if (!File.Exists(Path.Combine(Path.GetDirectoryName(configDirectory)!, RunMarkerFile)))
        {
            throw new InvalidOperationException(
                $"'{configDirectory}' is not inside a baseline run folder (no {RunMarkerFile} beside it). Prepare only rewrites a copied config made by --run-baseline, never a real config folder.");
        }

        if (!File.Exists(Path.Combine(configDirectory, "core.json")) || !File.Exists(Path.Combine(configDirectory, "libraries.json")))
        {
            throw new FileNotFoundException("The baseline config folder must be a copy of the Engine config folder (core.json and libraries.json are required).", configDirectory);
        }

        if (!Directory.Exists(sampleRoot))
        {
            throw new DirectoryNotFoundException($"Sample root '{sampleRoot}' does not exist.");
        }

        // Config tokens resolve against this folder, never the workstation's real data folder.
        Environment.SetEnvironmentVariable("TUVIMA_DATA_DIR", dataDirectory);
        foreach (var path in new[] { configDirectory, dataDirectory })
        {
            RealMediaHarness.RequireSeparate(sampleRoot, path);
        }

        var catalogue = CatalogueFolders.Where(entry => Directory.Exists(Path.Combine(sampleRoot, entry.Folder))).ToArray();
        if (catalogue.Length == 0 && !ViewFolders.Any(folder => Directory.Exists(Path.Combine(sampleRoot, folder))))
        {
            throw new InvalidOperationException($"Sample root '{sampleRoot}' has none of the folders {string.Join(", ", CatalogueFolders.Select(e => e.Folder))}.");
        }

        var libraryRoot = Path.Combine(dataDirectory, "library");
        Directory.CreateDirectory(libraryRoot);

        // -- core.json: absolute data location, nothing written next to the samples.
        var corePath = Path.Combine(configDirectory, "core.json");
        var core = JsonNode.Parse(TuvimaDataPaths.ExpandConfigTokens(File.ReadAllText(corePath)))!.AsObject();
        core["library_root"] = libraryRoot;
        core["data_root"] = "";
        core["storage_policy"] = new JsonObject
        {
            ["mode"] = "Centralized",
            ["artwork_export"] = false,
            ["subtitle_export"] = false,
            ["metadata_sidecar_export"] = false,
            ["cleanup_managed_local_artwork"] = false,
            ["export_profile"] = new JsonObject
            {
                ["name"] = "baseline-read-only",
                ["artwork"] = false,
                ["preferred_subtitles"] = false,
                ["metadata_sidecars"] = false,
            },
        };
        var coreErrors = MediaEngine.Storage.Configuration.JsonConfigValidator.Validate(
            JsonSerializer.Deserialize<CoreConfiguration>(core.ToJsonString())!, "core.json");
        if (coreErrors.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", coreErrors));
        }

        // -- libraries.json: one read-only existing-library source per catalogue sample folder.
        var librariesPath = Path.Combine(configDirectory, "libraries.json");
        var libraries = JsonSerializer.Deserialize<LibrariesConfiguration>(TuvimaDataPaths.ExpandConfigTokens(File.ReadAllText(librariesPath)))!;
        var kept = new List<LibraryFolderConfig>();
        foreach (var (folder, category) in catalogue)
        {
            var library = FindOrCreateLibrary(libraries, configDirectory, category);
            library.Sources =
            [
                new LibrarySourceConfig
                {
                    Id = library.Sources.FirstOrDefault()?.Id ?? Guid.NewGuid().ToString(),
                    Path = Path.Combine(sampleRoot, folder),
                    ManagementMode = LibrarySourceManagementModes.ExistingLibrary,
                    AccessMode = LibrarySourceAccessModes.ReadOnly,
                    IncludeSubdirectories = true,
                },
            ];
            if (category is "Videos" or "YouTube")
            {
                library.YoutubeLookup = category == "YouTube";
            }

            library.PrimaryDestinationSourceId = null;
            library.AcceptedIntakeModes = [];
            library.OrganizationPolicy = new() { Mode = LibraryOrganizationModes.KeepOriginalFolders, WriteTags = false };
            kept.Add(library);
        }

        var vaultId = Guid.NewGuid().ToString();
        if (expanded)
        {
            kept.Add(new LibraryFolderConfig
            {
                Id = vaultId,
                Name = "Vault",
                Category = "Videos",
                Kind = LibraryKinds.Catalogued,
                Area = LibraryAreas.Watch,
                Presentation = LibraryPresentations.Catalogue,
                MetadataPolicy = LibraryMetadataPolicies.LocalOnly,
                MediaTypes = ["Videos"],
                YoutubeLookup = false,
                AcceptedIntakeModes = [],
                Sources = [new LibrarySourceConfig
                {
                    Id = Guid.NewGuid().ToString(),
                    Path = Path.Combine(sampleRoot, "vault"),
                    ManagementMode = LibrarySourceManagementModes.ExistingLibrary,
                    AccessMode = LibrarySourceAccessModes.ReadOnly,
                    IncludeSubdirectories = true,
                }],
            });
        }

        libraries.Libraries = kept;
        libraries.StorageLocations.RemoveAll(s => RealMediaHarness.Contains(sampleRoot, s.Path) || RealMediaHarness.Contains(s.Path, sampleRoot)
            || string.Equals(s.Id, "media", StringComparison.OrdinalIgnoreCase));
        libraries.StorageLocations.Insert(0, new() { Id = "media", Label = "Baseline data", Path = libraryRoot, AllowWrite = true });
        libraries.StorageLocations.Add(new() { Id = "baseline-samples", Label = "Baseline samples (read only)", Path = sampleRoot, AllowWrite = false });
        libraries.PersonalLibraryPolicy.AllowBrowserUpload = false;
        libraries.PersonalLibraryPolicy.AllowDragAndDrop = false;
        libraries.PersonalLibraryPolicy.AllowConnectedDeviceImport = false;
        libraries.PersonalLibraryPolicy.AllowMobileBackup = false;
        libraries.PersonalLibraryPolicy.AllowExistingFolderAttachment = true;
        var libraryErrors = MediaEngine.Storage.Configuration.JsonConfigValidator.Validate(libraries, "libraries.json");
        if (libraryErrors.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", libraryErrors));
        }

        RealMediaHarness.Save(librariesPath, libraries);
        File.WriteAllText(corePath, core.ToJsonString(RealMediaHarness.Json));
        HoldClockSchedules(configDirectory, libraryRoot);

        // -- Empty data store, first-run setup already accepted, View folders linked to the owner profile.
        var databasePath = Path.GetFullPath(TuvimaDataPathResolver.ResolveDatabasePath(configDirectory, null, null));
        if (File.Exists(databasePath))
        {
            throw new InvalidOperationException($"A data store already exists at '{databasePath}'; baseline runs start from an empty one.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        using var database = new DatabaseConnection(databasePath, new DataStoreStartupOptions { BackupDirectory = Path.Combine(configDirectory, "backups") });
        database.InitializeSchema();
        database.RunStartupChecks();
        var ownerProfile = Guid.Parse("00000000-0000-0000-0000-000000000001");
        AcceptFirstRunSetup(database, ownerProfile);

        var linkedView = new List<string>();
        if (expanded)
        {
            // Classify these synthetic clips before watchers start. No profile is granted access.
            var now = DateTimeOffset.UtcNow;
            await new VaultLibraryRepository(database).AddAsync(new(vaultId, VaultLookupSources.None, null, now, null, now, now));
        }

        var folders = expanded ? ViewFolders.Append("documents") : ViewFolders;
        var viewFolders = folders.Where(folder => Directory.Exists(Path.Combine(sampleRoot, folder))).ToArray();
        if (viewFolders.Length > 0)
        {
            var storage = new ViewStorageService(
                new ConfigurationDirectoryLoader(configDirectory),
                new ViewPersonalSpaceRepository(database),
                new ViewSharedLibraryRepository(database));
            var space = await storage.EnsurePersonalSpaceAsync(ownerProfile).ConfigureAwait(false);
            foreach (var folder in viewFolders)
            {
                var kind = folder switch
                {
                    "personal_videos" => ViewContentKinds.PersonalVideos,
                    "documents" => ViewContentKinds.Documents,
                    _ => ViewContentKinds.Photos,
                };
                var source = await storage.AddLinkedSourceAsync(space, folder, Path.Combine(sampleRoot, folder), true,
                    contentKind: kind).ConfigureAwait(false);
                if (source.IncludeInTimeline != (kind != ViewContentKinds.Documents))
                {
                    await storage.UpdateSourceAsync(space, source with { IncludeInTimeline = kind != ViewContentKinds.Documents }).ConfigureAwait(false);
                }

                linkedView.Add(folder);
            }
        }

        var runInfo = new JsonObject
        {
            ["sample_root"] = sampleRoot,
            ["catalogue_folders"] = new JsonArray(catalogue.Select(entry => (JsonNode?)entry.Folder).ToArray()),
            ["view_folders"] = new JsonArray(linkedView.Select(folder => (JsonNode?)folder).ToArray()),
            ["prepared_at"] = DateTimeOffset.UtcNow.ToString("O"),
        };
        File.WriteAllText(RunInfoPathFor(configDirectory), runInfo.ToJsonString(RealMediaHarness.Json));
        Console.WriteLine($"Baseline prepared: {catalogue.Length} catalogue libraries, {linkedView.Count} View folders, data store {databasePath}.");
    }

    private static void AcceptFirstRunSetup(DatabaseConnection database, Guid administratorProfileId)
    {
        using var connection = database.CreateConnection();
        var now = DateTimeOffset.UtcNow.ToString("O");
        connection.Execute("""
            UPDATE onboarding_steps SET status = 'passed', detail = 'Ingestion baseline run.',
                completed_at = @now, updated_at = @now WHERE workflow_version = 1;
            UPDATE onboarding_workflows SET state = 'complete', current_step = 'done',
                administrator_profile_id = @administrator, completed_at = @now, updated_at = @now,
                revision = revision + 1 WHERE workflow_version = 1;
            """, new { now, administrator = GuidSql.ToBlob(administratorProfileId) });
    }

    /// <summary>How far after the run starts the held schedules next fire: well past any run, and inside the longest
    /// wait a scheduled task can sleep for (Task.Delay tops out at about 49.7 days; a later time stops the Engine).</summary>
    public static readonly TimeSpan HeldScheduleOffset = TimeSpan.FromDays(30);

    /// <summary>A one-off cron time <see cref="HeldScheduleOffset"/> after <paramref name="now"/>, in local time.</summary>
    public static string HeldScheduleFrom(DateTimeOffset now)
    {
        var at = now.ToLocalTime().Add(HeldScheduleOffset);
        return $"{at.Minute} {at.Hour} {at.Day} {at.Month} *";
    }

    /// <summary>
    /// The Local AI plugin jobs that fire at night, with the job key to hold. The every-15-minutes description insights
    /// job does not depend on the time of day, so it stays as it is (only the vibe tags job on the same plugin is held).
    /// </summary>
    private static readonly (string PluginId, string JobKey)[] HeldAiPluginJobs =
    [
        (AiFeaturePluginIds.SeriesOrder, SeriesOrderPlugin.JobKey),
        (AiFeaturePluginIds.DescriptionInsights, DescriptionInsightsPlugin.VibeJobKey),
    ];

    private static readonly JsonSerializerOptions PluginConfigJson = new() { WriteIndented = true };

    /// <summary>
    /// Holds the clock-scheduled tasks for the run: in the copied <c>maintenance.json</c> every schedule moves to one time
    /// 30 days after the run starts (<see cref="HeldScheduleFrom"/>) and the off-hours retag and storage sweeps are switched
    /// off; in the run's own plugin settings the nightly Local AI jobs (series order, and the vibe tags job of description insights) are held the same way, still
    /// switched off like every plugin. A run that crosses the night (02:00 to 06:00) then gives the same result as one that
    /// does not, with the Local AI plugins off or switched on.
    /// </summary>
    public static void HoldClockSchedules(string configDirectory, string libraryRoot, DateTimeOffset? now = null)
    {
        var held = HeldScheduleFrom(now ?? DateTimeOffset.Now);
        HoldMaintenanceSchedules(configDirectory, held);
        HoldAiPluginSchedules(libraryRoot, held);
    }

    private static void HoldAiPluginSchedules(string libraryRoot, string held)
    {
        var directory = Path.Combine(libraryRoot, ".data", "plugin-config");
        Directory.CreateDirectory(directory);
        foreach (var (pluginId, jobKey) in HeldAiPluginJobs)
        {
            var config = new PluginUserConfiguration
            {
                PluginId = pluginId,
                Enabled = false,
                Schedules = new Dictionary<string, string>(StringComparer.Ordinal) { [jobKey] = held },
            };
            File.WriteAllText(Path.Combine(directory, $"{pluginId}.json"), JsonSerializer.Serialize(config, PluginConfigJson));
        }
    }

    private static void HoldMaintenanceSchedules(string configDirectory, string held)
    {
        var path = Path.Combine(configDirectory, "maintenance.json");
        if (!File.Exists(path))
        {
            return;
        }

        var maintenance = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if (maintenance["schedules"] is JsonObject schedules)
        {
            foreach (var key in schedules.Select(pair => pair.Key).ToList())
            {
                schedules[key] = held;
            }
        }

        foreach (var sweep in new[] { "retag_sweep", "storage_maintenance" })
        {
            if (maintenance[sweep] is JsonObject section)
            {
                section["enabled"] = false;
            }
        }

        File.WriteAllText(path, maintenance.ToJsonString(RealMediaHarness.Json));
    }
}
