using System.Text;
using MediaEngine.Application.Backups;

namespace MediaEngine.Application.Tests.Backups;

/// <summary>
/// The key a passphrase makes (CB-WP2): sealing with it gives the same envelope as sealing with the passphrase, so the weekly backup can run without the
/// passphrase being kept and the owner can still open every copy with the passphrase alone.
/// </summary>
public sealed class CloudBackupKeyTests
{
    private const string Passphrase = "correct horse battery staple";
    private static readonly byte[] Plain = Encoding.UTF8.GetBytes("a backup archive: settings, progress, corrections " + new string('y', 2000));

    private static readonly Lazy<string> Exported = new(() =>
    {
        using var key = new CloudBackupSealer().DeriveKey(Passphrase);
        return key.Export();
    });

    private readonly CloudBackupSealer _sealer = new();

    [Fact]
    public void ABackupSealedWithTheKey_OpensWithThePassphrase()
    {
        using var key = CloudBackupKey.TryImport(Exported.Value)!;

        var sealedBytes = _sealer.Seal(new MemoryStream(Plain), key);
        var opened = _sealer.Open(new MemoryStream(sealedBytes), Passphrase);

        Assert.Equal(CloudBackupOpenStatus.Opened, opened.Status);
        Assert.Equal(Plain, opened.Plain);
        Assert.Equal(CloudBackupOpenStatus.WrongPassphrase, _sealer.Open(new MemoryStream(sealedBytes), "another passphrase entirely").Status);
    }

    [Fact]
    public void EachBackupSealedWithTheSameKey_UsesAFreshNonce_SoTwoCopiesNeverMatch()
    {
        using var key = CloudBackupKey.TryImport(Exported.Value)!;

        var first = _sealer.Seal(new MemoryStream(Plain), key);
        var second = _sealer.Seal(new MemoryStream(Plain), key);

        Assert.NotEqual(first, second);
        Assert.NotEqual(first.AsSpan(48, 12).ToArray(), second.AsSpan(48, 12).ToArray());
    }

    [Fact]
    public void ATamperedBackupSealedWithTheKey_IsRefused()
    {
        using var key = CloudBackupKey.TryImport(Exported.Value)!;
        var sealedBytes = _sealer.Seal(new MemoryStream(Plain), key);
        sealedBytes[200] ^= 0x01;

        Assert.Equal(CloudBackupOpenStatus.Damaged, _sealer.Open(new MemoryStream(sealedBytes), Passphrase).Status);
    }

    [Fact]
    public void TheKey_SurvivesBeingKeptAsText_AndHoldsNoPassphrase()
    {
        Assert.DoesNotContain(Passphrase, Exported.Value);
        Assert.NotNull(CloudBackupKey.TryImport(Exported.Value));
        Assert.Null(CloudBackupKey.TryImport(null));
        Assert.Null(CloudBackupKey.TryImport("not a key"));
        Assert.Null(CloudBackupKey.TryImport(Convert.ToBase64String(new byte[100])));
    }

    [Fact]
    public void AShortPassphrase_MakesNoKey() =>
        Assert.Throws<ArgumentException>(() => _sealer.DeriveKey("short"));
}
