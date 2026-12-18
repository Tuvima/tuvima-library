using System.Security.Cryptography;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed class ViewTransferTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly byte[] _data = [1, 2, 3, 4];
    private int _commits;
    private ViewTransferRequest Request => new("phone.jpg", _data.Length, Convert.ToHexStringLower(SHA256.HashData(_data)));

    private async Task<ViewOutcome<ViewTransferDto>> RunAsync(Guid id = default, ViewTransferRequest? input = null, string owner = "A",
        byte[]? data = null, long offset = 0, bool commit = false, bool cancel = false, bool allowed = true)
    {
        // Each call starts with a fresh store, as after an Engine restart.
        using var configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        var store = new ViewTransferStagingService(new TuvimaDataPaths(_root), TimeProvider.System, configuration);
        return await store.RunAsync(Guid.Empty, owner, id, input, data == null ? null : new MemoryStream(data), offset, cancel,
            commit ? FileAsync : null, _ => Task.FromResult(allowed), default);
    }

    private async Task<ViewOutcome<ViewUploadResponseDto>> FileAsync(ViewTransferRequest request, Func<Stream> open)
    {
        _commits++;
        await using var stream = open();
        var original = new byte[request.TotalBytes];
        await stream.ReadExactlyAsync(original);
        Assert.Equal(_data, original);
        return new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 1);
    }

    [Fact]
    public async Task Resume_ReplaysIdenticalChunksAndLostReceipt_WithoutFilingTwice()
    {
        var id = (await RunAsync(input: Request)).Value!.Id;
        Assert.Equal(ViewOutcomeKind.Missing, (await RunAsync(id, owner: "B", data: _data)).Kind);
        Assert.Equal(ViewOutcomeKind.Conflict, (await RunAsync(id, data: [3], offset: 2)).Kind);
        var replays = await Task.WhenAll(RunAsync(id, data: [1, 2]), RunAsync(id, data: [1, 2]));
        Assert.All(replays, replay => Assert.Equal(2, replay.Value!.Offset));
        Assert.Equal(ViewOutcomeKind.Conflict, (await RunAsync(id, data: [8])).Kind);
        Assert.Equal(ViewOutcomeKind.Conflict, (await RunAsync(id, commit: true)).Kind);
        Assert.Equal(2, (await RunAsync(input: Request)).Value!.Offset);
        Assert.Equal(4, (await RunAsync(id, data: [3, 4], offset: 2)).Value!.Offset);
        Assert.Equal(ViewOutcomeKind.Forbid, (await RunAsync(id, commit: true, allowed: false)).Kind);
        Assert.Equal(ViewOutcomeKind.Missing, (await RunAsync(id, owner: "B", commit: true)).Kind);
        Assert.Equal(0, _commits);
        var results = await Task.WhenAll(RunAsync(id, commit: true), RunAsync(id, commit: true), RunAsync(input: Request));
        Assert.True(results[0].Value!.Complete);
        Assert.All(results, result => Assert.Equal(results[0].Value, result.Value));
        Assert.Equal(1, _commits);
    }

    [Fact]
    public async Task ChecksumMismatchRestarts_CancelRemovesPartial()
    {
        Assert.Equal(ViewOutcomeKind.BadRequest, (await RunAsync(input: Request with { FileName = "../photo.jpg" })).Kind);
        var id = (await RunAsync(input: Request)).Value!.Id;
        await RunAsync(id, data: [2, 2, 2, 2]);
        Assert.Equal(ViewOutcomeKind.Unprocessable, (await RunAsync(id, commit: true)).Kind);
        Assert.Equal(0, _commits);
        Assert.Equal(0, (await RunAsync(id)).Value!.Offset);
        await RunAsync(id, data: [1]);
        Assert.True((await RunAsync(id, cancel: true)).IsOk);
        Assert.Equal(ViewOutcomeKind.Missing, (await RunAsync(id)).Kind);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
