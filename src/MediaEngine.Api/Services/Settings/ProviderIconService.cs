using ProviderIconPathResponse = MediaEngine.Contracts.Settings.ProviderIconPathResponse;

namespace MediaEngine.Api.Services.Settings;

/// <summary>
/// A file the person chose as a provider's icon, read from the request by the connection point: its name, its size and how to copy it.
/// </summary>
internal sealed record ProviderIconUpload(string FileName, long Length, Func<Stream, Task> CopyToAsync);

/// <summary>An icon on disk and the kind of picture it is.</summary>
internal sealed record ProviderIconFile(string Path, string ContentType);

/// <summary>The icon a person uploads for a provider (SVG, PNG or JPG, at most 256 KB): checking it, keeping one per provider, and finding it again.</summary>
internal sealed class ProviderIconService(IConfiguration config)
{
    public async Task<SettingsOutcome<ProviderIconPathResponse>> SaveAsync(string name, ProviderIconUpload? file)
    {
        if (file is null || file.Length == 0)
        {
            return SettingsOutcome.BadRequest("No file uploaded.");
        }

        if (file.Length > 256 * 1024)
        {
            return SettingsOutcome.BadRequest("Icon must be 256 KB or smaller.");
        }

        var ext = Path.GetExtension(file.FileName)?.ToLowerInvariant();
        if (ext is not ".svg" and not ".png" and not ".jpg" and not ".jpeg")
        {
            return SettingsOutcome.BadRequest("Allowed formats: SVG, PNG, JPG.");
        }

        var configDir = config["MediaEngine:ConfigDirectory"] ?? "config";
        var iconsDir = Path.Combine(configDir, "icons");
        Directory.CreateDirectory(iconsDir);

        // Remove any existing icon for this provider.
        foreach (var existing in Directory.EnumerateFiles(iconsDir, $"{name}.*"))
        {
            File.Delete(existing);
        }

        var filePath = Path.Combine(iconsDir, $"{name}{ext}");
        await using var stream = File.Create(filePath);
        await file.CopyToAsync(stream);

        return new ProviderIconPathResponse($"/settings/providers/{name}/icon");
    }

    public SettingsOutcome<ProviderIconFile> Find(string name)
    {
        var configDir = config["MediaEngine:ConfigDirectory"] ?? "config";
        var iconsDir = Path.Combine(configDir, "icons");

        if (!Directory.Exists(iconsDir))
        {
            return SettingsOutcome.NotFound($"No icon has been uploaded for provider '{name}'.");
        }

        var match = Directory.EnumerateFiles(iconsDir, $"{name}.*").FirstOrDefault();
        if (match is null)
        {
            return SettingsOutcome.NotFound($"No icon has been uploaded for provider '{name}'.");
        }

        var ext = Path.GetExtension(match).ToLowerInvariant();
        var contentType = ext switch
        {
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            ".jpeg" => "image/jpeg",
            _ => "application/octet-stream",
        };

        return new ProviderIconFile(match, contentType);
    }
}
