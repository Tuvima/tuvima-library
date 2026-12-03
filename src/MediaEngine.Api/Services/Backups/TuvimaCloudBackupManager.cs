using MediaEngine.Contracts.Backups;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.Backups;

/// <summary>
/// What the Tuvima Cloud card on Settings > Backup does (spec tuvima-cloud-backup D1 to D6): switch it on, set the passphrase, show the last backup, back up now.
/// The destination itself is <see cref="TuvimaCloudBackupDestination"/>; the weekly run is the backup schedule worker's. The passphrase is used once to make a key
/// (<see cref="CloudBackupKeyStore"/>) and is never stored, logged or sent back.
/// </summary>
internal sealed class TuvimaCloudBackupManager(
    BackupSettingsAccessor accessor,
    IBackupDestinationRepository repository,
    CloudBackupKeyStore keys,
    ICloudBackupSealer sealer,
    ITuvimaPlanFeatures plan,
    ITuvimaCloudBackupStore store,
    TuvimaCloudBackupConfigurationProvider configuration,
    BackupOrchestrator orchestrator)
{
    public const string ConfirmRecoveryMessage = "Confirm that you understand a forgotten passphrase can't be recovered.";

    public async Task<TuvimaCloudBackupStatusResponse> GetStatusAsync(CancellationToken ct)
    {
        var limits = configuration.Current;
        var settings = await accessor.LoadAsync(ct).ConfigureAwait(false);
        var keyState = keys.GetState();
        var response = new TuvimaCloudBackupStatusResponse
        {
            Enabled = settings.EnabledDestinations.Contains(TuvimaCloudBackupDestination.DestinationId, StringComparer.Ordinal),
            PlanAvailable = await plan.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, ct).ConfigureAwait(false),
            PassphraseState = keyState switch
            {
                CloudBackupKeyState.Ready => TuvimaCloudPassphraseStates.Set,
                CloudBackupKeyState.CannotBeRead => TuvimaCloudPassphraseStates.NeedsAgain,
                _ => TuvimaCloudPassphraseStates.NotSet,
            },
            KeepLast = limits.KeepLast,
            MaxBackupBytes = limits.MaxBackupBytes,
            MaxAccountBytes = limits.MaxAccountBytes,
        };

        var copies = (await repository.ListCopiesAsync(TuvimaCloudBackupDestination.DestinationId, 20, ct).ConfigureAwait(false))
            .Where(copy => copy.State != "deleted").ToList();
        var lastGood = copies.FirstOrDefault(copy => copy.State == "verified");
        var latest = copies.FirstOrDefault();
        response.LastBackupAt = lastGood?.VerifiedAt ?? lastGood?.CreatedAt;
        response.LastBackupSizeBytes = lastGood?.SizeBytes;
        if (latest is not null && response.Enabled)
        {
            response.NextBackupAt = latest.CreatedAt + (latest.State == "failed" ? TimeSpan.FromHours(limits.RetryAfterHours) : TimeSpan.FromDays(limits.EveryDays));
        }

        if (response.PlanAvailable)
        {
            try
            {
                response.Backups = [.. (await store.ListAsync(ct).ConfigureAwait(false)).Select(item => new TuvimaCloudBackupEntryDto { CreatedAt = item.CreatedAt, SizeBytes = item.SizeBytes })];
            }
            catch (TuvimaCloudException ex)
            {
                response.Reachable = false;
                response.Message = ex.Message;
            }
        }

        (response.State, response.StateLabel) = LabelFor(response, latest);
        return response;
    }

    /// <summary>Switches Tuvima Cloud on or off. Returns a plain-words problem, or null when it was saved.</summary>
    public async Task<string?> SetEnabledAsync(bool enabled, CancellationToken ct)
    {
        if (enabled)
        {
            if (!await plan.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, ct).ConfigureAwait(false))
            {
                return TuvimaCloudBackupDestination.NeedsPlanMessage;
            }

            if (keys.GetState() != CloudBackupKeyState.Ready)
            {
                return "Set a passphrase first.";
            }
        }

        await accessor.UpdateAsync(settings =>
        {
            settings.EnabledDestinations.RemoveAll(id => id == TuvimaCloudBackupDestination.DestinationId);
            if (enabled)
            {
                settings.EnabledDestinations.Add(TuvimaCloudBackupDestination.DestinationId);
            }
        }, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Makes the key from the passphrase and keeps only the key. Backups already in Tuvima Cloud stay sealed under the passphrase they were made with.
    /// Returns a plain-words problem, or null when it was saved.
    /// </summary>
    public async Task<string?> SetPassphraseAsync(SetTuvimaCloudPassphraseRequest request, CancellationToken ct)
    {
        if (!await plan.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, ct).ConfigureAwait(false))
        {
            return TuvimaCloudBackupDestination.NeedsPlanMessage;
        }

        if (!request.UnderstandsNoRecovery)
        {
            return ConfirmRecoveryMessage;
        }

        if (!CloudBackupPassphraseStrength.MeetsMinimum(request.Passphrase))
        {
            return CloudBackupPassphraseStrength.Estimate(request.Passphrase).Hint;
        }

        // The slow derivation runs off the request thread; the passphrase leaves scope as soon as the key exists.
        using var key = await Task.Run(() => sealer.DeriveKey(request.Passphrase), ct).ConfigureAwait(false);
        await keys.SaveAsync(key, ct).ConfigureAwait(false);
        return null;
    }

    public static TuvimaCloudPassphraseStrengthResponse Strength(string? passphrase)
    {
        var strength = CloudBackupPassphraseStrength.Estimate(passphrase);
        return new TuvimaCloudPassphraseStrengthResponse
        {
            Level = strength.Level switch
            {
                CloudBackupPassphraseLevel.TooShort => "too_short",
                CloudBackupPassphraseLevel.Weak => "weak",
                CloudBackupPassphraseLevel.Fair => "fair",
                _ => "strong",
            },
            Hint = strength.Hint,
            MeetsMinimum = CloudBackupPassphraseStrength.MeetsMinimum(passphrase),
        };
    }

    /// <summary>Backs up to Tuvima Cloud only, now. Returns a plain-words problem when it cannot start, otherwise the run's outcome.</summary>
    public async Task<(string? Problem, BackupRunResponse? Run)> RunNowAsync(CancellationToken ct)
    {
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        if (!status.PlanAvailable)
        {
            return (TuvimaCloudBackupDestination.NeedsPlanMessage, null);
        }

        if (!status.Enabled)
        {
            return ("Turn on Tuvima Cloud first.", null);
        }

        if (status.PassphraseState != TuvimaCloudPassphraseStates.Set)
        {
            return (status.PassphraseState == TuvimaCloudPassphraseStates.NeedsAgain ? TuvimaCloudBackupDestination.NeedsPassphraseMessage : "Set a passphrase first.", null);
        }

        return (null, await orchestrator.RunAsync(ct, BackupRunTrigger.CloudOnly).ConfigureAwait(false));
    }

    private static (string State, string Label) LabelFor(TuvimaCloudBackupStatusResponse status, StoredBackupCopy? latest)
    {
        if (!status.PlanAvailable)
        {
            return ("off", TuvimaCloudBackupDestination.NeedsPlanMessage);
        }

        if (!status.Enabled)
        {
            return ("off", "Off");
        }

        if (status.PassphraseState != TuvimaCloudPassphraseStates.Set)
        {
            return ("needs_attention", status.PassphraseState == TuvimaCloudPassphraseStates.NeedsAgain ? TuvimaCloudBackupDestination.NeedsPassphraseMessage : "Set a passphrase to start backing up.");
        }

        if (latest is { State: "failed" })
        {
            return ("needs_attention", $"Needs attention: {latest.LastError}");
        }

        if (!status.Reachable)
        {
            return ("needs_attention", status.Message ?? TuvimaCloudException.UnreachableMessage);
        }

        return latest is null
            ? ("ok", "On. The first backup runs soon.")
            : ("ok", "On. Backs up every week.");
    }
}
