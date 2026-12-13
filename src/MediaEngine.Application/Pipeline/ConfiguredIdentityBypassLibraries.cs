using MediaEngine.Application.Services;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Pipeline;

/// <summary>Reads the libraries configuration and library kinds, the same sources the ingestion pipeline takes its policy from (a plain kind bypasses external identity whatever its policy field says).</summary>
public sealed class ConfiguredIdentityBypassLibraries(IConfigurationLoader configuration, ILibraryKindSource? kindSource = null) : IIdentityBypassLibraries
{
    public IReadOnlyCollection<string> GetLibraryIds()
    {
        var kinds = kindSource?.GetKinds() ?? configuration.LoadLibraryKinds().Kinds;
        return configuration.LoadLibraries().Libraries
            .Where(library => !string.IsNullOrWhiteSpace(library.Id)
                && (LibraryKindLookupPolicy.BypassesExternalIdentity(library, kinds) || UsesInPlaceFallback(library)))
            .Select(library => library.Id)
            .ToArray();
    }

    // Keep the read model on the same local policy as the intake gate. Do not allow
    // a missing account to waive identity checks on a managed or protected destination.
    private bool UsesInPlaceFallback(LibraryFolderConfig library) =>
        !library.IsVault && library.Sources.Count > 0 && library.Sources.All(source => !source.AllowsFileMutation)
        && IdentificationSourceRules.IsHeld(library.KindKey, name =>
            configuration.LoadProvider(name) is { } provider && IdentificationSourceRules.IsWorking(provider));
}
