using MediaEngine.Domain.Configuration;

namespace MediaEngine.Application.Backups;

// STAND-INS (Tuvima Cloud backup, CB-WP2). Tuvima ID's storage service and the Engine's reading of the plan proof do not exist yet. Everything in
// this file stands in for them behind ITuvimaCloudBackupStore and ITuvimaPlanFeatures, selected by config/tuvima_cloud_backup.json, so the destination,
// the schedule and the Settings card can be built and tested now. None of it is the real service: replace it when Tuvima ID ships its side, and
// delete this file. By default (store "none") nothing here reaches anywhere: every attempt answers "Tuvima Cloud can't be reached right now."
// CB-WP3 adds the stand-in for the fresh-install sign-in (ITuvimaCloudRestoreSignIn), chosen by "restore_sign_in" in the same file.

/// <summary>STAND-IN plan proof: grants exactly the features listed in <c>stand_in_plan_features</c> of the config. A normal install lists none.</summary>
public sealed class StandInTuvimaPlanFeatures(TuvimaCloudBackupConfigurationProvider configuration) : ITuvimaPlanFeatures
{
    public Task<bool> HasFeatureAsync(string feature, CancellationToken ct) =>
        Task.FromResult(configuration.Current.StandInPlanFeatures.Contains(feature, StringComparer.Ordinal));
}

/// <summary>
/// Chooses the store from the config each time it is used, so a changed file applies at once. <c>none</c> is the honest default until Tuvima ID's
/// service exists. The default stand-in folder is outside the config folder (the shell passes one in the data folder), because everything in the config
/// folder is swept into every backup.
/// </summary>
public sealed class ConfiguredTuvimaCloudBackupStorage(
    TuvimaCloudBackupConfigurationProvider configuration,
    ITuvimaPlanFeatures plan,
    Func<string> defaultFolder) : ITuvimaCloudBackupStore
{
    private ITuvimaCloudBackupStore Pick()
    {
        var current = configuration.Current;
        if (current.Store != TuvimaCloudStoreKinds.StandInFolder)
        {
            throw TuvimaCloudException.Unreachable();
        }

        var folder = string.IsNullOrWhiteSpace(current.StandInFolder) ? defaultFolder() : current.StandInFolder;
        return new StandInFolderTuvimaCloudBackupStorage(folder, configuration, plan);
    }

    public Task<IReadOnlyList<TuvimaCloudBackup>> ListAsync(CancellationToken ct) => Pick().ListAsync(ct);

    public Task<TuvimaCloudBackup> PutAsync(string name, DateTimeOffset createdAt, byte[] sealedBackup, CancellationToken ct) =>
        Pick().PutAsync(name, createdAt, sealedBackup, ct);

    public Task<byte[]> GetAsync(string name, CancellationToken ct) => Pick().GetAsync(name, ct);

    public Task ConfirmAsync(string name, CancellationToken ct) => Pick().ConfirmAsync(name, ct);

    public Task DeleteAsync(string name, CancellationToken ct) => Pick().DeleteAsync(name, ct);
}

/// <summary>
/// STAND-IN storage: keeps the sealed blobs as files in a folder on this computer and enforces what Tuvima ID will enforce (plan feature, per-backup and
/// per-account size, keep-last-N with the oldest replaced once a copy is confirmed). For testing only; it is not stored by Tuvima and survives nothing.
/// </summary>
public sealed class StandInFolderTuvimaCloudBackupStorage(
    string folder,
    TuvimaCloudBackupConfigurationProvider configuration,
    ITuvimaPlanFeatures plan) : ITuvimaCloudBackupStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<IReadOnlyList<TuvimaCloudBackup>> ListAsync(CancellationToken ct)
    {
        await RequirePlanAsync(ct).ConfigureAwait(false);
        return Held();
    }

    public async Task<TuvimaCloudBackup> PutAsync(string name, DateTimeOffset createdAt, byte[] sealedBackup, CancellationToken ct)
    {
        await RequirePlanAsync(ct).ConfigureAwait(false);
        var path = SafePath(name);
        var limits = configuration.Current;
        if (sealedBackup.Length > limits.MaxBackupBytes)
        {
            throw new TuvimaCloudException(TuvimaCloudFailure.BackupTooLarge, "This backup is larger than Tuvima Cloud allows.");
        }

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(folder);
            var others = Held().Where(item => item.Name != name).ToList();
            // The oldest is replaced once the library confirms the new copy, so for the total they count as already gone.
            var replaced = others.Count >= limits.KeepLast ? others.Skip(limits.KeepLast - 1).ToList() : [];
            var remaining = others.Except(replaced).Sum(item => item.SizeBytes);
            if (remaining + sealedBackup.Length > limits.MaxAccountBytes)
            {
                throw new TuvimaCloudException(TuvimaCloudFailure.AccountFull, "Tuvima Cloud has no room for another backup.");
            }

            var temporary = path + ".part";
            await File.WriteAllBytesAsync(temporary, sealedBackup, ct).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            File.SetLastWriteTimeUtc(path, createdAt.UtcDateTime);
            return new TuvimaCloudBackup(name, createdAt, sealedBackup.Length);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task ConfirmAsync(string name, CancellationToken ct)
    {
        await RequirePlanAsync(ct).ConfigureAwait(false);
        var confirmed = SafePath(name);
        var limits = configuration.Current;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(confirmed))
            {
                throw new TuvimaCloudException(TuvimaCloudFailure.NotFound, "That backup was not found in Tuvima Cloud.");
            }

            // The confirmed copy stays whatever its date; the oldest of the others make room.
            foreach (var old in Held().Where(item => item.Name != name).Skip(limits.KeepLast - 1).ToList())
            {
                File.Delete(Path.Combine(folder, old.Name));
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<byte[]> GetAsync(string name, CancellationToken ct)
    {
        await RequirePlanAsync(ct).ConfigureAwait(false);
        var path = SafePath(name);
        return File.Exists(path)
            ? await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)
            : throw new TuvimaCloudException(TuvimaCloudFailure.NotFound, "That backup was not found in Tuvima Cloud.");
    }

    public async Task DeleteAsync(string name, CancellationToken ct)
    {
        await RequirePlanAsync(ct).ConfigureAwait(false);
        File.Delete(SafePath(name));
    }

    private List<TuvimaCloudBackup> Held() =>
        !Directory.Exists(folder)
            ? []
            : [.. Directory.EnumerateFiles(folder, "*" + TuvimaCloudBackupService.Extension)
                .Select(path => new FileInfo(path))
                .Select(info => new TuvimaCloudBackup(info.Name, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), info.Length))
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Name, StringComparer.Ordinal)];

    private async Task RequirePlanAsync(CancellationToken ct)
    {
        if (!await plan.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, ct).ConfigureAwait(false))
        {
            throw new TuvimaCloudException(TuvimaCloudFailure.PlanRequired, "Tuvima Cloud backup needs a Trove plan.");
        }
    }

    /// <summary>Only the shape of a name this store makes (letters, digits, hyphens and underscores, then the fixed extension).</summary>
    private static readonly System.Text.RegularExpressions.Regex ValidName =
        new("^[A-Za-z0-9_-]{1,120}" + System.Text.RegularExpressions.Regex.Escape(TuvimaCloudBackupService.Extension) + "$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The file for a backup name from a request. A name that is not the shape this store makes (a path, <c>..</c>, a drive, another extension) is "not found",
    /// and the path built from the folder and the name must still sit inside the folder.
    /// </summary>
    private string SafePath(string name)
    {
        if (string.IsNullOrEmpty(name) || !ValidName.IsMatch(name))
        {
            throw new TuvimaCloudException(TuvimaCloudFailure.NotFound, "That backup was not found in Tuvima Cloud.");
        }

        var root = Path.GetFullPath(folder);
        var path = Path.GetFullPath(Path.Combine(root, name));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new TuvimaCloudException(TuvimaCloudFailure.NotFound, "That backup was not found in Tuvima Cloud.");
        }

        return path;
    }
}

/// <summary>
/// STAND-IN sign-in for a restore (CB-WP3): the real sign-in with the person's own Tuvima ID, on a fresh install with no linked server, does not exist
/// yet. When <c>restore_sign_in</c> is <c>stand_in</c> in the config it signs in at once as a test account whose backups are the stand-in store's;
/// otherwise (the default) it answers "Tuvima Cloud can't be reached right now." No one is really signed in and nothing is sent anywhere.
/// </summary>
public sealed class StandInTuvimaCloudRestoreSignIn(
    TuvimaCloudBackupConfigurationProvider configuration,
    ITuvimaCloudBackupStore store,
    TimeProvider clock) : ITuvimaCloudRestoreSignIn
{
    public Task<CloudRestoreSignInPrompt> BeginAsync(CancellationToken ct)
    {
        RequireAvailable();
        return Task.FromResult(new CloudRestoreSignInPrompt(Guid.NewGuid().ToString("N"), null, null, clock.GetUtcNow().AddMinutes(10)));
    }

    public Task<CloudRestoreSignInResult> PollAsync(string signInId, CancellationToken ct)
    {
        RequireAvailable();
        return Task.FromResult(new CloudRestoreSignInResult(CloudRestoreSignInStatus.SignedIn, store));
    }

    private void RequireAvailable()
    {
        if (configuration.Current.RestoreSignIn != TuvimaCloudRestoreSignInKinds.StandIn)
        {
            throw TuvimaCloudException.Unreachable();
        }
    }
}
