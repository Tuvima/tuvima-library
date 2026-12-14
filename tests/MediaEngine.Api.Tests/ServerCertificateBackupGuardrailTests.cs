using System.IO.Compression;
using MediaEngine.Application.Backups;
using MediaEngine.Domain.Services.ServerCertificates;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Built-in HTTPS and router door spec B2: the server's certificate and its private key are never put in any backup. After a
/// restore Library asks for a new certificate.
/// </summary>
public sealed class ServerCertificateBackupGuardrailTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-cert-backup-{Guid.NewGuid():N}");

    public ServerCertificateBackupGuardrailTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task Backup_LeavesOutTheCertificateAndItsKey_WhereverTheKeyFolderIs()
    {
        var config = Path.Combine(_root, "config");
        // The default place (inside the protected key folder) and a key folder an owner moved inside the configuration folder.
        foreach (var folder in new[] { Path.Combine(config, ".keys", "server-certificate"), Path.Combine(config, "my-keys", "server-certificate") })
        {
            var store = new ServerCertificateStore(folder);
            store.CreateSigningRequest("k7x2m9q4tz.library.tuvima.app");
            await File.WriteAllTextAsync(Path.Combine(folder, ServerCertificateStore.CurrentFileName), "-----BEGIN PRIVATE KEY-----marker-----END PRIVATE KEY-----");
        }

        await File.WriteAllTextAsync(Path.Combine(config, "core.json"), "{}");
        using var database = BackupTestKit.OpenStore(Path.Combine(_root, "library.db"));

        var archivePath = await BackupTestKit.Service(database, config).CreateAsync(CancellationToken.None);

        using var archive = ZipFile.OpenRead(archivePath);
        Assert.NotNull(archive.GetEntry("config/core.json"));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("server-certificate", StringComparison.OrdinalIgnoreCase));
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain("PRIVATE KEY", reader.ReadToEnd(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RestoreRefusesAnArchiveThatCarriesACertificateKey()
    {
        var path = Path.Combine(_root, "with-certificate.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            archive.CreateEntry("config/.keys/server-certificate/current.pem");
        }

        var error = Assert.Throws<InvalidDataException>(() => RestoreArchiveValidator.Validate(path));
        Assert.Contains("secret", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
