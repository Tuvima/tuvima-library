using MediaEngine.Api.Realtime;

namespace MediaEngine.Api.Services.Vault;

internal static class VaultDirectoryFilter
{
    /// <summary>The configured folders that are not part of a Vault library, in their configured order.</summary>
    internal static async Task<IReadOnlyList<string>> NonVaultDirectoriesAsync(
        IEnumerable<string> directories,
        IVaultPathClassifier vaultPaths,
        CancellationToken ct)
    {
        var kept = new List<string>();
        foreach (var directory in directories)
        {
            if (!await vaultPaths.IsVaultPathAsync(directory, ct).ConfigureAwait(false))
            {
                kept.Add(directory);
            }
        }

        return kept;
    }
}
