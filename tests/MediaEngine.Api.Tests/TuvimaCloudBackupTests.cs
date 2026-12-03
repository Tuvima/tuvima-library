using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Api.Services;
using MediaEngine.Application.Backups;
using MediaEngine.Contracts.Backups;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Tuvima Cloud backup destination (spec tuvima-cloud-backup, CB-WP2) over a hand-written spy for Tuvima ID's storage and plan proof: sealed before it
/// leaves, weekly and Back up now, the last five kept with the oldest replaced, the size caps checked first, and plain messages when Tuvima cannot be
/// reached or the plan does not include it. Nothing else about a backup is affected by a Tuvima Cloud problem.
/// </summary>
public sealed class TuvimaCloudBackupTests : IDisposable
{
    private const string Passphrase = "correct horse battery staple";

    // Making a key takes a second of deliberate work, so every test shares the one made here and saves it into its own keys store.
    private static readonly Lazy<string> SharedKey = new(() =>
    {
        using var key = new CloudBackupSealer().DeriveKey(Passphrase);
        return key.Export();
    });

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-cloud-backup-{Guid.NewGuid():N}");
    private readonly string _config;
    private readonly DatabaseConnection _db;
    private readonly DatabaseBackupService _backups;
    private readonly BackupDestinationRepository _repository;
    private readonly BackupSettingsAccessor _settings;
    private readonly MutableClock _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly CloudBackupSealer _sealer = new();
    private readonly ConfigFolderSecretsStore _secrets;
    private readonly CloudBackupKeyService _keys;
    private readonly SpyPlan _plan = new();
    private readonly SpyStore _store = new();
    private readonly SpyServerKey _serverKey = new();
    private readonly PlainRemote _remote = new();
    private readonly SpyPublisher _published = new();
    private readonly TuvimaCloudBackupConfigurationProvider _configuration;
    private readonly BackupOrchestrator _orchestrator;
    private readonly TuvimaCloudBackupManager _manager;
    private int _configVersion;

    public TuvimaCloudBackupTests()
    {
        _config = Path.Combine(_root, "config");
        Directory.CreateDirectory(_config);
        File.WriteAllText(Path.Combine(_config, "core.json"), "{\"server_name\":\"Home\"}");
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _secrets = new ConfigFolderSecretsStore(_config, new FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32)));
        _keys = new CloudBackupKeyService(_secrets);
        _backups = BackupTestKit.Service(_db, _config, Path.Combine(_root, "backups"), secrets: _secrets);
        _repository = new BackupDestinationRepository(_db);
        _settings = new BackupSettingsAccessor(_repository, _clock);
        _configuration = new TuvimaCloudBackupConfigurationProvider(() => _config);
        var cloud = new TuvimaCloudBackupDestination(new TuvimaCloudBackupService(_sealer, _keys, _store, _plan, _serverKey, _configuration, _clock));
        _orchestrator = new BackupOrchestrator(
            _backups, [new LocalFolderBackupDestination(_backups), _remote, cloud], new ConfiguredBackupDestinations(_settings, new ReversingSecretStore(), new BackupHttp()),
            _settings, _repository, _published, _clock, NullLogger<BackupOrchestrator>.Instance);
        _manager = new TuvimaCloudBackupManager(_settings, _repository, _keys, _sealer, _plan, _store, _configuration, _orchestrator);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task ABackupSentToTuvimaCloud_IsSealed_AndOpensOnlyWithThePassphrase()
    {
        await TurnOnAsync();

        var run = await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.True(run.AllOk);
        var blob = Assert.Single(_store.Blobs);
        Assert.EndsWith(".tvcloud", blob.Key);
        Assert.DoesNotContain("manifest.json", Encoding.Latin1.GetString(blob.Value.Bytes));
        var opened = _sealer.Open(new MemoryStream(blob.Value.Bytes), Passphrase);
        Assert.True(opened.IsOpened);
        using (var archive = new ZipArchive(new MemoryStream(opened.Plain!)))
        {
            Assert.NotNull(archive.GetEntry("manifest.json"));
        }

        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, _sealer.Open(new MemoryStream(blob.Value.Bytes), "not the passphrase at all").Status);
        var copy = Assert.Single(await _repository.ListCopiesAsync(TuvimaCloudBackupDestination.DestinationId, 10, CancellationToken.None));
        Assert.Equal("verified", copy.State);
        Assert.Equal(blob.Value.Bytes.Length, copy.SizeBytes);
    }

    [Fact]
    public async Task BackUpNowToTuvimaCloudOnly_LeavesNoArchiveOnThisComputer_AndSendsNothingToOtherDestinations()
    {
        await TurnOnAsync();
        await EnableAsync(_remote.Id);

        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.Single(_store.Blobs);
        Assert.Empty(_remote.Files);
        Assert.Empty(Directory.GetFiles(_backups.BackupDirectory));
    }

    [Fact]
    public async Task ABackupToEveryDestination_SendsThePlainArchiveToOthers_AndTheSealedOneToTuvimaCloud()
    {
        await TurnOnAsync();
        await EnableAsync(_remote.Id);

        var run = await _orchestrator.RunAsync(CancellationToken.None);

        Assert.True(run.AllOk);
        var plain = Assert.Single(_remote.Files).Value;
        Assert.Equal((byte)'P', plain[0]);
        Assert.Equal((byte)'K', plain[1]);
        Assert.Equal("TUVSEAL1", Encoding.ASCII.GetString(Assert.Single(_store.Blobs).Value.Bytes, 0, 8));
    }

    [Fact]
    public async Task TheAutomaticBackup_RunsWeekly_NotWithEveryScheduledBackup()
    {
        await TurnOnAsync();
        Assert.True(await _orchestrator.IsSealedBackupDueAsync(CancellationToken.None));

        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.Scheduled);
        _clock.Advance(TimeSpan.FromDays(3));
        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.Scheduled);

        Assert.Single(_store.Blobs);
        Assert.False(await _orchestrator.IsSealedBackupDueAsync(CancellationToken.None));

        _clock.Advance(TimeSpan.FromDays(5));
        Assert.True(await _orchestrator.IsSealedBackupDueAsync(CancellationToken.None));
        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.Scheduled);

        Assert.Equal(2, _store.Blobs.Count);
    }

    [Fact]
    public async Task TheScheduleWorker_BacksUpToTuvimaCloudWhenDue_EvenWithTheMainScheduleOff()
    {
        await TurnOnAsync();
        var worker = new BackupScheduleWorker(_settings, _orchestrator, new InlineRecorder(), _clock, NullLogger<BackupScheduleWorker>.Instance);

        await worker.TickAsync(CancellationToken.None);
        await worker.TickAsync(CancellationToken.None);

        Assert.Single(_store.Blobs);
        Assert.Empty(_remote.Files);
        _clock.Advance(TimeSpan.FromDays(8));
        await worker.TickAsync(CancellationToken.None);
        Assert.Equal(2, _store.Blobs.Count);
    }

    [Fact]
    public async Task TheSixthBackup_ReplacesTheOldest_OnceTheNewCopyIsConfirmed()
    {
        await TurnOnAsync();
        var names = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);
            names.Add(_store.Blobs.OrderByDescending(item => item.Value.At).First().Key);
        }

        Assert.Equal(5, _store.Blobs.Count);
        Assert.DoesNotContain(names[0], _store.Blobs.Keys);
        Assert.Contains(names[5], _store.Blobs.Keys);
        var gone = await _repository.ListCopiesAsync(TuvimaCloudBackupDestination.DestinationId, 20, CancellationToken.None);
        Assert.Equal("deleted", gone.Single(copy => copy.RemoteName == names[0]).State);
    }

    [Fact]
    public async Task ABackupTakenAfterCloudRuns_HoldsNoStandInBlobs_AndTheFifthRunStaysUnderTheCap()
    {
        // The worst place for the stand-in: inside the config folder, which every backup sweeps up. It must still never ride along.
        var inConfig = Path.Combine(_config, TuvimaCloudBackupService.StandInFolderName);
        WriteConfig(new TuvimaCloudBackupConfiguration { Store = TuvimaCloudStoreKinds.StandInFolder, StandInFolder = inConfig });
        _plan.Granted = true;
        _serverKey.Key = Encoding.UTF8.GetBytes("pretend-server-private-key");
        var cloud = new TuvimaCloudBackupDestination(new TuvimaCloudBackupService(
            _sealer, _keys, new ConfiguredTuvimaCloudBackupStorage(_configuration, _plan, () => inConfig), _plan, _serverKey, _configuration, _clock));
        var orchestrator = new BackupOrchestrator(
            _backups, [new LocalFolderBackupDestination(_backups), cloud], new ConfiguredBackupDestinations(_settings, new ReversingSecretStore(), new BackupHttp()),
            _settings, _repository, _published, _clock, NullLogger<BackupOrchestrator>.Instance);
        using (var key = CloudBackupKey.TryImport(SharedKey.Value)!)
        {
            await _keys.SaveAsync(key, CancellationToken.None);
        }

        await EnableAsync(TuvimaCloudBackupDestination.DestinationId);

        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            var run = await orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);
            Assert.True(run.AllOk, run.Destinations.FirstOrDefault()?.Message);
        }

        var blobs = Directory.GetFiles(inConfig, "*.tvcloud").Select(path => new FileInfo(path).Length).ToList();
        Assert.Equal(5, blobs.Count);
        Assert.All(blobs, size => Assert.True(size < blobs[0] * 2, "A later backup is much larger than the first: the stand-in blobs are riding along."));
        Assert.All(blobs, size => Assert.True(size <= _configuration.Current.MaxBackupBytes));

        var path = await _backups.CreateAsync(CancellationToken.None);
        using var archive = ZipFile.OpenRead(path);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains(TuvimaCloudBackupService.StandInFolderName, StringComparison.OrdinalIgnoreCase)
            || entry.FullName.EndsWith(TuvimaCloudBackupService.Extension, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("tuvima-id-server-key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheBackupSettingsList_CanNeitherTurnTuvimaCloudOn_NorOff()
    {
        await _keys.SaveAsync(CloudBackupKey.TryImport(SharedKey.Value)!, CancellationToken.None);
        _plan.Granted = true;
        var settings = new BackupSettingsManager(_settings, _orchestrator, _repository, new ReversingSecretStore(), _clock);

        Assert.Null(await settings.UpdateAsync(new UpdateBackupSettingsRequest { EnabledDestinations = [TuvimaCloudBackupDestination.DestinationId, _remote.Id] }, CancellationToken.None));
        var afterOn = await _settings.LoadAsync(CancellationToken.None);
        Assert.DoesNotContain(TuvimaCloudBackupDestination.DestinationId, afterOn.EnabledDestinations);

        Assert.Null(await _manager.SetEnabledAsync(true, CancellationToken.None));
        Assert.Null(await settings.UpdateAsync(new UpdateBackupSettingsRequest { EnabledDestinations = [] }, CancellationToken.None));
        var afterOff = await _settings.LoadAsync(CancellationToken.None);
        Assert.Contains(TuvimaCloudBackupDestination.DestinationId, afterOff.EnabledDestinations);
    }

    [Fact]
    public async Task ABackupOverThePerBackupCap_IsRefusedBeforeSending_InPlainWords()
    {
        await TurnOnAsync();
        WriteConfig(new TuvimaCloudBackupConfiguration { MaxBackupBytes = 200, MaxAccountBytes = 1000 });

        var run = await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.False(run.AllOk);
        Assert.Contains("more than Tuvima Cloud keeps for one backup", run.Destinations.Single().Message);
        Assert.Equal(0, _store.PutCalls);
    }

    [Fact]
    public async Task ABackupThatWouldTakeTheAccountOverItsCap_IsRefusedBeforeSending()
    {
        await TurnOnAsync();
        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);
        var size = _store.Blobs.Single().Value.Bytes.Length;
        WriteConfig(new TuvimaCloudBackupConfiguration { MaxBackupBytes = size + (size / 2), MaxAccountBytes = size + (size / 2) });
        _clock.Advance(TimeSpan.FromMinutes(5));

        var run = await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.False(run.AllOk);
        Assert.Contains("no room for another backup", run.Destinations.Single().Message);
        Assert.Equal(1, _store.PutCalls);
    }

    [Fact]
    public async Task TheStandInStorage_EnforcesTheCapsAndThePlanItself()
    {
        var store = new StandInFolderTuvimaCloudBackupStorage(Path.Combine(_root, "stand-in"), _configuration, _plan);
        var noPlan = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.ListAsync(CancellationToken.None));
        Assert.Equal(TuvimaCloudFailure.PlanRequired, noPlan.Failure);

        _plan.Granted = true;
        WriteConfig(new TuvimaCloudBackupConfiguration { MaxBackupBytes = 10, MaxAccountBytes = 15 });
        var tooLarge = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.PutAsync("a.tvcloud", _clock.GetUtcNow(), new byte[11], CancellationToken.None));
        Assert.Equal(TuvimaCloudFailure.BackupTooLarge, tooLarge.Failure);

        await store.PutAsync("a.tvcloud", _clock.GetUtcNow(), new byte[10], CancellationToken.None);
        var full = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.PutAsync("b.tvcloud", _clock.GetUtcNow(), new byte[10], CancellationToken.None));
        Assert.Equal(TuvimaCloudFailure.AccountFull, full.Failure);
    }

    [Fact]
    public async Task WhenTuvimaCloudCannotBeReached_ItSaysSoPlainly_AndEveryOtherDestinationIsUnaffected()
    {
        await TurnOnAsync();
        await EnableAsync(_remote.Id);
        _store.Unreachable = true;

        var run = await _orchestrator.RunAsync(CancellationToken.None);

        Assert.False(run.AllOk);
        Assert.Equal("Tuvima Cloud can't be reached right now.", run.Destinations.Single(item => item.Id == TuvimaCloudBackupDestination.DestinationId).Message);
        Assert.Equal("copied", run.Destinations.Single(item => item.Id == _remote.Id).Outcome);
        Assert.Equal("copied", run.Destinations.Single(item => item.Id == BackupDestinationIds.Local).Outcome);
        Assert.Single(_remote.Files);
        var failed = Assert.Single(await _repository.ListCopiesAsync(TuvimaCloudBackupDestination.DestinationId, 10, CancellationToken.None));
        Assert.Equal("failed", failed.State);
    }

    [Fact]
    public async Task AfterAFailedAttempt_TheAutomaticBackupWaitsADay_ThenTriesAgain()
    {
        await TurnOnAsync();
        _store.Unreachable = true;
        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.False(await _orchestrator.IsSealedBackupDueAsync(CancellationToken.None));
        _clock.Advance(TimeSpan.FromHours(25));
        Assert.True(await _orchestrator.IsSealedBackupDueAsync(CancellationToken.None));

        _store.Unreachable = false;
        var run = await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.Scheduled);
        Assert.True(run.AllOk);
        Assert.Single(_store.Blobs);
    }

    [Fact]
    public async Task WithoutAPlanThatIncludesIt_NothingIsSent_AndTheOwnerCannotTurnItOn()
    {
        await TurnOnAsync();
        _plan.Granted = false;

        var run = await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.Equal(TuvimaCloudBackupService.NeedsPlanMessage, run.Destinations.Single().Message);
        Assert.Equal(0, _store.PutCalls);
        Assert.Equal(TuvimaCloudBackupService.NeedsPlanMessage, await _manager.SetEnabledAsync(true, CancellationToken.None));
        Assert.Equal(TuvimaCloudBackupService.NeedsPlanMessage, await _manager.SetPassphraseAsync(new SetTuvimaCloudPassphraseRequest { Passphrase = Passphrase, UnderstandsNoRecovery = true }, CancellationToken.None));
        var status = await _manager.GetStatusAsync(CancellationToken.None);
        Assert.False(status.PlanAvailable);
        Assert.Equal("off", status.State);
    }

    [Fact]
    public async Task WithNoPassphraseSet_ItIsSkippedAsNotSetUp_AndCannotBeTurnedOn()
    {
        _plan.Granted = true;
        await EnableAsync(TuvimaCloudBackupDestination.DestinationId);

        var run = await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.Equal("skipped", run.Destinations.Single().Outcome);
        Assert.Equal(0, _store.PutCalls);
        await _settings.UpdateAsync(settings => settings.EnabledDestinations.Clear(), CancellationToken.None);
        Assert.Equal("Set a passphrase first.", await _manager.SetEnabledAsync(true, CancellationToken.None));
    }

    [Fact]
    public async Task TheOwnerMustConfirmThereIsNoRecovery_AndNeedsALongEnoughPassphrase()
    {
        _plan.Granted = true;

        var unconfirmed = await _manager.SetPassphraseAsync(new SetTuvimaCloudPassphraseRequest { Passphrase = Passphrase }, CancellationToken.None);
        var tooShort = await _manager.SetPassphraseAsync(new SetTuvimaCloudPassphraseRequest { Passphrase = "short", UnderstandsNoRecovery = true }, CancellationToken.None);

        Assert.Equal(TuvimaCloudBackupManager.ConfirmRecoveryMessage, unconfirmed);
        Assert.Contains("at least 8 characters", tooShort);
        Assert.Equal(CloudBackupKeyState.NotSet, _keys.GetState());
    }

    [Fact]
    public async Task TheKeyIsKept_NeverThePassphrase_AndTheKeyOpensTheBackupsItSeals()
    {
        _plan.Granted = true;

        var problem = await _manager.SetPassphraseAsync(new SetTuvimaCloudPassphraseRequest { Passphrase = Passphrase, UnderstandsNoRecovery = true }, CancellationToken.None);
        Assert.Null(problem);
        Assert.Null(await _manager.SetEnabledAsync(true, CancellationToken.None));
        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        Assert.Equal(CloudBackupKeyState.Ready, _keys.GetState());
        Assert.True(_sealer.Open(new MemoryStream(_store.Blobs.Single().Value.Bytes), Passphrase).IsOpened);
        foreach (var file in new[] { _config, _backups.BackupDirectory }.Where(Directory.Exists).SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)))
        {
            Assert.DoesNotContain(Passphrase, Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)));
        }

        var status = await _manager.GetStatusAsync(CancellationToken.None);
        Assert.Equal(TuvimaCloudPassphraseStates.Set, status.PassphraseState);
        Assert.Equal("ok", status.State);
        Assert.NotNull(status.LastBackupAt);
        Assert.Single(status.Backups);
    }

    [Fact]
    public async Task TheKeyNeverTravelsInTheSealedKeysBundleOfALocalBackup()
    {
        await TurnOnAsync();
        var other = new ConfigFolderSecretsStore(Path.Combine(_root, "other"), new FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32)));
        await _secrets.SetAsync(SecretOwner.Provider("some-provider"), new Dictionary<string, string> { ["api_key"] = "abc" });
        var bundle = SealedKeysBundle.Seal(_secrets, "4821");
        Directory.CreateDirectory(Path.Combine(_root, "bundle"));
        var zipPath = Path.Combine(_root, "bundle", "keys.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            await using var writer = zip.CreateEntry(SealedKeysBundle.EntryName).Open();
            await writer.WriteAsync(Encoding.UTF8.GetBytes(bundle));
        }

        using var archive = ZipFile.OpenRead(zipPath);
        var restored = SealedKeysBundle.Restore(archive, "4821", other);

        Assert.Contains(SecretOwner.Provider("some-provider").ToString(), restored.RestoredKeys);
        Assert.DoesNotContain(restored.RestoredKeys, item => item.Contains(CloudBackupKeyService.OwnerName, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheServerKey_TravelsOnlyInsideTheSealedCloudBackup()
    {
        await TurnOnAsync();
        await EnableAsync(_remote.Id);
        _serverKey.Key = Encoding.UTF8.GetBytes("pretend-server-private-key");

        await _orchestrator.RunAsync(CancellationToken.None);

        var opened = _sealer.Open(new MemoryStream(_store.Blobs.Single().Value.Bytes), Passphrase);
        using (var cloudArchive = new ZipArchive(new MemoryStream(opened.Plain!)))
        {
            var entry = Assert.IsType<ZipArchiveEntry>(cloudArchive.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName));
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("pretend-server-private-key", await reader.ReadToEndAsync());
        }

        using var plainArchive = new ZipArchive(new MemoryStream(_remote.Files.Single().Value));
        Assert.Null(plainArchive.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName));
        Assert.DoesNotContain(Directory.GetFiles(_backups.BackupDirectory), path =>
        {
            using var local = ZipFile.OpenRead(path);
            return local.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName) is not null;
        });
    }

    [Fact]
    public async Task WithNoServerKeyStoreYet_TheSealedBackupHoldsNoServerKey()
    {
        await TurnOnAsync();

        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);

        var opened = _sealer.Open(new MemoryStream(_store.Blobs.Single().Value.Bytes), Passphrase);
        using var archive = new ZipArchive(new MemoryStream(opened.Plain!));
        Assert.Null(archive.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName));
    }

    [Fact]
    public async Task TheCardStatus_SaysTuvimaCloudCannotBeReached_WithoutHidingTheLastBackup()
    {
        await TurnOnAsync();
        await _orchestrator.RunAsync(CancellationToken.None, BackupRunTrigger.CloudOnly);
        _store.Unreachable = true;

        var status = await _manager.GetStatusAsync(CancellationToken.None);

        Assert.False(status.Reachable);
        Assert.Equal("Tuvima Cloud can't be reached right now.", status.Message);
        Assert.NotNull(status.LastBackupAt);
        Assert.Equal("needs_attention", status.State);
    }

    [Fact]
    public async Task BackUpNow_RefusesPlainlyUntilCloudIsOnAndHasAPassphrase()
    {
        _plan.Granted = true;

        var (off, _) = await _manager.RunNowAsync(CancellationToken.None);
        await EnableAsync(TuvimaCloudBackupDestination.DestinationId);
        var (noPassphrase, _) = await _manager.RunNowAsync(CancellationToken.None);

        Assert.Equal("Turn on Tuvima Cloud first.", off);
        Assert.Equal("Set a passphrase first.", noPassphrase);
        Assert.Equal(0, _store.PutCalls);
    }

    [Fact]
    public async Task WhenTheKeyCannotBeOpenedOnThisComputer_TheOwnerIsToldToTypeThePassphraseAgain()
    {
        await TurnOnAsync();
        // The same key files read with another computer's install key: they exist, but cannot be opened here.
        var elsewhere = new CloudBackupKeyService(new ConfigFolderSecretsStore(_config, new FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32))));
        Assert.Equal(CloudBackupKeyState.CannotBeRead, elsewhere.GetState());
        Assert.Null(await elsewhere.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public void ThePassphraseHint_ComesFromTheStrengthRules_AndNothingIsStored()
    {
        var weak = TuvimaCloudBackupManager.Strength("password");
        var strong = TuvimaCloudBackupManager.Strength("plum seventeen harbor lantern quiet");

        Assert.False(TuvimaCloudBackupManager.Strength("abc").MeetsMinimum);
        Assert.Equal("weak", weak.Level);
        Assert.Equal("strong", strong.Level);
        Assert.Equal(CloudBackupKeyState.NotSet, _keys.GetState());
    }

    [Fact]
    public async Task WithTheStorageNotAvailableYet_EveryAttemptSaysItCannotBeReached()
    {
        var store = new ConfiguredTuvimaCloudBackupStorage(_configuration, _plan, () => _backups.BackupDirectory);

        var ex = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.ListAsync(CancellationToken.None));

        Assert.Equal(TuvimaCloudFailure.Unreachable, ex.Failure);
        Assert.Equal("Tuvima Cloud can't be reached right now.", ex.Message);
        Assert.Equal(TuvimaCloudStoreKinds.None, _configuration.Current.Store);
    }

    private async Task TurnOnAsync()
    {
        _plan.Granted = true;
        using var key = CloudBackupKey.TryImport(SharedKey.Value)!;
        await _keys.SaveAsync(key, CancellationToken.None);
        await EnableAsync(TuvimaCloudBackupDestination.DestinationId);
    }

    private Task EnableAsync(string id) => _settings.UpdateAsync(settings =>
    {
        if (!settings.EnabledDestinations.Contains(id))
        {
            settings.EnabledDestinations.Add(id);
        }
    }, CancellationToken.None);

    private void WriteConfig(TuvimaCloudBackupConfiguration configuration)
    {
        var path = Path.Combine(_config, "tuvima_cloud_backup.json");
        File.WriteAllText(path, JsonSerializer.Serialize(configuration));
        // Each write gets its own time, so the provider reads the file again even within one clock tick.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(++_configVersion));
    }

    private sealed class SpyPlan : ITuvimaPlanFeatures
    {
        public bool Granted { get; set; }

        public Task<bool> HasFeatureAsync(string feature, CancellationToken ct) => Task.FromResult(Granted && feature == TuvimaPlanFeatureNames.CloudBackup);
    }

    private sealed class SpyServerKey : ICloudBackupServerKeySource
    {
        public byte[]? Key { get; set; }

        public Task<byte[]?> GetPrivateKeyAsync(CancellationToken ct) => Task.FromResult(Key?.ToArray());
    }

    private sealed class SpyPublisher : INotificationPublisher
    {
        public List<NotificationRequest> Requests { get; } = [];

        public void Publish(NotificationRequest request) => Requests.Add(request);
    }

    private sealed class InlineRecorder : IRecurringTaskRecorder
    {
        public Task RecordAsync(string taskKey, Func<CancellationToken, Task<int?>> run, CancellationToken ct) => run(ct);
    }

    /// <summary>Tuvima ID's storage as a spy: keeps what it is given, counts the calls, and trims to the last five only when a copy is confirmed.</summary>
    private sealed class SpyStore : ITuvimaCloudBackupStore
    {
        public Dictionary<string, (byte[] Bytes, DateTimeOffset At)> Blobs { get; } = [];

        public bool Unreachable { get; set; }

        public int PutCalls { get; private set; }

        public Task<IReadOnlyList<TuvimaCloudBackup>> ListAsync(CancellationToken ct)
        {
            ThrowIfUnreachable();
            return Task.FromResult<IReadOnlyList<TuvimaCloudBackup>>([.. Blobs
                .Select(item => new TuvimaCloudBackup(item.Key, item.Value.At, item.Value.Bytes.Length))
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Name, StringComparer.Ordinal)]);
        }

        public Task<TuvimaCloudBackup> PutAsync(string name, DateTimeOffset createdAt, byte[] sealedBackup, CancellationToken ct)
        {
            ThrowIfUnreachable();
            PutCalls++;
            Blobs[name] = (sealedBackup, createdAt);
            return Task.FromResult(new TuvimaCloudBackup(name, createdAt, sealedBackup.Length));
        }

        public Task<byte[]> GetAsync(string name, CancellationToken ct)
        {
            ThrowIfUnreachable();
            return Task.FromResult(Blobs[name].Bytes);
        }

        public Task ConfirmAsync(string name, CancellationToken ct)
        {
            ThrowIfUnreachable();
            // Like the real storage: the oldest of the others make room once a copy is confirmed, and the confirmed copy itself always stays.
            foreach (var old in Blobs.Where(item => item.Key != name).OrderByDescending(item => item.Value.At).ThenByDescending(item => item.Key, StringComparer.Ordinal).Skip(4).Select(item => item.Key).ToList())
            {
                Blobs.Remove(old);
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(string name, CancellationToken ct)
        {
            ThrowIfUnreachable();
            Blobs.Remove(name);
            return Task.CompletedTask;
        }

        private void ThrowIfUnreachable()
        {
            if (Unreachable)
            {
                throw TuvimaCloudException.Unreachable();
            }
        }
    }

    /// <summary>An ordinary remote destination that keeps the plain file it is sent.</summary>
    private sealed class PlainRemote : IBackupDestination
    {
        private readonly Dictionary<string, (byte[] Bytes, DateTimeOffset At)> _files = [];

        public Dictionary<string, byte[]> Files => _files.ToDictionary(item => item.Key, item => item.Value.Bytes);

        public string Id => "plain-remote";

        public string Name => "Plain remote";

        public bool LeavesMachine => true;

        public bool IsConfigured => true;

        public Task<DestinationTestResult> TestAsync(CancellationToken ct) => Task.FromResult(new DestinationTestResult(true, "ok"));

        public async Task SendAsync(string name, Stream content, long length, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct);
            _files[name] = (buffer.ToArray(), DateTimeOffset.UtcNow);
        }

        public Task<IReadOnlyList<DestinationBackup>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DestinationBackup>>([.. _files.Select(item => new DestinationBackup(item.Key, item.Value.Bytes.Length, item.Value.At))]);

        public Task<Stream> FetchAsync(string name, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(_files[name].Bytes));

        public Task DeleteAsync(string name, CancellationToken ct)
        {
            _files.Remove(name);
            return Task.CompletedTask;
        }
    }
}
