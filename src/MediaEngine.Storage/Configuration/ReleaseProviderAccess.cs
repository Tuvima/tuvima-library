using System.Text.Json;
using MediaEngine.Domain.Configuration;

namespace MediaEngine.Storage;

/// <summary>Only an explicitly provisioned release contains this resource. Ordinary builds are keyless.</summary>
internal static class ReleaseProviderAccess
{
    private static readonly Lazy<Dictionary<string, string>> Keys = new(() =>
    {
        using var input = typeof(ReleaseProviderAccess).Assembly.GetManifestResourceStream("Tuvima.ApprovedProviderKeys");
        return input is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(input) ?? [];
    });

    public static void Apply(ProviderConfiguration provider)
    {
        if (!BundledProviderPlugins.CanUseProjectAccess(provider) ||
            !Keys.Value.TryGetValue(provider.Name, out var key) || string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        provider.HttpClient ??= new HttpClientConfig();
        provider.HttpClient.ProjectKey = key.Trim();
    }
}
