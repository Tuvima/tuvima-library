using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using MediaEngine.Application.Backups;
using MediaEngine.Contracts.Setup;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Restore from Tuvima Cloud at setup (spec tuvima-cloud-backup D7 to D9, CB-WP3 and CB-WP4) over the real backup and restore pieces, with the stand-in
/// for Tuvima ID's storage and sign-in: machine A seals a backup into the cloud, a fresh install (machine B) signs in, opens it with the passphrase and
/// restores it exactly like an uploaded backup, and the server's key from the backup is handed on to be replaced.
/// </summary>
public sealed class TuvimaCloudRestoreTests : IDisposable
{
    private const string Passphrase = "correct horse battery staple";
    private const string Now = "2026-12-03T12:00:00.0000000+00:00";

    // Making a key takes about a second of deliberate work, so every test shares the one made here.
    private static readonly Lazy<string> SharedKey = new(() =>
    {
        using var key = new CloudBackupSealer().DeriveKey(Passphrase);
        return key.Export();
    });

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-cloud-restore-{Guid.NewGuid():N}");
    private readonly HandClock _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly CloudBackupSealer _sealer = new();
    private readonly List<IDisposable> _open = [];

    public TuvimaCloudRestoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var item in _open)
        {
            item.Dispose();
        }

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

    private string CloudFolder => Path.Combine(_root, "cloud");

    [Fact]
    public async Task ARestoreFromTuvimaCloud_OnAFreshInstall_BringsBackTheLibrary_AndHandsOnTheServerKey()
    {
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyBytes = serverKey.ExportPkcs8PrivateKey();
        await BackUpMachineAAsync(keyBytes);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);

        var prompt = await fresh.Restore.BeginSignInAsync(CancellationToken.None);
        var status = await fresh.Restore.CheckSignInAsync(prompt.SignInId, CancellationToken.None);
        var list = await fresh.Restore.ListBackupsAsync(prompt.SignInId, CancellationToken.None);

        Assert.Equal(SetupCloudSignInStatuses.SignedIn, status.Status);
        Assert.Equal(SetupCloudBackupListStates.Ready, list.State);
        var listed = Assert.Single(list.Backups);
        Assert.True(listed.SizeBytes > 0);

        var opened = await fresh.Restore.OpenAsync(prompt.SignInId, listed.Name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        Assert.Equal(SetupCloudOpenOutcomes.Opened, opened.Outcome);
        var inspection = opened.Inspection!;
        Assert.StartsWith("Holds 2 profiles and your settings", inspection.Warning, StringComparison.Ordinal);
        Assert.Equal("inspected", fresh.Onboarding.GetRestoreOperation(inspection.OperationId)?.Status);

        // Confirming is the ordinary restore; the plain copy that was made to check the backup (it holds the server's key) goes at once.
        var scheduled = fresh.Backups.ConfirmUploadedRestore(inspection.OperationId, fresh.Onboarding);
        Assert.True(scheduled.Scheduled);
        Assert.Empty(CloudCopies(fresh));

        fresh.Database.Dispose();
        DatabaseBackupService.ApplyPendingRestore(fresh.Config, fresh.DatabasePath);
        using var restored = BackupTestKit.OpenStore(fresh.DatabasePath);
        var sink = new SpyServerKey();
        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(restored), BackupTestKit.Codec(), fresh.Config, TimeProvider.System,
            NullLogger<PendingRestoreImportService>.Instance, sink, new RestoreImportGate()).ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.Imported, outcome);
        using var connection = restored.CreateConnection();
        Assert.Contains("Maya", connection.Query<string>("SELECT display_name FROM profiles;").ToArray());
        Assert.Equal(keyBytes, Assert.Single(sink.Installed));
    }

    [Fact]
    public async Task AWrongPassphrase_ChangesNothing_IsSlowed_AndTheRightOneThenOpensTheBackup()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);

        var wrong = await fresh.Restore.OpenAsync(signIn, name, "not the passphrase", TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        Assert.Equal(SetupCloudOpenOutcomes.WrongPassphrase, wrong.Outcome);
        Assert.Equal("That passphrase didn't open this backup. Try again.", wrong.Message);
        Assert.Equal(5, wrong.RetryAfterSeconds);
        Assert.Null(wrong.Inspection);
        Assert.False(Directory.Exists(fresh.BackupDirectory) && Directory.GetFiles(fresh.BackupDirectory).Length > 0);

        // Too soon: nothing is tried, and it does not count as another wrong passphrase.
        var tooSoon = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        Assert.Equal(SetupCloudOpenOutcomes.TooSoon, tooSoon.Outcome);
        Assert.InRange(tooSoon.RetryAfterSeconds, 1, 5);

        // The wait is kept in the configuration folder, so a restart of the Engine does not start it over.
        Assert.NotNull(new CloudRestoreAttemptThrottle(fresh.Configuration, () => fresh.Config, _clock).WaitFor(TuvimaCloudRestoreService.SetupClient));

        // A second wrong passphrase doubles the wait.
        _clock.Advance(TimeSpan.FromSeconds(6));
        var again = await fresh.Restore.OpenAsync(signIn, name, "still wrong", TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        Assert.Equal(SetupCloudOpenOutcomes.WrongPassphrase, again.Outcome);
        Assert.Equal(10, again.RetryAfterSeconds);

        _clock.Advance(TimeSpan.FromSeconds(11));
        var right = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        Assert.Equal(SetupCloudOpenOutcomes.Opened, right.Outcome);
        Assert.Null(new CloudRestoreAttemptThrottle(fresh.Configuration, () => fresh.Config, _clock).WaitFor(TuvimaCloudRestoreService.SetupClient));
    }

    [Fact]
    public async Task ADamagedBackup_IsRefusedInPlainWords_AndIsNotCountedAsAWrongPassphrase()
    {
        await BackUpMachineAAsync(null);
        var file = Directory.GetFiles(CloudFolder, "*.tvcloud").Single();
        var bytes = await File.ReadAllBytesAsync(file);
        bytes[bytes.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(file, bytes);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);

        var result = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        Assert.Equal(SetupCloudOpenOutcomes.Refused, result.Outcome);
        Assert.Equal(TuvimaCloudRestoreService.DamagedMessage, result.Message);
        Assert.Null(new CloudRestoreAttemptThrottle(fresh.Configuration, () => fresh.Config, _clock).WaitFor(TuvimaCloudRestoreService.SetupClient));
    }

    [Fact]
    public async Task AnAccountWithoutAPlan_IsToldSoPlainly()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: false);
        var prompt = await fresh.Restore.BeginSignInAsync(CancellationToken.None);
        await fresh.Restore.CheckSignInAsync(prompt.SignInId, CancellationToken.None);

        var list = await fresh.Restore.ListBackupsAsync(prompt.SignInId, CancellationToken.None);

        Assert.Equal(SetupCloudBackupListStates.NoPlan, list.State);
        Assert.Equal(TuvimaCloudRestoreService.NoPlanMessage, list.Message);
        Assert.Empty(list.Backups);
    }

    [Fact]
    public async Task AnAccountWithNoBackups_IsToldSoPlainly()
    {
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var prompt = await fresh.Restore.BeginSignInAsync(CancellationToken.None);
        await fresh.Restore.CheckSignInAsync(prompt.SignInId, CancellationToken.None);

        var list = await fresh.Restore.ListBackupsAsync(prompt.SignInId, CancellationToken.None);

        Assert.Equal(SetupCloudBackupListStates.NoBackups, list.State);
        Assert.Equal(TuvimaCloudRestoreService.NoBackupsMessage, list.Message);
    }

    [Fact]
    public async Task WhenTuvimaCloudCannotBeReached_TheScreenSaysSo_AndNothingElseIsAffected()
    {
        // Sign-in is not available yet (the default): starting it says so.
        var noSignIn = NewMachine("a", restoreSignIn: false, plan: true);
        var failure = await Assert.ThrowsAsync<CloudBackupException>(() => noSignIn.Restore.BeginSignInAsync(CancellationToken.None));
        Assert.Equal("Tuvima Cloud can't be reached right now.", failure.Message);

        // Signed in, but the storage is not reachable.
        var offline = NewMachine("b", restoreSignIn: true, plan: true, store: TuvimaCloudStoreKinds.None);
        var prompt = await offline.Restore.BeginSignInAsync(CancellationToken.None);
        await offline.Restore.CheckSignInAsync(prompt.SignInId, CancellationToken.None);
        var list = await offline.Restore.ListBackupsAsync(prompt.SignInId, CancellationToken.None);
        Assert.Equal(SetupCloudBackupListStates.Unreachable, list.State);
        Assert.Equal("Tuvima Cloud can't be reached right now.", list.Message);
    }

    [Fact]
    public async Task ASignInThatIsNotKnown_SendsThePersonBackToSignIn()
    {
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);

        var list = await fresh.Restore.ListBackupsAsync("not-a-sign-in", CancellationToken.None);
        var open = await fresh.Restore.OpenAsync("not-a-sign-in", "x.tvcloud", Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        Assert.Equal(SetupCloudBackupListStates.SignInNeeded, list.State);
        Assert.Equal(SetupCloudOpenOutcomes.SignInNeeded, open.Outcome);
    }

    [Fact]
    public async Task ACloudBackupMadeBeforeTheServerHadAKey_InstallsNoKey()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);
        var opened = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        fresh.Backups.ConfirmUploadedRestore(opened.Inspection!.OperationId, fresh.Onboarding);
        fresh.Database.Dispose();
        DatabaseBackupService.ApplyPendingRestore(fresh.Config, fresh.DatabasePath);
        using var restored = BackupTestKit.OpenStore(fresh.DatabasePath);
        var sink = new SpyServerKey();

        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(restored), BackupTestKit.Codec(), fresh.Config, TimeProvider.System, NullLogger<PendingRestoreImportService>.Instance, sink, new RestoreImportGate()).ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.Imported, outcome);
        Assert.Empty(sink.Installed);
    }

    [Fact]
    public async Task AServerKeyThatCannotBeKept_NeverUndoesTheRestore()
    {
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await BackUpMachineAAsync(serverKey.ExportPkcs8PrivateKey());
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);
        var opened = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        fresh.Backups.ConfirmUploadedRestore(opened.Inspection!.OperationId, fresh.Onboarding);
        fresh.Database.Dispose();
        DatabaseBackupService.ApplyPendingRestore(fresh.Config, fresh.DatabasePath);
        using var restored = BackupTestKit.OpenStore(fresh.DatabasePath);
        var log = new BackupTestKit.ListLogger<PendingRestoreImportService>();

        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(restored), BackupTestKit.Codec(), fresh.Config, TimeProvider.System, log,
            new SpyServerKey { Fail = new IOException("the keys folder is locked") }, new RestoreImportGate()).ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.Imported, outcome);
        Assert.Contains(log.Lines, line => line.Message.Contains("could not be put in place", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Lines, line => line.Message.Contains("locked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheOpenedCopy_IsKeptOnlyInAPrivateFolder_NeverListedRestoredByNameOrDownloadable()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);

        var opened = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        Assert.Equal(SetupCloudOpenOutcomes.Opened, opened.Outcome);
        var copy = Assert.Single(CloudCopies(fresh));
        Assert.False(Path.GetFileName(copy).StartsWith("tuvima-backup-", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(fresh.BackupDirectory));
        Assert.Empty(fresh.Backups.List());
        Assert.Throws<FileNotFoundException>(() => fresh.Backups.ResolveArchive(Path.GetFileName(copy)));
    }

    [Fact]
    public async Task OpeningAnotherBackup_RemovesTheCopyOfTheEarlierOne()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);
        await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        var first = Assert.Single(CloudCopies(fresh));

        await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        var second = Assert.Single(CloudCopies(fresh));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task WhenSetupEnds_OrTheEngineNextStarts_AnUnconfirmedCopyIsGone()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);
        await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        Assert.Single(CloudCopies(fresh));

        fresh.Backups.DiscardCloudCopies();
        Assert.Empty(CloudCopies(fresh));

        await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        Assert.Single(CloudCopies(fresh));
        DatabaseBackupService.ApplyPendingRestore(fresh.Config, fresh.DatabasePath);
        Assert.Empty(CloudCopies(fresh));
    }

    [Fact]
    public async Task WhenTheSignInExpires_TheCopyItOpenedIsRemoved()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);
        await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);
        Assert.Single(CloudCopies(fresh));

        _clock.Advance(TimeSpan.FromMinutes(31));
        var list = await fresh.Restore.ListBackupsAsync(signIn, CancellationToken.None);

        Assert.Equal(SetupCloudBackupListStates.SignInNeeded, list.State);
        Assert.Empty(CloudCopies(fresh));
    }

    [Fact]
    public async Task TwoTriesAtOnce_CannotBothGetPastTheWait()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);

        var tries = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
            fresh.Restore.OpenAsync(signIn, name, $"wrong {index}", TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None)));

        Assert.Equal(1, tries.Count(result => result.Outcome == SetupCloudOpenOutcomes.WrongPassphrase));
        Assert.Equal(3, tries.Count(result => result.Outcome == SetupCloudOpenOutcomes.TooSoon));
    }

    [Fact]
    public async Task AFileThatMerelyHoldsAServerKeyEntry_IsNeverTrustedForAKey_OnlyABackupOpenedFromTuvimaCloudIs()
    {
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var fresh = NewMachine("b", restoreSignIn: false, plan: false);
        var archive = await fresh.Backups.CreateAsync(CancellationToken.None);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            using var entry = zip.CreateEntry(TuvimaCloudBackupService.ServerKeyEntryName).Open();
            entry.Write(serverKey.ExportPkcs8PrivateKey());
        }

        await using var upload = File.OpenRead(archive);
        var inspection = await fresh.Backups.UploadAndInspectAsync(upload, "a-backup.zip", fresh.Onboarding, CancellationToken.None);
        fresh.Backups.ConfirmUploadedRestore(inspection.OperationId, fresh.Onboarding);
        fresh.Database.Dispose();
        DatabaseBackupService.ApplyPendingRestore(fresh.Config, fresh.DatabasePath);
        using var restored = BackupTestKit.OpenStore(fresh.DatabasePath);
        var sink = new SpyServerKey();

        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(restored), BackupTestKit.Codec(), fresh.Config, TimeProvider.System, NullLogger<PendingRestoreImportService>.Instance, sink, new RestoreImportGate()).ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.Imported, outcome);
        Assert.Empty(sink.Installed);
    }

    [Fact]
    public async Task WhenTheImportOfACloudRestoreFails_TheStagedCopyWithTheServerKeyIsRemoved_ButAnUploadedOneIsKept()
    {
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await BackUpMachineAAsync(serverKey.ExportPkcs8PrivateKey());
        var cloud = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(cloud);
        var opened = await cloud.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, cloud.Onboarding, CancellationToken.None);
        cloud.Backups.ConfirmUploadedRestore(opened.Inspection!.OperationId, cloud.Onboarding);

        var upload = NewMachine("c", restoreSignIn: false, plan: false);
        var archive = await upload.Backups.CreateAsync(CancellationToken.None);
        await using (var stream = File.OpenRead(archive))
        {
            var inspection = await upload.Backups.UploadAndInspectAsync(stream, "a-backup.zip", upload.Onboarding, CancellationToken.None);
            upload.Backups.ConfirmUploadedRestore(inspection.OperationId, upload.Onboarding);
        }

        Assert.Empty(FailTheImport(cloud));
        Assert.Single(FailTheImport(upload));
    }

    [Fact]
    public async Task WhenTheCopyCannotBeStaged_ThePersonIsToldInPlainWords_NotAnError()
    {
        await BackUpMachineAAsync(null);
        var fresh = NewMachine("b", restoreSignIn: true, plan: true);
        var (signIn, name) = await SignInAndPickAsync(fresh);
        Directory.CreateDirectory(fresh.BackupDirectory);
        await File.WriteAllTextAsync(Path.Combine(fresh.BackupDirectory, DatabaseBackupService.CloudStagingFolderName), "in the way");

        var result = await fresh.Restore.OpenAsync(signIn, name, Passphrase, TuvimaCloudRestoreService.SetupClient, fresh.Onboarding, CancellationToken.None);

        Assert.Equal(SetupCloudOpenOutcomes.Refused, result.Outcome);
        Assert.Contains("could not be staged", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside.tvcloud")]
    [InlineData("..\\outside.tvcloud")]
    [InlineData("sub/../../outside.tvcloud")]
    [InlineData("/etc/outside.tvcloud")]
    [InlineData("C:\\outside.tvcloud")]
    [InlineData("..")]
    [InlineData("outside.zip")]
    [InlineData("")]
    public async Task TheStandInStore_ReadsAndDeletesOnlyBackupNamesOfItsOwnShape_NeverAPathOutsideItsFolder(string name)
    {
        var machine = NewMachine("b", restoreSignIn: true, plan: true);
        var plan = new StandInTuvimaPlanFeatures(machine.Configuration);
        var store = new StandInFolderTuvimaCloudBackupStorage(CloudFolder, machine.Configuration, plan);
        Directory.CreateDirectory(CloudFolder);
        var outside = Path.Combine(_root, "outside.tvcloud");
        await File.WriteAllTextAsync(outside, "not yours to read");

        var read = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.GetAsync(name, CancellationToken.None));
        var delete = await Assert.ThrowsAsync<TuvimaCloudException>(() => store.DeleteAsync(name, CancellationToken.None));

        Assert.Equal(TuvimaCloudFailure.NotFound, read.Failure);
        Assert.Equal(TuvimaCloudFailure.NotFound, delete.Failure);
        Assert.True(File.Exists(outside));
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------------------------

    private static string[] CloudCopies(Machine machine)
    {
        var folder = Path.Combine(machine.BackupDirectory, DatabaseBackupService.CloudStagingFolderName);
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    /// <summary>Applies the scheduled restore, takes the staged backup file away so the import fails, and returns the staging folders still on disk.</summary>
    private static string[] FailTheImport(Machine machine)
    {
        machine.Database.Dispose();
        DatabaseBackupService.ApplyPendingRestore(machine.Config, machine.DatabasePath);
        foreach (var staged in Directory.GetDirectories(machine.BackupDirectory, "pending-*"))
        {
            File.Delete(Path.Combine(staged, "backup.zip"));
        }

        using var restored = BackupTestKit.OpenStore(machine.DatabasePath);
        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(restored), BackupTestKit.Codec(), machine.Config, TimeProvider.System, NullLogger<PendingRestoreImportService>.Instance, new SpyServerKey(), new RestoreImportGate()).ImportIfPending();
        Assert.Equal(PendingRestoreImportOutcome.Failed, outcome);
        return Directory.GetDirectories(machine.BackupDirectory, "pending-*");
    }

    private async Task<(string SignIn, string Name)> SignInAndPickAsync(Machine machine)
    {
        var prompt = await machine.Restore.BeginSignInAsync(CancellationToken.None);
        await machine.Restore.CheckSignInAsync(prompt.SignInId, CancellationToken.None);
        var list = await machine.Restore.ListBackupsAsync(prompt.SignInId, CancellationToken.None);
        return (prompt.SignInId, list.Backups[0].Name);
    }

    /// <summary>Machine A: a Library with two profiles seals a backup (with its server key, when it has one) into the stand-in cloud.</summary>
    private async Task BackUpMachineAAsync(byte[]? serverKey)
    {
        var machine = NewMachine("a", restoreSignIn: false, plan: true);
        using (var connection = machine.Database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO profiles(id,display_name,avatar_color,role,created_at) VALUES(@id,'Maya','#7C4DFF','Administrator',@now);",
                new { id = Guid.NewGuid(), now = Now });
        }

        var keys = new CloudBackupKeyService(new ConfigFolderSecretsStore(machine.Config, new FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32))));
        using (var key = CloudBackupKey.TryImport(SharedKey.Value))
        {
            await keys.SaveAsync(key!, CancellationToken.None);
        }

        var plan = new StandInTuvimaPlanFeatures(machine.Configuration);
        var cloud = new TuvimaCloudBackupService(
            _sealer, keys, new StandInFolderTuvimaCloudBackupStorage(CloudFolder, machine.Configuration, plan), plan,
            new FixedServerKey(serverKey), machine.Configuration, _clock);
        var archive = await machine.Backups.CreateAsync(CancellationToken.None);
        await using var stream = File.OpenRead(archive);
        await cloud.SendSealedAsync(stream, CancellationToken.None);
        machine.Database.Dispose();
    }

    private Machine NewMachine(string name, bool restoreSignIn, bool plan, string store = TuvimaCloudStoreKinds.StandInFolder)
    {
        var config = Path.Combine(_root, name, "config");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "core.json"), $"{{\"server_name\":\"{name}\"}}");
        File.WriteAllText(
            Path.Combine(config, "tuvima_cloud_backup.json"),
            JsonSerializer.Serialize(new
            {
                store,
                stand_in_folder = CloudFolder,
                stand_in_plan_features = plan ? new[] { TuvimaPlanFeatureNames.CloudBackup } : [],
                restore_sign_in = restoreSignIn ? TuvimaCloudRestoreSignInKinds.StandIn : TuvimaCloudRestoreSignInKinds.None,
            }));
        var databasePath = Path.Combine(_root, name, "library.db");
        var database = BackupTestKit.OpenStore(databasePath);
        _open.Add(database);
        var configuration = new TuvimaCloudBackupConfigurationProvider(() => config);
        var planFeatures = new StandInTuvimaPlanFeatures(configuration);
        var cloudStore = new ConfiguredTuvimaCloudBackupStorage(configuration, planFeatures, () => CloudFolder);
        var backups = BackupTestKit.Service(database, config);
        var restore = new TuvimaCloudRestoreService(
            new StandInTuvimaCloudRestoreSignIn(configuration, cloudStore, _clock),
            _sealer,
            new CloudRestoreAttemptThrottle(configuration, () => config, _clock),
            backups,
            configuration,
            _clock);
        return new Machine(config, databasePath, database, configuration, backups, new OnboardingRepository(database), restore);
    }

    private sealed record Machine(
        string Config,
        string DatabasePath,
        DatabaseConnection Database,
        TuvimaCloudBackupConfigurationProvider Configuration,
        DatabaseBackupService Backups,
        OnboardingRepository Onboarding,
        TuvimaCloudRestoreService Restore)
    {
        public string BackupDirectory => Backups.BackupDirectory;
    }

    private sealed class FixedServerKey(byte[]? key) : ICloudBackupServerKeySource
    {
        public Task<byte[]?> GetPrivateKeyAsync(CancellationToken ct) => Task.FromResult(key is null ? null : (byte[]?)key.Clone());
    }

    private sealed class SpyServerKey : ICloudRestoredServerKey
    {
        public List<byte[]> Installed { get; } = [];

        public Exception? Fail { get; init; }

        public void InstallRestoredKey(byte[] privateKeyPkcs8)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            Installed.Add((byte[])privateKeyPkcs8.Clone());
        }

        public Task<TimeSpan?> RotatePendingAsync(CancellationToken ct) => Task.FromResult<TimeSpan?>(null);
    }

    private sealed class HandClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
