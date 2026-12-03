using System.Security.Cryptography;
using MediaEngine.Api.DependencyInjection;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Storage.Secrets;

namespace MediaEngine.Api.Tests;

/// <summary>The server's Tuvima ID key that the sealed cloud backup carries (spec tuvima-cloud-backup D5): read from the key store, never made by a backup.</summary>
public sealed class TuvimaIdCloudBackupServerKeySourceTests : IDisposable
{
    private readonly string _config = Path.Combine(Path.GetTempPath(), $"tuvima-cloud-server-key-{Guid.NewGuid():N}");
    private readonly TuvimaIdServerKeys _keys;
    private readonly TuvimaIdCloudBackupServerKeySource _source;

    public TuvimaIdCloudBackupServerKeySourceTests()
    {
        Directory.CreateDirectory(_config);
        _keys = new TuvimaIdServerKeys(new ConfigFolderSecretsStore(_config, new FixedSecretsRootKey(RandomNumberGenerator.GetBytes(32))));
        _source = new TuvimaIdCloudBackupServerKeySource(_keys);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_config, recursive: true);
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
    public async Task WhenNoServerKeyHasBeenMade_ThereIsNothingToCarry_AndABackupDoesNotMakeOne()
    {
        Assert.Null(await _source.GetPrivateKeyAsync(CancellationToken.None));

        Assert.Equal(TuvimaIdKeyState.Missing, await _keys.GetStateAsync());
    }

    [Fact]
    public async Task WhenTheServerKeyExists_ItsPrivateKeyIsHandedOverAsPkcs8()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await _keys.SaveAsync(key);

        var bytes = await _source.GetPrivateKeyAsync(CancellationToken.None);

        Assert.NotNull(bytes);
        using var back = ECDsa.Create();
        back.ImportPkcs8PrivateKey(bytes, out _);
        Assert.Equal(key.ExportSubjectPublicKeyInfo(), back.ExportSubjectPublicKeyInfo());
    }
}
