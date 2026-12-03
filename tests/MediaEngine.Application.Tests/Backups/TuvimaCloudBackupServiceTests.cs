using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.Backups;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage.Secrets;

namespace MediaEngine.Application.Tests.Backups;

/// <summary>
/// The Tuvima Cloud backup logic (spec tuvima-cloud-backup, CB-WP2) over a hand-written spy for Tuvima ID's storage and plan proof: sealed before it leaves,
/// the last five kept with the oldest replaced, the size caps checked before anything is sent, and plain messages when the cloud cannot be reached or the plan
/// does not include it.
/// </summary>
public sealed class TuvimaCloudBackupServiceTests : IDisposable
{
    private const string Passphrase = "correct horse battery staple";

    // Making a key takes a second of deliberate work, so every test shares the one made here and saves it into its own keys store.
    private static readonly Lazy<string> SharedKey = new(() =>
    {
        using var key = new CloudBackupSealer().DeriveKey(Passphrase);
        return key.Export();
    });

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-cloud-service-{Guid.NewGuid():N}");
    private readonly CloudBackupSealer _sealer = new();
    private readonly CloudBackupKeyService _keys;
    private readonly SpyPlan _plan = new() { Granted = true };
    private readonly SpyStore _store = new();
    private readonly SpyServerKey _serverKey = new();
    private readonly HandClock _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly TuvimaCloudBackupConfigurationProvider _configuration;
    private readonly TuvimaCloudBackupService _service;
    private int _configVersion;

    public TuvimaCloudBackupServiceTests()
    {
        Directory.CreateDirectory(_root);
        _keys = new CloudBackupKeyService(new ConfigFolderSecretsStore(_root, new FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32))));
        _configuration = new TuvimaCloudBackupConfigurationProvider(() => _root);
        _service = new TuvimaCloudBackupService(_sealer, _keys, _store, _plan, _serverKey, _configuration, _clock);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder a test left behind is cleaned by the system later; nothing depends on it.
        }
        catch (UnauthorizedAccessException)
        {
            // Same: a locked temp folder is not a test failure.
        }
    }

    [Fact]
    public async Task ASealedBackup_OpensOnlyWithThePassphrase_AndLeavesNothingReadableInTheStore()
    {
        await SetPassphraseAsync();

        var sent = await _service.SendSealedAsync(Archive(), CancellationToken.None);

        var blob = Assert.Single(_store.Blobs);
        Assert.Equal(sent.Name, blob.Key);
        Assert.EndsWith(TuvimaCloudBackupService.Extension, sent.Name);
        Assert.DoesNotContain("manifest.json", Encoding.Latin1.GetString(blob.Value.Bytes));
        Assert.True(_sealer.Open(new MemoryStream(blob.Value.Bytes), Passphrase).IsOpened);
        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, _sealer.Open(new MemoryStream(blob.Value.Bytes), "not the passphrase at all").Status);
        Assert.Equal(blob.Value.Bytes.Length, sent.SizeBytes);
    }

    [Fact]
    public async Task TheServerKey_IsSealedInWithTheArchive_WhenThereIsOne()
    {
        await SetPassphraseAsync();
        _serverKey.Key = Encoding.UTF8.GetBytes("pretend-server-private-key");

        await _service.SendSealedAsync(Archive(), CancellationToken.None);

        var opened = _sealer.Open(new MemoryStream(_store.Blobs.Single().Value.Bytes), Passphrase);
        using var archive = new ZipArchive(new MemoryStream(opened.Plain!));
        var entry = Assert.IsType<ZipArchiveEntry>(archive.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName));
        using var reader = new StreamReader(entry.Open());
        Assert.Equal("pretend-server-private-key", await reader.ReadToEndAsync());
        Assert.NotNull(archive.GetEntry("manifest.json"));
    }

    [Fact]
    public async Task WithNoServerKey_TheSealedBackupHoldsTheArchiveAlone()
    {
        await SetPassphraseAsync();

        await _service.SendSealedAsync(Archive(), CancellationToken.None);

        var opened = _sealer.Open(new MemoryStream(_store.Blobs.Single().Value.Bytes), Passphrase);
        using var archive = new ZipArchive(new MemoryStream(opened.Plain!));
        Assert.Null(archive.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName));
    }

    [Fact]
    public async Task TheSixthBackup_ReplacesTheOldest_OnceTheNewCopyIsConfirmed()
    {
        await SetPassphraseAsync();
        var names = new List<string>();
        SealedSendResult last = null!;
        for (var i = 0; i < 6; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            last = await _service.SendSealedAsync(Archive(), CancellationToken.None);
            names.Add(last.Name);
        }

        Assert.Equal(5, _store.Blobs.Count);
        Assert.DoesNotContain(names[0], _store.Blobs.Keys);
        Assert.Contains(names[5], _store.Blobs.Keys);
        Assert.Equal([names[0]], last.Removed);
    }

    [Fact]
    public async Task WhenTheStoredCopyFailsItsCheck_TheDamagedCopyIsRemoved_AndNothingOlderIsDeleted()
    {
        await SetPassphraseAsync();
        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(5));
            await _service.SendSealedAsync(Archive(), CancellationToken.None);
        }

        var before = _store.Blobs.Keys.ToHashSet();
        _store.DamageNextCopy = true;
        _clock.Advance(TimeSpan.FromMinutes(5));

        var ex = await Assert.ThrowsAsync<CloudBackupException>(() => _service.SendSealedAsync(Archive(), CancellationToken.None));

        Assert.Contains("damaged", ex.Message);
        Assert.Equal(before, _store.Blobs.Keys.ToHashSet());
        Assert.Single(_store.Deleted);
        Assert.DoesNotContain(_store.Deleted[0], before);
    }

    [Fact]
    public async Task ACopyDatedLaterThanTheNewOne_NeverCostsTheNewCopy()
    {
        await SetPassphraseAsync();
        var skewed = _clock.GetUtcNow().AddDays(30);
        for (var i = 1; i <= 5; i++)
        {
            _store.Blobs[$"tuvima-backup-future-{i}.tvcloud"] = ([1, 2, 3], skewed.AddMinutes(i));
        }

        var sent = await _service.SendSealedAsync(Archive(), CancellationToken.None);

        Assert.Contains(sent.Name, _store.Blobs.Keys);
        Assert.Equal(5, _store.Blobs.Count);
        Assert.DoesNotContain("tuvima-backup-future-1.tvcloud", _store.Blobs.Keys);
        Assert.Single(sent.Removed);
    }

    [Fact]
    public async Task ABackupSentTwiceInOneSecond_IsKeptAsTwoCopies_NotOverwritten()
    {
        await SetPassphraseAsync();

        var first = await _service.SendSealedAsync(Archive(), CancellationToken.None);
        var second = await _service.SendSealedAsync(Archive(), CancellationToken.None);

        Assert.NotEqual(first.Name, second.Name);
        Assert.Equal(2, _store.Blobs.Count);
    }

    [Fact]
    public async Task ABackupOverThePerBackupCap_IsRefusedBeforeSending_InPlainWords()
    {
        await SetPassphraseAsync();
        WriteConfig(new TuvimaCloudBackupConfiguration { MaxBackupBytes = 200, MaxAccountBytes = 1000 });

        var ex = await Assert.ThrowsAsync<CloudBackupException>(() => _service.SendSealedAsync(Archive(), CancellationToken.None));

        Assert.Contains("more than Tuvima Cloud keeps for one backup", ex.Message);
        Assert.Contains("Nothing was sent.", ex.Message);
        Assert.Equal(0, _store.PutCalls);
    }

    [Fact]
    public async Task ABackupThatWouldTakeTheAccountOverItsCap_IsRefusedBeforeSending()
    {
        await SetPassphraseAsync();
        await _service.SendSealedAsync(Archive(), CancellationToken.None);
        var size = _store.Blobs.Single().Value.Bytes.Length;
        WriteConfig(new TuvimaCloudBackupConfiguration { MaxBackupBytes = size + (size / 2), MaxAccountBytes = size + (size / 2) });
        _clock.Advance(TimeSpan.FromMinutes(5));

        var ex = await Assert.ThrowsAsync<CloudBackupException>(() => _service.SendSealedAsync(Archive(), CancellationToken.None));

        Assert.Contains("no room for another backup", ex.Message);
        Assert.Equal(1, _store.PutCalls);
    }

    [Fact]
    public async Task WhenTuvimaCloudCannotBeReached_ItSaysSoInPlainWords()
    {
        await SetPassphraseAsync();
        _store.Unreachable = true;

        var ex = await Assert.ThrowsAsync<CloudBackupException>(() => _service.SendSealedAsync(Archive(), CancellationToken.None));
        var test = await _service.TestAsync(CancellationToken.None);

        Assert.Equal("Tuvima Cloud can't be reached right now.", ex.Message);
        Assert.False(test.Success);
        Assert.Equal("Tuvima Cloud can't be reached right now.", test.Message);
    }

    [Fact]
    public async Task WithoutAPlanThatIncludesIt_NothingIsSent()
    {
        await SetPassphraseAsync();
        _plan.Granted = false;

        var ex = await Assert.ThrowsAsync<CloudBackupException>(() => _service.SendSealedAsync(Archive(), CancellationToken.None));

        Assert.Equal(TuvimaCloudBackupService.NeedsPlanMessage, ex.Message);
        Assert.Equal(0, _store.PutCalls);
        Assert.False((await _service.TestAsync(CancellationToken.None)).Success);
    }

    [Fact]
    public async Task WithNoPassphraseSet_NothingIsSent_AndTheDestinationIsNotConfigured()
    {
        Assert.False(_service.IsConfigured);

        var ex = await Assert.ThrowsAsync<CloudBackupException>(() => _service.SendSealedAsync(Archive(), CancellationToken.None));

        Assert.Equal(TuvimaCloudBackupService.NeedsPassphraseMessage, ex.Message);
        Assert.Equal(0, _store.PutCalls);
    }

    [Fact]
    public void TheServiceReadsItsPaceFromTheConfig_WeeklyAndADayAfterAFailure()
    {
        Assert.Equal(TimeSpan.FromDays(7), _service.Every);
        Assert.Equal(TimeSpan.FromHours(24), _service.RetryAfter);
    }

    [Fact]
    public async Task TheStandInStorage_EnforcesTheCapsAndThePlanItself()
    {
        var store = new StandInFolderTuvimaCloudBackupStorage(Path.Combine(_root, "stand-in"), _configuration, _plan);
        _plan.Granted = false;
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
    public async Task TheStandInStorage_RemovesNothingOlderUntilTheNewCopyIsConfirmed_ThenKeepsTheLastFive()
    {
        var store = new StandInFolderTuvimaCloudBackupStorage(Path.Combine(_root, "stand-in-five"), _configuration, _plan);
        for (var i = 1; i <= 6; i++)
        {
            await store.PutAsync($"tuvima-backup-{i}.tvcloud", _clock.GetUtcNow().AddMinutes(i), [1, 2, 3], CancellationToken.None);
            Assert.Equal(i, (await store.ListAsync(CancellationToken.None)).Count);
            await store.ConfirmAsync($"tuvima-backup-{i}.tvcloud", CancellationToken.None);
        }

        var held = await store.ListAsync(CancellationToken.None);

        Assert.Equal(5, held.Count);
        Assert.DoesNotContain(held, item => item.Name == "tuvima-backup-1.tvcloud");
        Assert.Equal("tuvima-backup-6.tvcloud", held[0].Name);
    }

    [Fact]
    public async Task WithTheStorageNotAvailableYet_EveryAttemptSaysItCannotBeReached()
    {
        var store = new ConfiguredTuvimaCloudBackupStorage(_configuration, _plan, () => Path.Combine(_root, "default-stand-in"));

        var ex = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.ListAsync(CancellationToken.None));

        Assert.Equal(TuvimaCloudFailure.Unreachable, ex.Failure);
        Assert.Equal(TuvimaCloudException.UnreachableMessage, ex.Message);
        Assert.Equal(TuvimaCloudStoreKinds.None, _configuration.Current.Store);
    }

    [Fact]
    public async Task TheStandInStorage_KeepsItsBlobsInTheFolderItIsGiven_NotInTheConfigFolder()
    {
        var defaultFolder = Path.Combine(_root, "data", TuvimaCloudBackupService.StandInFolderName);
        WriteConfig(new TuvimaCloudBackupConfiguration { Store = TuvimaCloudStoreKinds.StandInFolder });
        var store = new ConfiguredTuvimaCloudBackupStorage(_configuration, _plan, () => defaultFolder);

        await store.PutAsync("a.tvcloud", _clock.GetUtcNow(), [1, 2, 3], CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(defaultFolder, "a.tvcloud")));
        Assert.DoesNotContain(Directory.EnumerateFiles(_root, "*.tvcloud", SearchOption.TopDirectoryOnly), _ => true);
    }

    [Fact]
    public async Task TheStandInPlanProof_GrantsOnlyWhatTheConfigListsAndNothingByDefault()
    {
        var proof = new StandInTuvimaPlanFeatures(_configuration);
        Assert.False(await proof.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, CancellationToken.None));

        WriteConfig(new TuvimaCloudBackupConfiguration { StandInPlanFeatures = [TuvimaPlanFeatureNames.CloudBackup] });

        Assert.True(await proof.HasFeatureAsync(TuvimaPlanFeatureNames.CloudBackup, CancellationToken.None));
    }

    private async Task SetPassphraseAsync()
    {
        using var key = CloudBackupKey.TryImport(SharedKey.Value)!;
        await _keys.SaveAsync(key, CancellationToken.None);
    }

    private static MemoryStream Archive()
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
            writer.Write("{\"settings\":\"" + new string('s', 600) + "\"}");
        }

        bytes.Position = 0;
        return bytes;
    }

    private void WriteConfig(TuvimaCloudBackupConfiguration configuration)
    {
        var path = Path.Combine(_root, "tuvima_cloud_backup.json");
        File.WriteAllText(path, JsonSerializer.Serialize(configuration));
        // Each write gets its own time, so the provider reads the file again even within one clock tick.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(++_configVersion));
    }

    private sealed class HandClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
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

    /// <summary>Tuvima ID's storage as a spy: keeps what it is given, counts the calls, and trims to the last five only when a copy is confirmed.</summary>
    private sealed class SpyStore : ITuvimaCloudBackupStore
    {
        public Dictionary<string, (byte[] Bytes, DateTimeOffset At)> Blobs { get; } = [];

        public bool Unreachable { get; set; }

        /// <summary>When set, the next copy is stored with a flipped byte, as if it had been damaged on the way.</summary>
        public bool DamageNextCopy { get; set; }

        public int KeepLast { get; set; } = 5;

        public List<string> Deleted { get; } = [];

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
            var stored = sealedBackup.ToArray();
            if (DamageNextCopy)
            {
                stored[stored.Length / 2] ^= 0x01;
                DamageNextCopy = false;
            }

            Blobs[name] = (stored, createdAt);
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
            foreach (var old in Blobs.Where(item => item.Key != name).OrderByDescending(item => item.Value.At).ThenByDescending(item => item.Key, StringComparer.Ordinal).Skip(KeepLast - 1).Select(item => item.Key).ToList())
            {
                Blobs.Remove(old);
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(string name, CancellationToken ct)
        {
            ThrowIfUnreachable();
            Deleted.Add(name);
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
}
