using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Api.Services.Plugins.Sources;
using MediaEngine.Application.Plugins;
using MediaEngine.Application.Plugins.Files;
using MediaEngine.Plugins;

namespace MediaEngine.Api.Services.Plugins.Files;

/// <summary>Reads the shipped provider files embedded in the Engine and shipped manifests from the <c>shipped-plugins/{id}/plugin.json</c> folder in the install folder.</summary>
public sealed class ShippedPluginFiles(string? manifestRoot = null) : IShippedPluginFiles
{
    private readonly string _manifestRoot = manifestRoot ?? Path.Combine(AppContext.BaseDirectory, "shipped-plugins");

    public string? ReadSourceFile(string fileName) =>
        string.IsNullOrWhiteSpace(fileName) || fileName.AsSpan().IndexOfAny('/', '\\') >= 0 ? null : ShippedProviderFiles.ReadText(fileName);

    public IReadOnlyList<string> SourceFileNames() => ShippedProviderFiles.FileNames();

    public IReadOnlyList<string> ManifestPluginIds()
    {
        try
        {
            return Directory.Exists(_manifestRoot)
                ? Directory.EnumerateDirectories(_manifestRoot)
                    .Select(Path.GetFileName)
                    .OfType<string>()
                    .Where(id => PluginPackageRules.IsSafeId(id) && File.Exists(Path.Combine(_manifestRoot, id, "plugin.json")))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The shipped folder cannot be listed, so no manifest is offered for restoring.
            _ = ex;
            return [];
        }
    }

    public string? ReadManifest(string pluginId)
    {
        if (!PluginPackageRules.IsSafeId(pluginId))
        {
            return null;
        }

        var path = Path.Combine(_manifestRoot, pluginId, "plugin.json");
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The shipped copy is unreadable; the plugin then simply has none to compare with.
            _ = ex;
            return null;
        }
    }
}
