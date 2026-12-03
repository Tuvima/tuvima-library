using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using MediaEngine.Application.Diagnostics;
using MediaEngine.Application.Plugins.Declarative;
using MediaEngine.Application.Plugins.Sandbox;
using MediaEngine.Application.Plugins.Service;
using MediaEngine.Application.Plugins.Sources;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Plugins;
using MediaEngine.Storage.Configuration;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Plugins;

public sealed class PluginCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly JsonDocumentOptions JsonDocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new(JsonOptions)
    {
        WriteIndented = true,
    };

    private readonly IReadOnlyList<ITuvimaPlugin> _builtInPlugins;
    private readonly PluginSettingsService _settingsService;
    private readonly IPluginApprovalCheck _approvals;
    private readonly IConfigurationLoader _configurationLoader;
    private readonly ILogger<PluginCatalog> _logger;
    private readonly string _pluginRoot;
    private readonly string _installRecordRoot;
    private readonly string _stagingRoot;
    private readonly string _libraryVersion;
    private readonly string _platform;
    private readonly PluginBlocklist? _blocklist;
    private readonly PluginMetadataSourceFiles? _sourceFiles;
    private readonly object _lock = new();
    private List<PluginRegistration> _registrations = [];
    private bool _loaded;

    /// <summary>
    /// Raised with the plugin id after a plugin is switched on or off. The plugin host services clear what they remember
    /// about the plugin (limit stops, pauses), which is how a plugin stopped for going over a limit starts again.
    /// </summary>
    public event Action<string>? EnabledChanged;

    /// <summary>Raised after the catalog is read again (a plugin switched on or off, installed, removed or changed), so what is drawn from the plugins' kinds can refresh.</summary>
    public event Action? Changed;

    public PluginCatalog(
        IEnumerable<ITuvimaPlugin> builtInPlugins,
        PluginSettingsService settingsService,
        IConfigurationLoader configurationLoader,
        IPluginApprovalCheck approvals,
        ILogger<PluginCatalog> logger,
        PluginBlocklist? blocklist = null,
        PluginMetadataSourceFiles? sourceFiles = null)
        : this(builtInPlugins, settingsService, configurationLoader, approvals, logger, LibraryVersion.Current, PluginCompatibility.CurrentRid, blocklist, sourceFiles)
    {
    }

    // Internal so the app's service container (which only sees public constructors) keeps using the one above;
    // tests pass any Library version and platform to exercise the compatibility checks.
    internal PluginCatalog(
        IEnumerable<ITuvimaPlugin> builtInPlugins,
        PluginSettingsService settingsService,
        IConfigurationLoader configurationLoader,
        IPluginApprovalCheck approvals,
        ILogger<PluginCatalog> logger,
        string libraryVersion,
        string platform,
        PluginBlocklist? blocklist = null,
        PluginMetadataSourceFiles? sourceFiles = null)
    {
        _sourceFiles = sourceFiles;
        _blocklist = blocklist;
        if (blocklist is not null)
        {
            blocklist.Changed += Reload;
        }

        _builtInPlugins = builtInPlugins.ToList();
        _settingsService = settingsService;
        _approvals = approvals;
        _configurationLoader = configurationLoader;
        _logger = logger;
        _libraryVersion = libraryVersion;
        _platform = platform;

        var core = configurationLoader.LoadCore();
        var root = string.IsNullOrWhiteSpace(core.LibraryRoot)
            ? Path.GetFullPath(".data")
            : Path.Combine(core.LibraryRoot, ".data");
        _pluginRoot = Path.Combine(root, "plugins");
        _installRecordRoot = Path.Combine(root, "plugin-installs");
        _stagingRoot = Path.Combine(root, "plugin-staging");
        InstallRecords = new PluginInstallRecords(_installRecordRoot, _pluginRoot);
    }

    /// <summary>What the Library remembers about plugins it installed from the directory (their trust level and the manifest it checked).</summary>
    public PluginInstallRecords InstallRecords { get; }

    /// <summary>The folder installed plugins live in.</summary>
    public string PluginRoot => _pluginRoot;

    /// <summary>Where a package is unpacked and checked before it is moved into the plugins folder. Never scanned for plugins.</summary>
    public string StagingRoot => _stagingRoot;

    /// <summary>
    /// What would have no source if this plugin were removed: each thing it provides (other than its own housekeeping)
    /// that no other switched-on plugin provides too. Empty when nothing depends on it or it is switched off.
    /// </summary>
    public IReadOnlyList<string> DescribeRemovalImpact(string pluginId)
    {
        var registration = Get(pluginId)
            ?? throw new InvalidOperationException($"Plugin '{pluginId}' is not registered.");
        if (!registration.Enabled)
        {
            return [];
        }

        var others = List()
            .Where(other => other.Enabled && !string.Equals(other.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase))
            .SelectMany(other => other.Manifest.Capabilities.Select(capability => capability.Kind))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return registration.Manifest.Capabilities
            .Where(capability => !string.IsNullOrWhiteSpace(capability.Kind) && !HousekeepingKinds.Contains(capability.Kind) && !others.Contains(capability.Kind))
            .Select(capability => string.IsNullOrWhiteSpace(capability.Name) ? capability.Kind : capability.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => $"{name} would have no source.")
            .ToList();
    }

    private static readonly HashSet<string> HousekeepingKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        PluginCapabilityKinds.HealthCheckKind,
        PluginCapabilityKinds.ScheduledJobKind,
        PluginCapabilityKinds.EventSubscriberKind,
        PluginCapabilityKinds.BackgroundServiceKind,
    };

    public IReadOnlyList<PluginRegistration> List()
    {
        EnsureLoaded();
        lock (_lock)
        {
            return _registrations.ToList();
        }
    }

    public PluginRegistration? Get(string pluginId)
    {
        EnsureLoaded();
        lock (_lock)
        {
            return _registrations.FirstOrDefault(p => string.Equals(p.Manifest.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void SetEnabled(string pluginId, bool enabled)
    {
        var registration = Get(pluginId)
            ?? throw new InvalidOperationException($"Plugin '{pluginId}' is not registered.");

        // Switching off always works; switching on needs a plugin that loaded and fits this Library and machine.
        if (enabled && !registration.Compatibility.IsCompatible)
        {
            throw new PluginCannotBeEnabledException(
                registration.Manifest.Id,
                registration.Compatibility.Problem ?? "This plugin cannot be switched on.");
        }

        _settingsService.SetEnabled(registration.Manifest, enabled);
        Reload();
        EnabledChanged?.Invoke(registration.Manifest.Id);
    }

    public void SaveSettings(string pluginId, Dictionary<string, JsonElement> settings)
    {
        var registration = Get(pluginId)
            ?? throw new InvalidOperationException($"Plugin '{pluginId}' is not registered.");
        ValidateSettings(registration, settings);
        var config = _settingsService.Load(registration.Manifest);
        config.Settings = settings;
        _settingsService.Save(config);
        Reload();
    }

    public string GetManifestJson(string pluginId)
    {
        var registration = Get(pluginId)
            ?? throw new InvalidOperationException($"Plugin '{pluginId}' is not registered.");

        if (registration.IsBuiltIn || string.IsNullOrWhiteSpace(registration.ManifestPath))
        {
            throw new InvalidOperationException("Built-in plugin manifests are compiled into the application.");
        }

        return File.ReadAllText(registration.ManifestPath);
    }

    public void SaveManifestJson(string pluginId, string json)
    {
        var registration = Get(pluginId)
            ?? throw new InvalidOperationException($"Plugin '{pluginId}' is not registered.");

        if (registration.IsBuiltIn || string.IsNullOrWhiteSpace(registration.ManifestPath))
        {
            throw new InvalidOperationException("Built-in plugin manifests are compiled into the application.");
        }

        using var document = JsonDocument.Parse(json, JsonDocumentOptions);
        var manifest = document.Deserialize<PluginManifest>(JsonOptions)
            ?? throw new InvalidOperationException("Plugin manifest JSON is empty.");

        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            throw new InvalidOperationException("Plugin manifest must include an id.");
        }

        if (!string.Equals(manifest.Id, registration.Manifest.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Changing a plugin id from the JSON editor is not supported.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly) || string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            throw new InvalidOperationException("Plugin manifest must include entry_assembly and entry_type.");
        }

        File.WriteAllText(registration.ManifestPath, JsonSerializer.Serialize(manifest, WriteJsonOptions));
        Reload();
    }

    public void DeletePlugin(string pluginId)
    {
        var registration = Get(pluginId)
            ?? throw new InvalidOperationException($"Plugin '{pluginId}' is not registered.");

        if (registration.IsBuiltIn || string.IsNullOrWhiteSpace(registration.ManifestPath))
        {
            throw new InvalidOperationException("Built-in plugins cannot be deleted.");
        }

        var pluginDirectory = Path.GetFullPath(Path.GetDirectoryName(registration.ManifestPath)!);
        var pluginRoot = Path.GetFullPath(_pluginRoot);
        var normalizedRoot = pluginRoot.EndsWith(Path.DirectorySeparatorChar)
            ? pluginRoot
            : pluginRoot + Path.DirectorySeparatorChar;

        if (!pluginDirectory.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Plugin directory is outside the configured plugin root.");
        }

        Directory.Delete(pluginDirectory, recursive: true);
        InstallRecords.Delete(registration.Manifest.Id);
        _settingsService.Delete(registration.Manifest.Id);
        Reload();
    }

    public IReadOnlyList<IPlaybackSegmentDetector> GetEnabledSegmentDetectors()
    {
        EnsureLoaded();
        lock (_lock)
        {
            return _registrations
                .Where(r => r.Enabled && r.LoadError is null)
                .SelectMany(r => r.Capabilities.OfType<IPlaybackSegmentDetector>())
                .ToList();
        }
    }

    public void Reload()
    {
        lock (_lock)
        {
            _loaded = false;
            _registrations = [];
        }
        EnsureLoaded();

        // Metadata sources supplied by switched-on JSON plugins live in the providers folder; keep it in step.
        _sourceFiles?.Reconcile(List());
        Changed?.Invoke();
    }

    private void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_loaded)
            {
                return;
            }

            var registrations = new List<PluginRegistration>();
            foreach (var plugin in _builtInPlugins)
            {
                registrations.Add(BuildRegistration(plugin, plugin.Manifest, isBuiltIn: true, loadError: null, manifestPath: null));
            }

            registrations.AddRange(LoadFilePlugins());
            _registrations = RefuseDependencyCycles(RefuseCollidingLibraryKinds(registrations
                .GroupBy(r => r.Manifest.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(r => r.Manifest.Name)
                .ToList()));
            _loaded = true;
        }
    }

    /// <summary>
    /// Plugins that need each other in a circle can never be started in a sensible order, so they are refused when the catalogue loads
    /// (Plugin architecture spec C22), with a plain sentence that shows on the Plugins page.
    /// </summary>
    private List<PluginRegistration> RefuseDependencyCycles(List<PluginRegistration> registrations)
    {
        var cycles = PluginDependencyGraph.FindCycles(registrations);
        return cycles.Count == 0
            ? registrations
            : [.. registrations.Select(r => cycles.TryGetValue(r.Manifest.Id, out var problem)
                ? CreateRegistration(r.Manifest, _settingsService.Load(r.Manifest), r.IsBuiltIn, [], problem, null, r.ManifestPath)
                : r)];
    }

    /// <summary>The plugins in an order where each comes after the plugins it needs, so none starts before what it needs.</summary>
    public IReadOnlyList<PluginRegistration> ListInStartOrder() => PluginDependencyGraph.StartOrder(List());

    /// <summary>"Waiting for X" when a plugin this one requires is off, missing or at the wrong version; null when nothing holds it up.</summary>
    public string? WaitingFor(string pluginId) =>
        Get(pluginId) is { } registration ? PluginDependencyGraph.WaitingFor(registration, List()) : null;

    /// <summary>
    /// A library kind's key must be one nothing else uses: not a kind that ships with the Library and not a kind of another plugin.
    /// A plugin whose kind collides is refused with a plain sentence that shows on the Plugins page. Switched-on plugins keep their
    /// keys first, so switching one on never takes a key from another plugin that is already running; a switched-off plugin
    /// that would collide is refused too, so it cannot be switched on over a running one.
    /// </summary>
    private List<PluginRegistration> RefuseCollidingLibraryKinds(List<PluginRegistration> registrations)
    {
        if (!registrations.Any(r => r.Capabilities.OfType<DeclarativeLibraryKindCapability>().Any()))
        {
            return registrations;
        }

        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var kind in _configurationLoader.LoadLibraryKinds().Kinds)
            {
                taken[kind.Key] = "the Library";
            }
        }
        catch (Exception ex) when (ex is IOException or ConfigValidationException or JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "The Library's own kinds could not be read, so plugin library kinds were not checked against them");
        }

        var refused = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var registration in registrations.Where(r => r.LoadError is null).OrderByDescending(r => r.Enabled))
        {
            var keys = registration.Capabilities.OfType<DeclarativeLibraryKindCapability>().Select(c => c.LibraryKind.Kind.Key).ToList();
            var clash = keys.FirstOrDefault(taken.ContainsKey);
            if (clash is not null)
            {
                var owner = taken[clash] == "the Library" ? "a kind that ships with the Library" : $"the plugin \"{taken[clash]}\"";
                refused[registration.Manifest.Id] = $"This plugin adds the library kind \"{clash}\", but {owner} already uses that key. Rename the key in the plugin's library_kinds.";
            }
            else if (registration.Enabled)
            {
                foreach (var key in keys)
                {
                    taken[key] = registration.Manifest.Name;
                }
            }
        }

        return refused.Count == 0
            ? registrations
            : [.. registrations.Select(r => refused.TryGetValue(r.Manifest.Id, out var problem)
                ? CreateRegistration(r.Manifest, _settingsService.Load(r.Manifest), r.IsBuiltIn, [], problem, null, r.ManifestPath)
                : r)];
    }

    /// <summary>What a plugin's library kinds may refer to outside the plugin; null when the manifest adds no kinds or the Library's own lists cannot be read.</summary>
    private LibraryKindKnowledge? KnowledgeFor(PluginManifest manifest)
    {
        if (manifest.Declarative is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("library_kinds", out _))
        {
            return null;
        }

        try
        {
            var providers = _configurationLoader.LoadAllProviders().Where(p => p.PluginId is null).Select(p => p.Name);
            var templates = _configurationLoader.LoadCore().OrganizationTemplates.Keys;
            return new LibraryKindKnowledge(
                new HashSet<string>(providers, StringComparer.Ordinal),
                new HashSet<string>(templates, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or ConfigValidationException or JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "The Library's metadata sources and naming templates could not be read, so the library kinds of plugin {PluginId} were not checked against them", manifest.Id);
            return null;
        }
    }

    private PluginRegistration BuildRegistration(
        ITuvimaPlugin plugin,
        PluginManifest manifest,
        bool isBuiltIn,
        string? loadError,
        string? manifestPath)
    {
        var config = _settingsService.Load(manifest);
        IReadOnlyList<IPluginCapability> capabilities = [];
        var unknownPermission = manifest.Permissions.FirstOrDefault(permission =>
            !PluginPermissionIds.All.Contains(permission));
        if (unknownPermission is not null)
        {
            loadError = $"Plugin manifest declares unknown permission '{unknownPermission}'.";
        }

        loadError ??= PluginCompatibility.ValidateManifest(manifest);

        if (loadError is null)
        {
            try { capabilities = plugin.CreateCapabilities(); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Plugin {PluginId} failed to create capabilities", manifest.Id);
                loadError = ex.Message;
            }

            loadError ??= PluginHostCapabilityRules.Validate(capabilities);
        }

        var settingsSchema = ResolveSettingsSchema(manifest, capabilities);
        return CreateRegistration(manifest, config, isBuiltIn, capabilities, loadError, settingsSchema, manifestPath);
    }

    /// <summary>
    /// Builds the registration and works out whether the plugin fits this Library and machine. The saved
    /// on/off flag is only reported as on when the plugin is also compatible and an administrator has approved its
    /// current statement (what it may do and where its data goes); the saved file is never rewritten. A plugin that was
    /// switched on but whose statement is no longer covered (a changed manifest, one edited on disk) is loaded but not
    /// running, and is flagged <see cref="PluginRegistration.NeedsApproval"/> until it is switched on again.
    /// </summary>
    private PluginRegistration CreateRegistration(
        PluginManifest manifest,
        PluginUserConfiguration config,
        bool isBuiltIn,
        IReadOnlyList<IPluginCapability> capabilities,
        string? loadError,
        JsonElement? settingsSchema,
        string? manifestPath)
    {
        var compatibility = PluginCompatibility.Evaluate(manifest, _libraryVersion, _platform, loadError);

        // A plugin Tuvima has pulled is switched off with the reason showing, and cannot be switched back on.
        if (!isBuiltIn && _blocklist?.Find(manifest.Id, manifest.Version) is { } block)
        {
            compatibility = PluginCompatibilityResult.Incompatible(
                string.IsNullOrWhiteSpace(block.Reason)
                    ? "Blocked: this plugin has been removed from the plugin directory."
                    : $"Blocked: {block.Reason}");
        }

        // Trust is decided here, never read from the manifest. Anything in the plugins folder is a sideloaded
        // (private) plugin, even if it says it is official, unless the Library's own install record (written only after
        // the package's checksum and, for checked plugins, signature were verified) vouches for exactly this manifest.
        var trust = isBuiltIn ? PluginTrustLevel.Official : InstallRecords.TrustFor(manifest, manifestPath);

        var switchedOn = config.Enabled && compatibility.IsCompatible;
        var approved = !switchedOn || _approvals.IsCovered(manifest, trust);
        if (!approved)
        {
            _logger.LogWarning("Plugin {PluginId} is switched on but needs approval again: what it may do has changed", manifest.Id);
        }

        return new PluginRegistration(
            manifest,
            switchedOn && approved,
            isBuiltIn,
            capabilities,
            config.Settings,
            loadError,
            settingsSchema,
            manifestPath,
            trust,
            compatibility,
            NeedsApproval: switchedOn && !approved,
            Schedules: config.Schedules);
    }

    private PluginRegistration LoadFailure(PluginManifest? manifest, string message, string manifestPath) =>
        CreateRegistration(
            manifest ?? new PluginManifest { Id = Path.GetFileName(Path.GetDirectoryName(manifestPath)) ?? "unknown", Name = "Invalid plugin" },
            new PluginUserConfiguration(),
            isBuiltIn: false,
            capabilities: [],
            loadError: message,
            settingsSchema: null,
            manifestPath: manifestPath);

    private JsonElement? ResolveSettingsSchema(
        PluginManifest manifest,
        IReadOnlyList<IPluginCapability> capabilities)
    {
        if (manifest.SettingsSchema is { } manifestSchema && IsConcreteJson(manifestSchema))
        {
            return manifestSchema.Clone();
        }

        foreach (var provider in capabilities.OfType<IPluginSettingsSchemaProvider>())
        {
            try
            {
                var schema = provider.GetSettingsSchema();
                if (IsConcreteJson(schema))
                {
                    return schema.Clone();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Plugin {PluginId} failed to provide a settings schema", manifest.Id);
            }
        }

        return null;
    }

    private static bool IsConcreteJson(JsonElement element) =>
        element.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null;

    private static void ValidateSettings(PluginRegistration registration, IReadOnlyDictionary<string, JsonElement> settings)
    {
        if (registration.SettingsSchema is not { } schema || schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var properties = TryGetPropertyObject(schema, "properties");
        if (properties is null)
        {
            return;
        }

        var required = ReadStringArray(schema, "required");
        foreach (var key in required)
        {
            if (!settings.ContainsKey(key))
            {
                throw new InvalidOperationException($"Plugin setting '{key}' is required.");
            }
        }

        foreach (var (key, value) in settings)
        {
            if (!properties.Value.TryGetProperty(key, out var definition) || definition.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            ValidateSettingValue(key, value, definition);
        }
    }

    private static void ValidateSettingValue(string key, JsonElement value, JsonElement definition)
    {
        var expectedType = ReadString(definition, "type");
        if (!string.IsNullOrWhiteSpace(expectedType) && !SettingTypeMatches(expectedType, value))
        {
            throw new InvalidOperationException($"Plugin setting '{key}' must be {expectedType}.");
        }

        var allowedValues = ReadEnumValues(definition);
        if (allowedValues.Count > 0 && !allowedValues.Contains(ScalarSettingValue(value), StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Plugin setting '{key}' is not one of the allowed values.");
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var numeric))
        {
            if (TryReadDouble(definition, "minimum", out var min) && numeric < min)
            {
                throw new InvalidOperationException($"Plugin setting '{key}' must be at least {min}.");
            }

            if (TryReadDouble(definition, "maximum", out var max) && numeric > max)
            {
                throw new InvalidOperationException($"Plugin setting '{key}' must be at most {max}.");
            }
        }
    }

    private static JsonElement? TryGetPropertyObject(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Object
            ? property
            : null;

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return property.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToList();
    }

    private static IReadOnlyList<string> ReadEnumValues(JsonElement definition)
    {
        if (!definition.TryGetProperty("enum", out var property) || property.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return property.EnumerateArray()
            .Select(ScalarSettingValue)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();
    }

    private static bool TryReadDouble(JsonElement element, string propertyName, out double value)
    {
        if (element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetDouble(out value);
        }

        value = default;
        return false;
    }

    private static bool SettingTypeMatches(string expectedType, JsonElement value)
    {
        return expectedType.ToLowerInvariant() switch
        {
            "boolean" or "bool" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "integer" or "int" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "number" => value.ValueKind == JsonValueKind.Number,
            "string" => value.ValueKind == JsonValueKind.String,
            "array" => value.ValueKind == JsonValueKind.Array,
            "object" => value.ValueKind == JsonValueKind.Object,
            _ => true,
        };
    }

    private static string ScalarSettingValue(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.GetRawText(),
        };

    private IEnumerable<PluginRegistration> LoadFilePlugins()
    {
        var results = new List<PluginRegistration>();
        if (!Directory.Exists(_pluginRoot))
        {
            return results;
        }

        foreach (var manifestPath in Directory.EnumerateFiles(_pluginRoot, "plugin.json", SearchOption.AllDirectories))
        {
            PluginManifest? manifest = null;
            try
            {
                manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath), JsonOptions);
                if (manifest is not null && PluginCompatibility.ValidateManifest(manifest) is { } invalidManifest)
                {
                    results.Add(LoadFailure(manifest, invalidManifest, manifestPath));
                    continue;
                }

                if (manifest is not null && manifest.Kind == PluginKind.Declarative)
                {
                    // A plugin that is only JSON: no code is loaded; the Library reads the description and checks it.
                    var (declarative, problem) = DeclarativePlugin.TryCreate(manifest, KnowledgeFor(manifest));
                    results.Add(declarative is null
                        ? LoadFailure(manifest, problem ?? "The plugin description could not be read.", manifestPath)
                        : BuildRegistration(declarative, manifest, isBuiltIn: false, loadError: null, manifestPath: manifestPath));
                    continue;
                }

                if (manifest is not null && manifest.Kind == PluginKind.Service)
                {
                    // A separate program: nothing of it is loaded here. The host starts it when the plugin is switched on.
                    var (program, problem) = ServicePlugin.TryCreate(manifest, Path.GetDirectoryName(Path.GetFullPath(manifestPath)));
                    results.Add(program is null
                        ? LoadFailure(manifest, problem ?? "The plugin description could not be read.", manifestPath)
                        : BuildRegistration(program, manifest, isBuiltIn: false, loadError: null, manifestPath: manifestPath));
                    continue;
                }

                if (manifest is not null && manifest.Kind == PluginKind.Sandboxed)
                {
                    // WebAssembly: the module is read when a job runs, inside a sandbox with limits.
                    var (sandboxed, problem) = SandboxPlugin.TryCreate(manifest, Path.GetDirectoryName(Path.GetFullPath(manifestPath)));
                    results.Add(sandboxed is null
                        ? LoadFailure(manifest, problem ?? "The plugin description could not be read.", manifestPath)
                        : BuildRegistration(sandboxed, manifest, isBuiltIn: false, loadError: null, manifestPath: manifestPath));
                    continue;
                }

                if (manifest is not null && manifest.Kind != PluginKind.Official)
                {
                    // Not an error: the manifest is fine, this version of the Library just cannot run this kind yet.
                    // No code is loaded; the compatibility check reports why it cannot be switched on.
                    results.Add(CreateRegistration(
                        manifest,
                        _settingsService.Load(manifest),
                        isBuiltIn: false,
                        capabilities: [],
                        loadError: null,
                        settingsSchema: null,
                        manifestPath: manifestPath));
                    continue;
                }

                if (manifest is null || string.IsNullOrWhiteSpace(manifest.EntryAssembly) || string.IsNullOrWhiteSpace(manifest.EntryType))
                {
                    results.Add(LoadFailure(manifest, "Plugin manifest must include entry_assembly and entry_type.", manifestPath));
                    continue;
                }

                var pluginDirectory = Path.GetFullPath(Path.GetDirectoryName(manifestPath)!);
                var assemblyPath = Path.GetFullPath(Path.Combine(pluginDirectory, manifest.EntryAssembly));
                var normalizedPluginDirectory = pluginDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!assemblyPath.StartsWith(normalizedPluginDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(LoadFailure(manifest, "Entry assembly is outside the plugin directory.", manifestPath));
                    continue;
                }
                if (!File.Exists(assemblyPath))
                {
                    results.Add(LoadFailure(manifest, "Entry assembly was not found.", manifestPath));
                    continue;
                }

                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
                var type = assembly.GetType(manifest.EntryType, throwOnError: false);
                if (type is null || !typeof(ITuvimaPlugin).IsAssignableFrom(type))
                {
                    results.Add(LoadFailure(manifest, "Entry type does not implement ITuvimaPlugin.", manifestPath));
                    continue;
                }

                var plugin = (ITuvimaPlugin?)Activator.CreateInstance(type);
                results.Add(plugin is null
                    ? LoadFailure(manifest, "Entry type could not be constructed.", manifestPath)
                    : BuildRegistration(plugin, manifest, isBuiltIn: false, loadError: null, manifestPath: manifestPath));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load plugin manifest {ManifestPath}", manifestPath);
                results.Add(LoadFailure(manifest, ex.Message, manifestPath));
            }
        }

        return results;
    }
}

public sealed record PluginRegistration(
    PluginManifest Manifest,
    bool Enabled,
    bool IsBuiltIn,
    IReadOnlyList<IPluginCapability> Capabilities,
    IReadOnlyDictionary<string, JsonElement> Settings,
    string? LoadError,
    JsonElement? SettingsSchema,
    string? ManifestPath,
    PluginTrustLevel Trust,
    PluginCompatibilityResult Compatibility,
    bool NeedsApproval = false,
    IReadOnlyDictionary<string, string>? Schedules = null);

/// <summary>Switching a plugin on was refused; <see cref="Exception.Message"/> is the plain-English reason.</summary>
public sealed class PluginCannotBeEnabledException(string pluginId, string problem) : InvalidOperationException(problem)
{
    public string PluginId { get; } = pluginId;
}

