using System.Globalization;
using MediaEngine.Application.Backups;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Contracts.Backups;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.Backups;

/// <summary>
/// Backup schedule, retention and destination choices (Developer tools spec WP25). Backups are never encrypted (Backup and restore
/// spec D15); a destination's own login is stored through the secret store.
/// </summary>
internal sealed class BackupSettingsManager(
    BackupSettingsAccessor accessor,
    BackupOrchestrator orchestrator,
    IBackupDestinationRepository repository,
    ISecretStore secrets,
    TimeProvider clock)
{
    public async Task<BackupSettingsResponse> GetAsync(CancellationToken ct)
    {
        var settings = await accessor.LoadAsync(ct).ConfigureAwait(false);
        var copies = await repository.ListCopiesAsync(null, 200, ct).ConfigureAwait(false);
        var response = new BackupSettingsResponse
        {
            Schedule = new BackupScheduleDto
            {
                Enabled = settings.ScheduleEnabled,
                Frequency = settings.Frequency,
                Time = settings.Time,
                Weekday = settings.Weekday,
            },
            KeepLast = settings.KeepLast,
            NextRunAt = NextRun(settings),
            LastRestoreCheckAt = settings.LastRestoreCheckAt,
            LastRestoreCheckResult = settings.LastRestoreCheckResult,
        };
        foreach (var destination in orchestrator.Destinations)
        {
            var latest = copies.FirstOrDefault(copy => copy.DestinationId == destination.Id && copy.State != "deleted");
            var added = settings.Destinations.FirstOrDefault(item => item.Id == destination.Id);
            var enabled = !destination.LeavesMachine || settings.EnabledDestinations.Contains(destination.Id, StringComparer.Ordinal);
            var dto = new BackupDestinationDto
            {
                Id = destination.Id,
                Name = destination.Name,
                LeavesMachine = destination.LeavesMachine,
                IsConfigured = destination.IsConfigured,
                Enabled = enabled,
                LastCopyAt = latest?.CreatedAt,
                LastCopyVerified = latest?.State == "verified",
                Kind = added?.Kind ?? BackupDestinationIds.Local,
                Location = added?.Location ?? string.Empty,
                Removable = added is not null,
            };
            (dto.State, dto.StateLabel) = StateOf(destination, enabled, latest);
            response.Destinations.Add(dto);
        }

        return response;
    }

    /// <summary>Saves changes. Returns a plain-words problem, or null when everything was saved.</summary>
    public async Task<string?> UpdateAsync(UpdateBackupSettingsRequest request, CancellationToken ct)
    {
        if (request.Schedule is { } schedule)
        {
            if (schedule.Frequency is not (BackupFrequencies.Daily or BackupFrequencies.Weekly))
            {
                return "Choose daily or weekly.";
            }

            if (!TimeOnly.TryParseExact(schedule.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                return "The backup time needs to look like 02:00.";
            }

            if (schedule.Weekday is < 0 or > 6)
            {
                return "Choose a day of the week.";
            }
        }

        if (request.KeepLast is { } keep && keep is < 1 or > 365)
        {
            return "Keep between 1 and 365 backups.";
        }

        if (request.EnabledDestinations is { } enabledIds)
        {
            foreach (var id in enabledIds.Where(id => id != TuvimaCloudBackupService.DestinationId))
            {
                var destination = orchestrator.Find(id);
                if (destination is null || !destination.LeavesMachine)
                {
                    return "One of those destinations does not exist.";
                }
            }
        }

        await accessor.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await accessor.LoadAsync(ct).ConfigureAwait(false);
            if (request.Schedule is { } wanted)
            {
                if (wanted.Enabled && !settings.ScheduleEnabled)
                {
                    // Turning the schedule on starts the clock now; it does not run straight away.
                    settings.LastScheduledRunAt = clock.GetUtcNow();
                }

                settings.ScheduleEnabled = wanted.Enabled;
                settings.Frequency = wanted.Frequency;
                settings.Time = wanted.Time;
                settings.Weekday = wanted.Weekday;
            }

            if (request.KeepLast is { } keepLast)
            {
                settings.KeepLast = keepLast;
            }

            if (request.EnabledDestinations is { } ids)
            {
                // Tuvima Cloud is switched only from its own card (it needs the plan and a passphrase): this list neither turns it on nor off.
                var cloudOn = settings.EnabledDestinations.Contains(TuvimaCloudBackupService.DestinationId, StringComparer.Ordinal);
                settings.EnabledDestinations = [.. ids.Where(id => id != TuvimaCloudBackupService.DestinationId).Distinct(StringComparer.Ordinal)];
                if (cloudOn)
                {
                    settings.EnabledDestinations.Add(TuvimaCloudBackupService.DestinationId);
                }
            }

            await accessor.SaveAsync(settings, ct).ConfigureAwait(false);
            return null;
        }
        finally
        {
            accessor.Gate.Release();
        }
    }

    /// <summary>
    /// Adds a destination, or changes one. A web destination is only saved when the host the person confirmed matches its address,
    /// so the address was in front of them first. Returns a plain-words problem, or null when it was saved.
    /// </summary>
    public async Task<string?> SaveDestinationAsync(SaveBackupDestinationRequest request, CancellationToken ct)
    {
        if (!BackupDestinationKinds.IsKnown(request.Kind))
        {
            return "Choose what kind of destination this is.";
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > BackupDestinationRules.MaxNameLength || name.Any(char.IsControl))
        {
            return $"Give it a name of up to {BackupDestinationRules.MaxNameLength} characters.";
        }

        var location = request.Location?.Trim() ?? string.Empty;
        string? problem;
        if (BackupDestinationKinds.IsWeb(request.Kind))
        {
            var uri = BackupDestinationRules.ParseWebAddress(location, out problem);
            if (uri is null)
            {
                return problem;
            }

            if (!string.Equals(request.ConfirmedHost?.Trim(), uri.Host, StringComparison.OrdinalIgnoreCase))
            {
                return $"Confirm that backups may be sent to {uri.Host}.";
            }

            if (request.Kind == BackupDestinationKinds.S3 && string.IsNullOrWhiteSpace(request.Bucket))
            {
                return "Enter the bucket name.";
            }

            if (request.Prefix?.Split('/').Any(part => part is ".." or ".") == true || request.Prefix?.Contains("//", StringComparison.Ordinal) == true)
            {
                return "The folder inside the bucket cannot contain \"..\", \".\" or empty parts.";
            }

            if (string.IsNullOrWhiteSpace(request.Username))
            {
                return request.Kind == BackupDestinationKinds.S3 ? "Enter the access key." : "Enter the user name.";
            }
        }
        else if ((problem = BackupDestinationRules.FolderProblem(location)) is not null)
        {
            return problem;
        }

        await accessor.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await accessor.LoadAsync(ct).ConfigureAwait(false);
            var existing = request.Id is null ? null : settings.Destinations.FirstOrDefault(item => item.Id == request.Id);
            if (request.Id is not null && existing is null)
            {
                return "That destination was not found.";
            }

            if (BackupDestinationKinds.IsWeb(request.Kind) && string.IsNullOrEmpty(request.Secret) && string.IsNullOrEmpty(existing?.EncryptedSecret))
            {
                return request.Kind == BackupDestinationKinds.S3 ? "Enter the secret key." : "Enter the password.";
            }

            if (existing is null)
            {
                existing = new ConfiguredDestination { Id = $"{request.Kind}-{Guid.NewGuid():N}"[..(request.Kind.Length + 9)], Kind = request.Kind };
                settings.Destinations.Add(existing);
                settings.EnabledDestinations.Add(existing.Id);
            }
            else if (existing.Kind != request.Kind)
            {
                return "A destination's kind cannot be changed. Add a new one instead.";
            }
            else if (BackupDestinationKinds.IsWeb(request.Kind) && string.IsNullOrEmpty(request.Secret)
                && (!SameServer(existing.Location, location) || !string.Equals(existing.Username, request.Username?.Trim(), StringComparison.Ordinal)))
            {
                // A saved login only ever goes to the server and user it was entered for.
                return request.Kind == BackupDestinationKinds.S3
                    ? "Enter the secret key again to change the address or access key."
                    : "Enter the password again to change the address or user name.";
            }

            existing.Name = name;
            existing.Location = location;
            existing.Bucket = request.Bucket?.Trim();
            existing.Region = request.Region?.Trim();
            existing.Prefix = request.Prefix?.Trim();
            existing.Username = request.Username?.Trim();
            if (!string.IsNullOrEmpty(request.Secret))
            {
                existing.EncryptedSecret = secrets.Encrypt(request.Secret);
            }

            await accessor.SaveAsync(settings, ct).ConfigureAwait(false);
            return null;
        }
        finally
        {
            accessor.Gate.Release();
        }
    }

    private static bool SameServer(string saved, string wanted) =>
        Uri.TryCreate(saved, UriKind.Absolute, out var a) && Uri.TryCreate(wanted, UriKind.Absolute, out var b)
        && string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    /// <summary>Removes a destination the administrator added. Copies already there are left alone. Returns false when it does not exist.</summary>
    public async Task<bool> RemoveDestinationAsync(string id, CancellationToken ct)
    {
        var removed = false;
        await accessor.UpdateAsync(settings =>
        {
            removed = settings.Destinations.RemoveAll(item => item.Id == id) > 0;
            settings.EnabledDestinations.RemoveAll(item => item == id);
        }, ct).ConfigureAwait(false);
        return removed;
    }

    private DateTimeOffset? NextRun(BackupSettingsDocument settings)
    {
        var cron = settings.Cron();
        return string.IsNullOrEmpty(cron)
            ? null
            : CronScheduler.NextOccurrence(cron, settings.LastScheduledRunAt ?? clock.GetUtcNow());
    }

    private static (string State, string Label) StateOf(IBackupDestination destination, bool enabled, StoredBackupCopy? latest)
    {
        if (!destination.IsConfigured)
        {
            return ("off", "Not set up");
        }

        if (!enabled)
        {
            return ("off", "Off");
        }

        if (latest is null)
        {
            return ("ok", destination.LeavesMachine ? "On. Nothing copied yet." : "Ready");
        }

        return latest.State switch
        {
            "failed" => ("needs_attention", $"Needs attention: {latest.LastError}"),
            "verified" => ("ok", "Working. The last copy was checked."),
            _ => ("ok", "Working"),
        };
    }
}

/// <summary>
/// What the Tuvima Cloud card on Settings > Backup does (spec tuvima-cloud-backup D1 to D6): switch it on, set the passphrase, show the last backup, back up now.
/// The destination itself is <see cref="TuvimaCloudBackupService"/>; the weekly run is the backup schedule worker's. The passphrase is used once to make a key
/// (<see cref="CloudBackupKeyService"/>) and is never stored, logged or sent back.
/// </summary>
internal sealed class TuvimaCloudBackupManager(
    BackupSettingsAccessor accessor,
    IBackupDestinationRepository repository,
    CloudBackupKeyService keys,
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
            Enabled = settings.EnabledDestinations.Contains(TuvimaCloudBackupService.DestinationId, StringComparer.Ordinal),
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

        var copies = (await repository.ListCopiesAsync(TuvimaCloudBackupService.DestinationId, 20, ct).ConfigureAwait(false))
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
                return TuvimaCloudBackupService.NeedsPlanMessage;
            }

            if (keys.GetState() != CloudBackupKeyState.Ready)
            {
                return "Set a passphrase first.";
            }
        }

        await accessor.UpdateAsync(settings =>
        {
            settings.EnabledDestinations.RemoveAll(id => id == TuvimaCloudBackupService.DestinationId);
            if (enabled)
            {
                settings.EnabledDestinations.Add(TuvimaCloudBackupService.DestinationId);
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
            return TuvimaCloudBackupService.NeedsPlanMessage;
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
            return (TuvimaCloudBackupService.NeedsPlanMessage, null);
        }

        if (!status.Enabled)
        {
            return ("Turn on Tuvima Cloud first.", null);
        }

        if (status.PassphraseState != TuvimaCloudPassphraseStates.Set)
        {
            return (status.PassphraseState == TuvimaCloudPassphraseStates.NeedsAgain ? TuvimaCloudBackupService.NeedsPassphraseMessage : "Set a passphrase first.", null);
        }

        return (null, await orchestrator.RunAsync(ct, BackupRunTrigger.CloudOnly).ConfigureAwait(false));
    }

    private static (string State, string Label) LabelFor(TuvimaCloudBackupStatusResponse status, StoredBackupCopy? latest)
    {
        if (!status.PlanAvailable)
        {
            return ("off", TuvimaCloudBackupService.NeedsPlanMessage);
        }

        if (!status.Enabled)
        {
            return ("off", "Off");
        }

        if (status.PassphraseState != TuvimaCloudPassphraseStates.Set)
        {
            return ("needs_attention", status.PassphraseState == TuvimaCloudPassphraseStates.NeedsAgain ? TuvimaCloudBackupService.NeedsPassphraseMessage : "Set a passphrase to start backing up.");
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
