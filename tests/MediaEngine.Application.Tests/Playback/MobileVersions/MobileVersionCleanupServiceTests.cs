using Dapper;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Application.ReadServices;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// Clean-up of unused extra versions (spec mobile-versions-of-films D16, A10, WP10): a warning at 85% full, removal of an unused High only at 90% full,
/// only after the warning has stood for three days, never a Mobile version, and every removal a line in Library activity.
/// The storage limit is one gigabyte, so a version of 450 MB is 44% of it.
/// </summary>
public sealed class MobileVersionCleanupServiceTests : IDisposable
{
    private const long Megabyte = 1024L * 1024;

    private readonly ExtrasWorld _world = new();
    private readonly SpyNotifications _notifications = new();
    private readonly SpyActivityLog _log = new();

    public MobileVersionCleanupServiceTests() => _world.LimitGb(1);

    public void Dispose() => _world.Dispose();

    private MobileVersionCleanupService Cleanup() => _world.Cleanup(_notifications, _log);

    // A ready copy of a film: its file (and a subtitle file beside it) really exists, so a removal can be seen on disk.
    private async Task<(Guid WorkId, Guid AssetId, MediaVersionRow Row, string File)> ReadyAsync(
        string title, string label, long megabytes, DateTimeOffset lastUsed, bool keepForGood = false, bool managed = true)
    {
        var film = _world.SeedFilm(title, managed);
        var folder = Path.GetDirectoryName(film.Path)!;
        var file = Path.Combine(folder, $"{title} (2020) - {(label == MediaVersionLabels.High ? "High" : "Mobile")}.mp4");
        File.WriteAllText(file, "copy");
        File.WriteAllText(Path.Combine(folder, $"{title} (2020) - {(label == MediaVersionLabels.High ? "High" : "Mobile")}.en.vtt"), "WEBVTT");
        var row = ExtrasWorld.Row(film.AssetId, label, MediaVersionStates.Ready, lastUsed) with
        {
            Path = file,
            SizeBytes = megabytes * Megabyte,
            LastUsedAt = lastUsed,
            KeepForGood = keepForGood,
        };
        await _world.Versions.UpsertAsync(row);
        return (film.WorkId, film.AssetId, row, file);
    }

    private static DateTimeOffset DaysAgo(int days) => ExtrasWorld.Daytime.AddDays(-days);

    // ── Nothing to do ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithPlentyOfSpace_NothingIsWarnedAboutOrRemoved_EvenForOldUnusedHighVersions()
    {
        _world.LimitGb(100);
        var old = await ReadyAsync("Old and unused", MediaVersionLabels.High, 450, DaysAgo(200));

        var run = await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(10));
        var later = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal((false, 0), (run.Warned, run.Removed));
        Assert.Equal((false, 0), (later.Warned, later.Removed));
        Assert.Empty(_notifications.Published);
        Assert.Empty(_log.Entries);
        Assert.True(File.Exists(old.File));
    }

    [Fact]
    public async Task AFullStorageWithNoHighUnusedFor30Days_WarnsAboutNothingAndRemovesNothing()
    {
        var recent = await ReadyAsync("Used last week", MediaVersionLabels.High, 450, DaysAgo(7));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(7));

        var run = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal((false, 0), (run.Warned, run.Removed));
        Assert.Empty(_notifications.Published);
        Assert.True(File.Exists(recent.File));
    }

    // ── The warning ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task At85Percent_AnUnusedHighIsListedAndOneNotificationIsSent_AndASecondPassSaysNothingMore()
    {
        var unused = await ReadyAsync("Unused high", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("Used high", MediaVersionLabels.High, 150, DaysAgo(2));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 290, DaysAgo(2));

        var first = await Cleanup().RunOnceAsync(CancellationToken.None);
        var second = await Cleanup().RunOnceAsync(CancellationToken.None);

        // 890 MB of 1024 MB is 87%: a warning, but not yet the removal level.
        Assert.Equal((true, 0), (first.Warned, first.Removed));
        Assert.Equal((false, 0), (second.Warned, second.Removed));
        var sent = Assert.Single(_notifications.Published);
        Assert.Equal(NotificationEventIds.MobileVersionsCleanupWarning, sent.EventId);
        Assert.Contains("in 3 days", sent.Detail, StringComparison.Ordinal);
        Assert.Contains("1 version,", sent.Detail, StringComparison.Ordinal);
        Assert.NotNull((await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.WarnedAt);
        Assert.True(File.Exists(unused.File));
    }

    [Fact]
    public async Task AWarningThatNoLongerAppliesBecauseSpaceWasFreed_IsForgottenSoTheNextOneStartsItsThreeDaysAfresh()
    {
        var unused = await ReadyAsync("Unused high", MediaVersionLabels.High, 450, DaysAgo(60));
        var mobile = await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 450, DaysAgo(2));
        await Cleanup().RunOnceAsync(CancellationToken.None);
        Assert.NotNull((await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.WarnedAt);

        await _world.Versions.SetRemovedAsync(mobile.AssetId, MediaVersionLabels.Mobile, onPurpose: true);
        await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Null((await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.WarnedAt);
    }

    // ── The removal ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUnusedHigh_GoesOnlyAfter30DaysUnused_At90Percent_AndAfterThreeDaysOfWarning()
    {
        var unused = await ReadyAsync("Unused high", MediaVersionLabels.High, 450, DaysAgo(60));
        var used = await ReadyAsync("Used high", MediaVersionLabels.High, 300, DaysAgo(5));
        var mobile = await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 250, DaysAgo(5));

        var warning = await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(2));
        var tooSoon = await Cleanup().RunOnceAsync(CancellationToken.None);
        Assert.True(File.Exists(unused.File));

        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        var due = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal((true, 0), (warning.Warned, warning.Removed));
        Assert.Equal((false, 0), (tooSoon.Warned, tooSoon.Removed));
        Assert.Equal((false, 1, 450 * Megabyte), (due.Warned, due.Removed, due.BytesFreed));

        var gone = (await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Removed, true), (gone.State, gone.RemovedOnPurpose));
        Assert.False(File.Exists(unused.File));
        Assert.False(File.Exists(Path.ChangeExtension(unused.File, ".en.vtt")) || File.Exists(unused.File.Replace(".mp4", ".en.vtt", StringComparison.Ordinal)));
        Assert.True(File.Exists(used.File));
        Assert.True(File.Exists(mobile.File));
        Assert.Equal(MediaVersionStates.Ready, (await _world.Versions.GetAsync(used.AssetId, MediaVersionLabels.High))!.State);
    }

    [Fact]
    public async Task BetweenTheWarningAndTheRemovalLevel_NothingIsRemoved_EvenAfterTheWarningDays()
    {
        var unused = await ReadyAsync("Unused high", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 440, DaysAgo(2));

        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(10));
        var later = await Cleanup().RunOnceAsync(CancellationToken.None);

        // 890 MB is 87%: below the 90% removal level.
        Assert.Equal(0, later.Removed);
        Assert.True(File.Exists(unused.File));
    }

    [Fact]
    public async Task Removal_GoesOldestFirst_AndStopsOnceStorageIsUnderTheTarget()
    {
        var oldest = await ReadyAsync("Oldest high", MediaVersionLabels.High, 120, DaysAgo(120));
        var older = await ReadyAsync("Older high", MediaVersionLabels.High, 120, DaysAgo(90));
        var oldish = await ReadyAsync("Oldish high", MediaVersionLabels.High, 120, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 600, DaysAgo(2));

        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        var due = await Cleanup().RunOnceAsync(CancellationToken.None);

        // 960 MB is 94%; removing the oldest leaves 82%, still over the 80% target, so the next goes too (70%) and the third stays.
        Assert.Equal(2, due.Removed);
        Assert.False(File.Exists(oldest.File));
        Assert.False(File.Exists(older.File));
        Assert.True(File.Exists(oldish.File));
    }

    [Fact]
    public async Task KeepingAPlannedVersion_StopsItsRemoval()
    {
        var unused = await ReadyAsync("Kept high", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        await Cleanup().RunOnceAsync(CancellationToken.None);

        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(1));
        var kept = await _world.Status().KeepForNowAsync(unused.WorkId, new MediaEngine.Contracts.Playback.KeepFilmVersionForNowRequest(), CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(10));
        var later = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.True(kept.IsSuccess);
        Assert.Equal(0, later.Removed);
        Assert.True(File.Exists(unused.File));
        Assert.Equal(MediaVersionStates.Ready, (await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.State);
    }

    [Fact]
    public async Task AHighKeptForGood_IsNeverPlannedOrRemoved()
    {
        var kept = await ReadyAsync("Kept for good", MediaVersionLabels.High, 450, DaysAgo(400), keepForGood: true);
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(400));

        var first = await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(30));
        var later = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal((false, 0, false, 0), (first.Warned, first.Removed, later.Warned, later.Removed));
        Assert.True(File.Exists(kept.File));
    }

    [Fact]
    public async Task AMobileVersion_IsNeverRemoved_HoweverOldOrFullTheStorageIs()
    {
        var mobile = await ReadyAsync("Old mobile", MediaVersionLabels.Mobile, 1000, DaysAgo(400));

        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(30));
        var later = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, later.Removed);
        Assert.True(File.Exists(mobile.File));
        Assert.Equal(MediaVersionStates.Ready, (await _world.Versions.GetAsync(mobile.AssetId, MediaVersionLabels.Mobile))!.State);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task AHighUsedAfterItWasListed_IsNotRemovedWhenTheWarningDaysEnd()
    {
        var unused = await ReadyAsync("Played again", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        await Cleanup().RunOnceAsync(CancellationToken.None);

        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(2));
        await _world.Versions.MarkUsedAsync(unused.AssetId, MediaVersionLabels.High, _world.Clock.GetUtcNow());
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(4));
        var later = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, later.Removed);
        Assert.True(File.Exists(unused.File));
    }

    // ── Never delete what Library did not make, or in a folder it no longer manages ─────────────

    [Fact]
    public async Task AHighWhoseFileIsNotNamedLikeTheCopyLibraryMade_IsNeverDeleted_AndStaysListed()
    {
        var unused = await ReadyAsync("Unused high", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        var persons = Path.Combine(Path.GetDirectoryName(unused.File)!, "Unused high (2020) - High.mkv");
        File.WriteAllText(persons, "a person's own file");
        await _world.Versions.UpsertAsync(unused.Row with { Path = persons });

        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        var due = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, due.Removed);
        Assert.True(File.Exists(persons));
        Assert.True(File.Exists(unused.File));
        Assert.Equal(MediaVersionStates.Ready, (await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.State);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task AHighBesideAFilmInAReadOnlyFolder_IsNeverDeleted()
    {
        var unused = await ReadyAsync("Old film", MediaVersionLabels.High, 450, DaysAgo(60), managed: false);
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));

        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        var due = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, due.Removed);
        Assert.True(File.Exists(unused.File));
        Assert.Equal(MediaVersionStates.Ready, (await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.State);
    }

    [Fact]
    public async Task AHighPointingAtTheOriginalFilm_NeverDeletesTheOriginal()
    {
        var unused = await ReadyAsync("Pointing high", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        var film = Path.Combine(Path.GetDirectoryName(unused.File)!, "Pointing high (2020).mkv");
        File.WriteAllText(film, "the original");
        await _world.Versions.UpsertAsync(unused.Row with { Path = film });

        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.True(File.Exists(film));
    }

    // ── Listed on a connected device (D16) ──────────────────────────────────────────────────────

    [Fact]
    public async Task AHighThatAConnectedDeviceHolds_CountsAsInUse_AndIsNeverPlannedOrRemoved()
    {
        var held = await ReadyAsync("Held high", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        ListOnDevice(held.AssetId, held.File);

        var first = await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        var due = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal((false, 0, false, 0), (first.Warned, first.Removed, due.Warned, due.Removed));
        Assert.True(File.Exists(held.File));
        Assert.Empty(_notifications.Published);
    }

    private void ListOnDevice(Guid assetId, string path)
    {
        var variant = Guid.NewGuid();
        var device = Guid.NewGuid();
        var profile = MediaEngine.Domain.Aggregates.Profile.SeedProfileId;
        var now = ExtrasWorld.Daytime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        using var connection = _world.Database.CreateConnection();
        connection.Execute("PRAGMA foreign_keys = OFF;");
        connection.Execute(
            "INSERT INTO offline_variants (id, asset_id, profile_key, source_hash, display_name, status, output_path, created_at) VALUES (@variant, @assetId, 'mobile', 'h', 'Mobile', 'ready', @path, @now);",
            new { variant, assetId, path, now });
        connection.Execute(
            "INSERT INTO device_downloads (device_id, profile_id, asset_id, variant_id, stored_bytes, stored_at, updated_at) VALUES (@device, @profile, @assetId, @variant, 11, @now, @now);",
            new { device, profile, assetId, variant, now });
    }

    // ── A person's choice made after the plan ───────────────────────────────────────────────────

    // Two unused Highs of 150 MB beside a 740 MB Mobile copy: removing the older one still leaves 87%, so the newer one is listed too and its
    // notification goes out after the plan is made and before the older one is removed.
    private async Task<((Guid WorkId, Guid AssetId, MediaVersionRow Row, string File) Due, (Guid WorkId, Guid AssetId, MediaVersionRow Row, string File) Newer)> DueAndNewlyListedAsync()
    {
        var due = await ReadyAsync("Due high", MediaVersionLabels.High, 150, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 740, DaysAgo(2));
        await Cleanup().RunOnceAsync(CancellationToken.None);
        Assert.NotNull((await _world.Versions.GetAsync(due.AssetId, MediaVersionLabels.High))!.WarnedAt);

        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        var newer = await ReadyAsync("Newer high", MediaVersionLabels.High, 150, DaysAgo(50));
        _notifications.Published.Clear();
        return (due, newer);
    }

    [Fact]
    public async Task AKeepMadeAfterThePlan_IsHonouredBeforeTheFileIsDeleted()
    {
        var (due, _) = await DueAndNewlyListedAsync();
        var kept = (await _world.Versions.GetAsync(due.AssetId, MediaVersionLabels.High))!;
        _notifications.OnPublish = _ => _world.Versions.KeepAsync(kept.Id, _world.Clock.GetUtcNow()).GetAwaiter().GetResult();

        var run = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.True(run.Warned);
        Assert.Equal(0, run.Removed);
        Assert.True(File.Exists(due.File));
        Assert.Equal(MediaVersionStates.Ready, (await _world.Versions.GetAsync(due.AssetId, MediaVersionLabels.High))!.State);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public async Task AVersionUsedAfterThePlan_IsNotDeleted()
    {
        var (due, _) = await DueAndNewlyListedAsync();
        _notifications.OnPublish = _ => _world.Versions.MarkUsedAsync(due.AssetId, MediaVersionLabels.High, _world.Clock.GetUtcNow()).GetAwaiter().GetResult();

        var run = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, run.Removed);
        Assert.True(File.Exists(due.File));
    }

    [Fact]
    public async Task AVersionWhoseWarningWasClearedAfterThePlan_IsNotDeleted()
    {
        var (due, _) = await DueAndNewlyListedAsync();
        var row = (await _world.Versions.GetAsync(due.AssetId, MediaVersionLabels.High))!;
        _notifications.OnPublish = _ => _world.Versions.ClearWarnedAsync([row.Id]).GetAwaiter().GetResult();

        var run = await Cleanup().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, run.Removed);
        Assert.True(File.Exists(due.File));
    }

    // ── Library activity and not remaking ───────────────────────────────────────────────────────

    [Fact]
    public async Task EveryRemoval_IsALineInLibraryActivity_NamingTheFilmAndWhy()
    {
        var unused = await ReadyAsync("The Removed Film", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));

        await Cleanup().RunOnceAsync(CancellationToken.None);

        var line = Assert.Single(_log.Entries);
        Assert.Equal(SystemActionType.MobileVersionRemoved, line.ActionType);
        Assert.Equal(unused.AssetId, line.EntityId);
        Assert.Contains("The Removed Film", line.Detail, StringComparison.Ordinal);
        Assert.Contains("unused for 30 days", line.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARemovalLine_ShowsInTheLibrarysActivityTab_ThroughTheRealActivityStore()
    {
        var libraryId = Guid.NewGuid();
        var unused = await ReadyAsync("The Removed Film", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        using (var connection = _world.Database.CreateConnection())
        {
            connection.Execute(
                "UPDATE media_assets SET library_id = @library WHERE id = @asset;",
                new { library = libraryId.ToString("D"), asset = unused.AssetId });
        }

        var real = new MobileVersionCleanupService(
            _world.Versions, _world.Store, new MobileVersionCleanupReader(_world.Versions, _world.Configuration), _world.Policy(), _notifications,
            new SystemActivityRepository(_world.Database), _world.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MobileVersionCleanupService>.Instance);
        await real.RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        await real.RunOnceAsync(CancellationToken.None);

        var activity = await new LibraryActivityReadService(new LibraryActivityReadRepository(_world.Database))
            .GetAsync(new LibraryFolderConfig { Id = libraryId.ToString("D"), Name = "Films" }, null);

        var entry = Assert.Single(activity.Entries);
        Assert.Contains("The Removed Film", entry.Text, StringComparison.Ordinal);
        Assert.StartsWith("Removed the High version", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHighRemovedByCleanUp_IsNotRemadeByTheRules_OnlyByMakeAgain()
    {
        var unused = await ReadyAsync("Removed then ruled", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));
        await _world.Store.SaveAsync(new MobileVersionSettings
        {
            High = new HighVersionRules { Enabled = true, Filters = [new HighRuleFilter(HighRuleFilterKind.ResolutionAbove1080)] },
        }, CancellationToken.None);
        await Cleanup().RunOnceAsync(CancellationToken.None);
        _world.Clock.Set(ExtrasWorld.Daytime.AddDays(3));
        await Cleanup().RunOnceAsync(CancellationToken.None);

        // The rules may make a High for the other film (the one with only a Mobile copy), but never for the one clean-up removed.
        var remade = await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None);

        Assert.True(remade <= 1);
        var row = (await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Removed, true), (row.State, row.RemovedOnPurpose));

        var again = await _world.Status().MakeNowAsync(
            unused.WorkId, new MediaEngine.Contracts.Playback.MakeMobileVersionNowRequest { Label = "high" }, CancellationToken.None);
        Assert.True(again.IsSuccess);
        Assert.Equal(MediaVersionStates.Waiting, (await _world.Versions.GetAsync(unused.AssetId, MediaVersionLabels.High))!.State);
    }

    // ── The Settings banner ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheStatusBanner_ListsEachPlannedRemovalWithTheFilmTitle_AndKeepAllClearsIt()
    {
        await ReadyAsync("Listed film", MediaVersionLabels.High, 450, DaysAgo(60));
        await ReadyAsync("A mobile copy", MediaVersionLabels.Mobile, 550, DaysAgo(2));

        var status = await _world.Status().GetStatusAsync(CancellationToken.None);
        var removal = Assert.Single(status.CleanupWarning!.PlannedRemovals);
        Assert.Equal("Listed film", removal.Title);

        var cleared = await _world.Status().KeepAllAsync(CancellationToken.None);
        Assert.Null(cleared.CleanupWarning);
    }
}
