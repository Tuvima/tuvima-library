using System.Security.Cryptography;
using MediaEngine.Application.Backups;
using MediaEngine.Application.TuvimaId;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// After a restore from Tuvima Cloud brought the server's key back (spec tuvima-cloud-backup D5, CB-WP4): the restored key is saved, replaced by a new
/// one at once through the sign-in's own key rotation, and the old key (the old computer's) no longer signs in. Run against the fake Tuvima ID.
/// </summary>
public sealed class TuvimaIdRestoredKeyRotationTests : IDisposable
{
    private const string KeysPath = "/api/servers/me/keys";

    private readonly TuvimaIdWorld _world = new();
    private readonly TuvimaIdRestoredKeyRotation _rotation;

    public TuvimaIdRestoredKeyRotationTests() =>
        _rotation = new TuvimaIdRestoredKeyRotation(_world.Keys, _world.Links, () => _world.ConfigDirectory, NullLogger<TuvimaIdRestoredKeyRotation>.Instance);

    public void Dispose() => _world.Dispose();

    private string MarkerPath => Path.Combine(_world.ConfigDirectory, TuvimaIdRestoredKeyRotation.MarkerFileName);

    /// <summary>The key a cloud backup of the linked server carries.</summary>
    private async Task<byte[]> TheKeyTheBackupCarriesAsync()
    {
        using var key = await _world.Keys.LoadAsync();
        return key!.ExportPkcs8PrivateKey();
    }

    [Fact]
    public async Task ARestoredKey_IsReplacedAtOnce_AndTheOldComputersKeyNoLongerSignsIn()
    {
        await _world.LinkAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        var backupKey = await TheKeyTheBackupCarriesAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();

        await _rotation.InstallAsync(backupKey);
        Assert.True(_rotation.IsPending);
        Assert.Equal(RestoredKeyRotationResult.Rotated, await _rotation.RotatePendingAsync());

        // The marker is gone, this computer holds a new key, and Tuvima ID holds only that one.
        Assert.False(_rotation.IsPending);
        var newThumbprint = await _world.LocalKeyThumbprintAsync();
        Assert.NotEqual(oldThumbprint, newThumbprint);
        Assert.Equal(newThumbprint, _world.Fake.PublicKeyThumbprintOf(clientId));
        Assert.True((await _world.RestartedClient().GetAsync("me")).Succeeded);

        // The old computer still has the old key; with it, Tuvima ID turns the server away.
        using var oldKey = TuvimaIdJose.NewKey();
        oldKey.ImportPkcs8PrivateKey(backupKey, out _);
        await _world.Keys.SaveAsync(oldKey);
        await _world.Repository.SaveKeyThumbprintAsync(oldThumbprint);
        Assert.False((await _world.RestartedClient().GetAsync("me")).Succeeded);
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_TheRestoredKeyStaysInPlace_AndTheRotationIsTriedAgain()
    {
        await _world.LinkAsync();
        var backupKey = await TheKeyTheBackupCarriesAsync();
        var oldThumbprint = await _world.LocalKeyThumbprintAsync();
        await _rotation.InstallAsync(backupKey);
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == KeysPath ? throw new HttpRequestException("offline") : null;

        Assert.Equal(RestoredKeyRotationResult.WillRetry, await _rotation.RotatePendingAsync());

        Assert.True(_rotation.IsPending);
        Assert.Equal(oldThumbprint, await _world.LocalKeyThumbprintAsync());

        _world.Network.Intercept = null;
        Assert.Equal(RestoredKeyRotationResult.Rotated, await _rotation.RotatePendingAsync());
        Assert.False(_rotation.IsPending);
        Assert.NotEqual(oldThumbprint, await _world.LocalKeyThumbprintAsync());
    }

    [Fact]
    public async Task WithNoRestoredKeyWaiting_NothingIsSentToTuvimaId()
    {
        await _world.LinkAsync();
        var before = _world.Fake.Requests.Count;

        Assert.Equal(RestoredKeyRotationResult.NothingPending, await _rotation.RotatePendingAsync());

        Assert.Equal(before, _world.Fake.Requests.Count);
    }

    [Fact]
    public async Task ARestoredKeyOfAServerThatIsNotLinked_IsRemoved_SoLinkingLaterMakesAFreshKey()
    {
        using var stray = TuvimaIdJose.NewKey();
        await _rotation.InstallAsync(stray.ExportPkcs8PrivateKey());

        Assert.Equal(RestoredKeyRotationResult.GaveUp, await _rotation.RotatePendingAsync());

        Assert.False(_rotation.IsPending);
        Assert.Equal(TuvimaIdKeyState.Missing, await _world.Keys.GetStateAsync());
    }

    [Fact]
    public async Task ARefusedRotation_IsGivenUp_AndTheServerHasToBeLinkedAgain()
    {
        await _world.LinkAsync();
        await _rotation.InstallAsync(await TheKeyTheBackupCarriesAsync());
        _world.Fake.RefuseNextKeyRotation = true;

        Assert.Equal(RestoredKeyRotationResult.GaveUp, await _rotation.RotatePendingAsync());

        Assert.False(_rotation.IsPending);
    }

    [Fact]
    public async Task BytesThatAreNotAServerKey_AreRefused_AndLeaveNoMarkerAndNoKey()
    {
        await Assert.ThrowsAnyAsync<CryptographicException>(() => _rotation.InstallAsync(RandomNumberGenerator.GetBytes(64)));

        Assert.False(File.Exists(MarkerPath));
        Assert.Equal(TuvimaIdKeyState.Missing, await _world.Keys.GetStateAsync());
    }

    [Fact]
    public async Task TheWorker_ReportsHowLongToWait_WhenTuvimaIdCouldNotBeReached_AndStopsWhenThereIsNothingMoreToDo()
    {
        var keySpy = new SpyRestoredKey { Next = TimeSpan.FromMinutes(5) };
        var worker = new CloudRestoredServerKeyRotationWorker(keySpy, TimeProvider.System, NullLogger<CloudRestoredServerKeyRotationWorker>.Instance);

        Assert.Equal(TimeSpan.FromMinutes(5), await worker.TickAsync(CancellationToken.None));
        keySpy.Next = null;
        Assert.Null(await worker.TickAsync(CancellationToken.None));
        keySpy.Fail = new IOException("locked");
        Assert.Equal(TimeSpan.FromMinutes(5), await worker.TickAsync(CancellationToken.None));
    }

    private sealed class SpyRestoredKey : ICloudRestoredServerKey
    {
        public TimeSpan? Next { get; set; }

        public Exception? Fail { get; set; }

        public void InstallRestoredKey(byte[] privateKeyPkcs8) => throw new NotSupportedException();

        public Task<TimeSpan?> RotatePendingAsync(CancellationToken ct) => Fail is null ? Task.FromResult(Next) : throw Fail;
    }
}
