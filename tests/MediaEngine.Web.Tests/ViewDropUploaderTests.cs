using MediaEngine.Contracts.LocalAssets;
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
        await uploader.RetryAsync();
        await uploader.RetryAsync();
        Assert.False(uploader.CanRetry);
        Assert.Equal(2, attempts);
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
}
