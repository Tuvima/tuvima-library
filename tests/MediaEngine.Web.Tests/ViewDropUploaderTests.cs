using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>Dropping files on Photos: only photos and videos go up, the rest are turned away with a reason, and the ribbon says what happened.</summary>
public sealed class ViewDropUploaderTests : AsyncBunitContext
{
    private readonly List<string> _sent = [];
    private readonly ViewRibbonState _ribbon = new();

    private ViewDropUploader Uploader()
    {
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.UploadViewMediaAsync), arguments =>
        {
            var name = (string)arguments![1]!;
            _sent.Add(name);
            return Task.FromResult(new ViewUploadResult(true, new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 0)));
        }));
        return new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
    }

    [Fact]
    public async Task PhotosPermissionRevocationClearsHistoryEvenAfterDismissingTheReport()
    {
        var scopes = new ViewScopeResolutionDto(new ViewResolvedScopeDto(ViewScopeKind.Mine, Guid.NewGuid(), false), [], CanViewPhotos: false);
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetViewScopesAsync), _ => Task.FromResult<ViewScopeResolutionDto?>(scopes));
            stub.SetHandler(nameof(IEngineApiClient.UploadViewMediaAsync), _ =>
                Task.FromResult(new ViewUploadResult(true, new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 0))));
        });
        using var uploader = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        await uploader.UploadAsync([new FakeFile("private.jpg")]);
        uploader.ClearBatch();
        Assert.Single(uploader.History);
        await uploader.CheckAccessAsync();
        Assert.Empty(uploader.History);
    }

    [Fact]
    public async Task HistoryIsBoundedAndDismissalRetainsOnlyTheReportUntilProfileReset()
    {
        using var uploader = Uploader();
        for (var index = 0; index < 21; index++)
        {
            await uploader.UploadAsync([new FakeFile($"{index}.jpg"), new FakeFile("document.pdf")]);
        }

        uploader.ClearBatch();
        Assert.Empty(uploader.Entries);
        Assert.Equal(20, uploader.History.Count);
        Assert.Equal("20.jpg", uploader.History[0].Files[0].Name);
        Assert.Equal("1.jpg", uploader.History[^1].Files[0].Name);
        Assert.All(uploader.History, batch =>
        {
            Assert.Equal(1, batch.Failed);
            Assert.Equal(1, batch.Added);
        });

        uploader.Clear();
        Assert.Empty(uploader.History);
    }

    [Fact]
    public async Task DuplicateWithoutAnIdCannotReduceTheAddedCountOrBecomeAGalleryMember()
    {
        var id = Guid.NewGuid();
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.UploadViewMediaAsync), arguments =>
        {
            var name = (string)arguments![1]!;
            return Task.FromResult(new ViewUploadResult(true, new ViewUploadResponseDto(
                name == "unknown.jpg" ? Guid.Empty : id, name == "new.jpg", 0, 0,
                name == "new.jpg" ? "filed" : "duplicate")));
        }));
        var uploader = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var result = await uploader.UploadAsync([new FakeFile("new.jpg"), new FakeFile("copy.jpg"), new FakeFile("unknown.jpg")]);
        Assert.Equal(1, result.Added);
        Assert.Equal(2, result.Duplicates);
        Assert.Equal(id, Assert.Single(result.ItemIds));
    }

    [Fact]
    public async Task RetryOnlyReopensFailuresAndNeverReuploadsForMembership()
    {
        var id = Guid.NewGuid();
        var attempts = 0;
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.UploadViewMediaAsync), args =>
            {
                var name = (string)args![1]!;
                _sent.Add(name);
                return Task.FromResult(name == "retry.jpg" && _sent.Count == 2
                    ? new ViewUploadResult(false, ErrorMessage: "Disconnected")
                    : new ViewUploadResult(true, new ViewUploadResponseDto(id, true, 1, 0)));
            });
            stub.SetHandler(nameof(IEngineApiClient.AddViewGalleryItemsAsync), args =>
            {
                Assert.Equal(id, Assert.Single((IReadOnlyCollection<Guid>)args![1]!));
                return Task.FromResult<AddViewGalleryItemsResponseDto?>(++attempts == 1 ? null : new(1, 0));
            });
        });
        using var uploader = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var gallery = new ViewGalleryDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Trip", null,
            MediaEngine.Domain.PersonalMedia.ViewGalleryKind.Manual, null, null, 0, 0, default, default);
        await uploader.UploadAsync(new ViewDropUploader.Pick([new FakeFile("ok.jpg"), new FakeFile("retry.jpg")]), gallery: gallery);
        Assert.True(uploader.MembershipPending);
        Assert.True(Assert.Single(uploader.History).MembershipPending);
        Assert.Equal(1, uploader.History[0].Failed);
        await uploader.RetryAsync();
        await uploader.RetryAsync();
        Assert.False(uploader.CanRetry);
        Assert.Equal(2, attempts);
        var report = Assert.Single(uploader.History);
        Assert.False(report.MembershipPending);
        Assert.Equal("Trip", report.Gallery);
        Assert.Equal(0, report.Failed);
        Assert.Equal(["ok.jpg", "retry.jpg", "retry.jpg"], _sent);
    }

    [Fact]
    public async Task ADisconnectLeavesOnlyUnfinishedTransfersForRetry()
    {
        var interrupted = new TaskCompletionSource<ViewUploadResult>();
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.UploadViewMediaAsync), args =>
        {
            _sent.Add((string)args![1]!);
            if (_sent.Count == 2)
            {
                ((CancellationToken)args[3]!).Register(() => interrupted.TrySetCanceled());
                return interrupted.Task;
            }

            return Task.FromResult(new ViewUploadResult(true, new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 0)));
        }));
        using var uploader = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var batch = uploader.UploadAsync([new FakeFile("one.jpg"), new FakeFile("two.jpg"), new FakeFile("three.jpg")]);
        uploader.Pause();
        await batch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(uploader.CanRetry);
        await uploader.RetryAsync();
        Assert.Equal(["one.jpg", "two.jpg", "two.jpg", "three.jpg"], _sent);
        Assert.Equal(3, Assert.Single(uploader.History).Added);
        Assert.False(uploader.CanRetry);
    }

    [Fact]
    public async Task CancelWaitingFileAndBlockSecondBatchWithoutLosingFirst()
    {
        var done = new TaskCompletionSource<ViewUploadResult>();
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.UploadViewMediaAsync), args =>
        {
            _sent.Add((string)args![1]!);
            return done.Task;
        }));
        using var uploader = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var batch = uploader.UploadAsync([new FakeFile("one.jpg"), new FakeFile("two.jpg")]);
        uploader.Cancel(uploader.Entries[1]);
        Assert.Single((await uploader.UploadAsync([new FakeFile("other.jpg")])).Failed);
        done.SetResult(new ViewUploadResult(true, new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 0)));
        Assert.Equal(1, (await batch).Added);
        Assert.Equal(["one.jpg"], _sent);
        Assert.False(uploader.CanRetry);
    }

    [Fact]
    public async Task ResetDiscardsDelayedInboxAndGalleryAnswers()
    {
        var count = new TaskCompletionSource<ViewDocumentInboxSummaryDto?>();
        var list = new TaskCompletionSource<ViewGalleryListResponse?>();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetViewDocumentInboxSummaryAsync), _ => count.Task);
            stub.SetHandler(nameof(IEngineApiClient.GetViewGalleriesAsync), _ => list.Task);
        });
        var workspace = new ViewWorkspaceService(api);
        var refreshing = Task.WhenAll(workspace.RefreshDocumentInboxAsync(), workspace.LoadGalleriesAsync());
        workspace.Reset();
        count.SetResult(new(9));
        list.SetResult(new([], [new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Private", null,
            MediaEngine.Domain.PersonalMedia.ViewGalleryKind.Manual, null, null, 0, 0, default, default)]));
        await refreshing;
        Assert.Equal(0, workspace.DocumentInboxCount);
        Assert.Empty(workspace.SharedGalleries);
    }

    private sealed class FakeFile(string name) : IBrowserFile
    {
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => 3;
        public string ContentType => "application/octet-stream";
        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) => new MemoryStream([1, 2, 3]);
    }

    [Fact]
    public async Task ADropOnDocumentsUploadsDocumentsAndTurnsAwayVideosWithTheDocumentsWording()
    {
        var uploader = Uploader();

        var result = await uploader.UploadAsync([new FakeFile("lease.pdf"), new FakeFile("clip.mov")], accepts: ViewDropUploader.IsDocument);
        uploader.Report(result, notAddedKey: "ViewDrop_NotAddedToDocuments");

        Assert.Equal(["lease.pdf"], _sent);
        Assert.Contains("Documents keeps documents and pictures only.", _ribbon.Message, StringComparison.Ordinal);
        Assert.True(_ribbon.IsError);
    }

    [Fact]
    public async Task APictureIsUploadedFromDocumentsOnlyWhenThePageHasAcceptedPictures()
    {
        var uploader = Uploader();

        await uploader.UploadAsync([new FakeFile("scan.png")], accepts: name => ViewDropUploader.IsDocument(name) || ViewDropUploader.IsPicture(name));

        Assert.Equal(["scan.png"], _sent);
    }

    [Theory]
    [InlineData("Other.invalid")]
    [InlineData("NoExtension")]
    public async Task UnsupportedFilesExplainWhyTheyWereSkipped(string name)
    {
        using var uploader = Uploader();
        var result = await uploader.UploadAsync([new FakeFile(name)]);

        Assert.Empty(_sent);
        Assert.Equal("This file type isn't supported here.", Assert.Single(result.Rejected).Reason);
    }

    [Fact]
    public async Task APdfDroppedOnPhotosIsRejectedWithTheReasonAndNothingIsSent()
    {
        var uploader = Uploader();

        var result = await uploader.UploadAsync([new FakeFile("lease.pdf")]);
        uploader.Report(result);

        Assert.Empty(_sent);
        var rejection = Assert.Single(result.Rejected);
        Assert.Equal("It is a document.", rejection.Reason);
        Assert.True(_ribbon.IsError);
        Assert.Contains("This isn't a valid photo or video.", _ribbon.Message, StringComparison.Ordinal);
        Assert.Contains("lease.pdf", _ribbon.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMixedDropUploadsOnlyThePhotosAndVideosAndSaysSoOnTheRibbon()
    {
        var uploader = Uploader();

        var result = await uploader.UploadAsync([new FakeFile("beach.jpg"), new FakeFile("lease.pdf"), new FakeFile("clip.MOV")]);
        uploader.Report(result);

        Assert.Equal(["beach.jpg", "clip.MOV"], _sent);
        Assert.Equal(2, result.Added);
        Assert.Single(result.Rejected);
        Assert.Contains("Added 2 items.", _ribbon.Message, StringComparison.Ordinal);
        Assert.Contains("lease.pdf", _ribbon.Message, StringComparison.Ordinal);
        Assert.True(_ribbon.IsError);
        Assert.False(_ribbon.InProgress);
    }

    [Fact]
    public async Task ProgressShowsOnTheRibbonWhileFilesGoUpOneAfterAnother()
    {
        var seen = new List<(int? Done, int? Total, string? Message)>();
        _ribbon.Changed += () => seen.Add((_ribbon.ProgressDone, _ribbon.ProgressTotal, _ribbon.Message));
        var uploader = Uploader();

        await uploader.UploadAsync([new FakeFile("a.jpg"), new FakeFile("b.jpg")]);

        Assert.Equal([(0, 2), (1, 2)], seen.Select(entry => (entry.Done!.Value, entry.Total!.Value)));
        Assert.Contains("Adding 2 of 2: b.jpg", seen[1].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("photo.HEIC", true)]
    [InlineData("clip.mp4", true)]
    [InlineData("notes.docx", false)]
    [InlineData("archive.zip", false)]
    public void OnlyPhotoAndVideoFileTypesAreAccepted(string name, bool accepted) =>
        Assert.Equal(accepted, ViewDropUploader.IsPhotoOrVideo(name));

    [Fact]
    public async Task LargeVideoResumesAtConfirmedBytesAndRecoversALostCommitReceipt()
    {
        var file = new Video();
        var id = Guid.NewGuid();
        var receipt = new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 0);
        var offsets = new List<long>();
        var committed = false;
        var stored = 37;
        var opens = 0;
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.OpenViewTransferAsync), args =>
            {
                var input = Assert.IsType<ViewTransferRequest>(args![0]);
                Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file.Bytes)), input.Sha256);
                Assert.Equal(file.Size, input.TotalBytes);
                Assert.Null(input.ProfileId);
                opens++;
                return Task.FromResult(new ViewTransferDto(id, stored, committed, committed ? receipt : null, committed ? input.Sha256 : null));
            });
            stub.SetHandler(nameof(IEngineApiClient.AppendViewTransferAsync), args =>
            {
                var offset = Assert.IsType<long>(args![1]);
                var chunk = Assert.IsType<ReadOnlyMemory<byte>>(args[2]);
                Assert.Equal(stored, offset);
                Assert.True(chunk.Span.SequenceEqual(file.Bytes.AsSpan(stored, chunk.Length)));
                offsets.Add(offset);
                stored += chunk.Length;
                if (offsets.Count == 1)
                {
                    throw new HttpRequestException("Lost chunk response");
                }
                return Task.FromResult(new ViewTransferDto(id, stored, false, null));
            });
            stub.SetHandler(nameof(IEngineApiClient.CompleteViewTransferAsync), _ =>
            {
                Assert.False(committed);
                Assert.Equal(file.Size, stored);
                committed = true;
                throw new HttpRequestException("Lost receipt");
            });
        });
        using var queue = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var result = await queue.UploadAsync([file]);

        Assert.Equal(receipt.ItemId, Assert.Single(result.ItemIds));
        Assert.Equal(3, opens);
        Assert.Equal([37L, 37L + 4 * 1024 * 1024], offsets);
        Assert.False(queue.CanRetry);
    }

    [Fact]
    public async Task ACompletedReceiptForDifferentBytesCannotFinishTheUpload()
    {
        var file = new Video();
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.OpenViewTransferAsync), _ =>
            Task.FromResult(new ViewTransferDto(Guid.NewGuid(), file.Size, true,
                new ViewUploadResponseDto(Guid.NewGuid(), true, 1, 0), new string('0', 64)))));
        using var queue = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var result = await queue.UploadAsync([file]);
        Assert.Single(result.Failed);
        Assert.Empty(result.ItemIds);
        Assert.True(queue.CanRetry);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    public async Task InvalidServerOffsetCannotTriggerAppendOrCommit(long offset)
    {
        var api = EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.OpenViewTransferAsync), _ => Task.FromResult(new ViewTransferDto(Guid.NewGuid(), offset, false, null))));
        using var queue = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var result = await queue.UploadAsync([new Video()]);

        Assert.Single(result.Failed);
        Assert.True(queue.CanRetry);
        Assert.Equal(nameof(IEngineApiClient.OpenViewTransferAsync), Assert.Single(((EngineApiClientStub)api).Calls));
    }

    [Fact]
    public async Task CancelPausedVideoAbandonsTheExistingSession()
    {
        var id = Guid.NewGuid();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new List<Guid>();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.OpenViewTransferAsync), _ => Task.FromResult(new ViewTransferDto(id, 0, false, null)));
            stub.SetHandler(nameof(IEngineApiClient.AppendViewTransferAsync), args =>
            {
                var stopped = new TaskCompletionSource<ViewTransferDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                ((CancellationToken)args![3]!).Register(() => stopped.TrySetCanceled());
                started.SetResult();
                return stopped.Task;
            });
            stub.SetHandler(nameof(IEngineApiClient.CancelViewTransferAsync), args =>
            {
                cancelled.Add((Guid)args![0]!);
                return Task.FromResult(true);
            });
        });
        using var queue = new ViewDropUploader(api, _ribbon, Services.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<MediaEngine.Web.Resources.SharedStrings>>());
        var run = queue.UploadAsync([new Video()]);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.Pause();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(queue.CanRetry);
        Assert.Empty(cancelled);
        queue.Cancel(Assert.Single(queue.Entries));
        Assert.Equal(id, Assert.Single(cancelled));
        Assert.False(queue.CanRetry);
    }

    private sealed class Video : IBrowserFile
    {
        public byte[] Bytes { get; } = new byte[4 * 1024 * 1024 + 82];
        public string Name => "trip.mp4";
        public DateTimeOffset LastModified => DateTimeOffset.UtcNow;
        public long Size => Bytes.Length;
        public string ContentType => "video/mp4";

        public Video() => new Random(42).NextBytes(Bytes);

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) => new MemoryStream(Bytes);
    }
}
