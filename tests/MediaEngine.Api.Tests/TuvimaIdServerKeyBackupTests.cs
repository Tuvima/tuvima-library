using System.IO.Compression;
using MediaEngine.Api.Services.Backups;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Storage.Secrets;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Spec tuvima-id-sign-in A13 and backup D15/D16: the server's Tuvima ID private key travels only in the sealed keys bundle ("Include keys" with a
/// 4-digit PIN). A normal backup never carries it, and a restore without it leaves the server needing a new link.
/// </summary>
public sealed class TuvimaIdServerKeyBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-id-key-backup-{Guid.NewGuid():N}");

    private ConfigFolderSecretsStore Store(string machine) =>
        new(Path.Combine(_root, machine, "config"), new FileSecretsRootKey(Path.Combine(_root, machine, "data", "root.key")));

    private async Task<(string Archive, string Thumbprint, string Pkcs8)> BackupAsync(string? pin)
    {
        var secrets = Store("a");
        var keys = new TuvimaIdServerKeys(secrets);
        using var key = await keys.GetOrCreateAsync();
        Directory.CreateDirectory(Path.Combine(_root, "a", "config"));
        File.WriteAllText(Path.Combine(_root, "a", "config", "core.json"), "{}");
        var database = BackupTestKit.OpenStore(Path.Combine(_root, "a.db"));
        var service = BackupTestKit.Service(database, Path.Combine(_root, "a", "config"), secrets: secrets);
        var archive = await service.CreateAsync(CancellationToken.None, pin);
        return (archive, TuvimaIdJose.Thumbprint(key), Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
    }

    [Fact]
    public async Task ANormalBackup_NeverCarriesTheServerKey()
    {
        var (archivePath, _, pkcs8) = await BackupAsync(pin: null);

        using var archive = ZipFile.OpenRead(archivePath);
        Assert.Null(archive.GetEntry(SealedKeysBundle.EntryName));
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain(pkcs8, reader.ReadToEnd(), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains(TuvimaIdServerKeys.OwnerName, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSealedKeysBundle_CarriesTheServerKey_AndTheRightPinPutsItBackOnAnotherComputer()
    {
        var (archivePath, thumbprint, pkcs8) = await BackupAsync("4821");
        var other = Store("b");

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain(pkcs8, reader.ReadToEnd(), StringComparison.Ordinal);
        }

        var outcome = SealedKeysBundle.Restore(archive, "4821", other);

        Assert.Equal(KeysRestoreOutcome.Restored, outcome.Status);
        var restored = new TuvimaIdServerKeys(other);
        using var key = await restored.LoadAsync();
        Assert.NotNull(key);
        Assert.Equal(thumbprint, TuvimaIdJose.Thumbprint(key));
    }

    [Fact]
    public async Task ARestoreWithoutTheKey_LeavesTheOtherComputerWithNoKey()
    {
        var (archivePath, _, _) = await BackupAsync("4821");
        var other = Store("b");

        using var archive = ZipFile.OpenRead(archivePath);
        var outcome = SealedKeysBundle.Restore(archive, "0000", other);

        Assert.Equal(KeysRestoreOutcome.PinWrong, outcome.Status);
        Assert.Equal(TuvimaIdKeyState.Missing, await new TuvimaIdServerKeys(other).GetStateAsync());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of this test's own temporary folder: a file another process still holds open only leaves a stray temp folder, never a wrong result.
        }
    }
}
