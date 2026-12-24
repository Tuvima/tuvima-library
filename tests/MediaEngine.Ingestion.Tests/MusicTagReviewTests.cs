using Dapper;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Storage;
using MediaEngine.Storage.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Ingestion.Tests;

public sealed class MusicTagReviewTests : IDisposable
{
    private readonly FolderConversionHarness _h = new();

    public void Dispose() => _h.Dispose();

    private async Task<(string Path, Guid Asset, WriteBackService Writer)> PrepareAsync()
    {
        var path = _h.Write("Song.flac", "placeholder");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "metadata-readback.flac"), path, true);
        var id = await _h.RegisterAsync(path, "New title", "2025", MediaType.Music);
        _h.Config.WritebackFields = new WritebackFieldsConfiguration { Music = ["title", "year"], MusicReview = ["barcode"] };
        await _h.Canonicals.UpsertBatchAsync([new CanonicalValue
        {
            EntityId = id, Key = "barcode", Value = "0123456789012", LastScoredAt = DateTimeOffset.UtcNow,
        }]);
        var writer = new WriteBackService(
            _h.Assets, _h.Canonicals, new WorkRepository(_h.Db.Connection), _h.Config,
            [new AudioMetadataTagger(NullLogger<AudioMetadataTagger>.Instance, new MediaTypeExtensionCatalog())],
            _h.Activity, NullLogger<WriteBackService>.Instance,
            libraryResolver: new LibraryFolderResolver(new OptionsMonitorStub<IngestionOptions>(_h.Options)),
            assetHasher: _h.Hasher, claims: new MetadataClaimRepository(_h.Db.Connection));
        return (path, id, writer);
    }

    [Fact]
    public async Task PreviewIsReadOnlyAndChangedBytesInvalidateApprovalBeforeWriting()
    {
        var (path, id, writer) = await PrepareAsync();
        var before = File.ReadAllBytes(path);
        var review = Assert.IsType<MusicTagFileDto>(await writer.PreviewMusicTagsAsync(id));
        Assert.Null(review.Blocked);
        Assert.NotNull(review.Revision);
        Assert.Contains(review.Fields, row => row.Key == "title" && row.Proposed == "New title" && row.State == "change");
        Assert.Equal(before, File.ReadAllBytes(path));

        using (var external = TagLib.File.Create(path))
        {
            external.Tag.Comment = "unrelated external edit";
            external.Save();
        }
        var changed = File.ReadAllBytes(path);
        var result = await writer.WriteMetadataWithOutcomeAsync(id, WriteBackConfiguration.MusicReviewPrefix + review.Revision);
        Assert.Equal(WriteBackOutcomeKind.Blocked, result.Kind);
        Assert.Equal(changed, File.ReadAllBytes(path));

        var fresh = Assert.IsType<MusicTagFileDto>(await writer.PreviewMusicTagsAsync(id));
        var applied = await writer.WriteMetadataWithOutcomeAsync(id, WriteBackConfiguration.MusicReviewPrefix + fresh.Revision);
        Assert.Equal(WriteBackOutcomeKind.Verified, applied.Kind);
        using var read = TagLib.File.Create(path);
        Assert.Equal("New title", read.Tag.Title);
        Assert.Equal("unrelated external edit", read.Tag.Comment);
        Assert.Equal("0123456789012", Assert.IsType<TagLib.Ogg.XiphComment>(read.GetTag(TagLib.TagTypes.Xiph)).GetFirstField("BARCODE"));
        Assert.Equal(changed, File.ReadAllBytes(path + ".tuvima.original"));
    }

    [Fact]
    public async Task NewLockInvalidatesApprovalAndFreshReviewPreservesLockedTitle()
    {
        var (path, id, writer) = await PrepareAsync();
        var review = Assert.IsType<MusicTagFileDto>(await writer.PreviewMusicTagsAsync(id));
        await new MetadataClaimRepository(_h.Db.Connection).InsertBatchAsync([new MetadataClaim
        {
            Id = Guid.NewGuid(), EntityId = id, ProviderId = WellKnownProviders.UserManual, ClaimKey = "title",
            ClaimValue = "New title", Confidence = 1, ClaimedAt = DateTimeOffset.UtcNow, IsUserLocked = true,
        }]);
        var stale = await writer.WriteMetadataWithOutcomeAsync(id, WriteBackConfiguration.MusicReviewPrefix + review.Revision);
        Assert.Equal(WriteBackOutcomeKind.Blocked, stale.Kind);
        var fresh = Assert.IsType<MusicTagFileDto>(await writer.PreviewMusicTagsAsync(id));
        Assert.Contains(fresh.Fields, row => row.Key == "title" && row.State == "locked");
        var result = await writer.WriteMetadataWithOutcomeAsync(id, WriteBackConfiguration.MusicReviewPrefix + fresh.Revision);
        Assert.Equal(WriteBackOutcomeKind.Verified, result.Kind);
        using var read = TagLib.File.Create(path);
        Assert.NotEqual("New title", read.Tag.Title);
    }

    [Fact]
    public async Task ReviewDoesNotReplaceAnotherPendingIntent()
    {
        var (_, id, _) = await PrepareAsync();
        var intents = new MediaFileWriteIntentRepository(_h.Db.Connection);
        Assert.True(await intents.TryQueueMusicReviewAsync(id, "music_review/first", default));
        Assert.False(await intents.TryQueueMusicReviewAsync(id, "music_review/second", default));
    }

    [Fact]
    public async Task DecisionsAreSymmetricPersonalEvidenceBoundAndReversible()
    {
        var (_, id, _) = await PrepareAsync();
        var second = await _h.RegisterAsync(_h.Write("other.flac", "other"), "Other", type: MediaType.Music);
        var owner = Guid.NewGuid();
        using var connection = _h.Db.Connection.CreateConnection();
        connection.Execute("INSERT INTO profiles (id, display_name, created_at) VALUES (@owner, 'Tester', @stamp)",
            new { owner, stamp = DateTimeOffset.UtcNow.ToString("O") });
        foreach (var decision in new[] { "keep", "alternate", "ignore", "clear" })
        {
            await _h.Assets.SetMusicCopyDecisionAsync(owner, id, second, "first", decision, default);
            Assert.Equal(decision == "clear" ? null : decision,
                await _h.Assets.GetMusicCopyDecisionAsync(owner, second, id, "first", default));
            Assert.Null(await _h.Assets.GetMusicCopyDecisionAsync(owner, id, second, "changed", default));
            Assert.Null(await _h.Assets.GetMusicCopyDecisionAsync(Guid.NewGuid(), id, second, "first", default));
        }
    }

    [Fact]
    public void AmbiguousRecordingEvidenceDoesNotFallBackToIsrc()
    {
        MusicTagFileDto file = new(Guid.NewGuid(), "copy.flac", null, null, [new("isrc", "US-ABC-21-12345", null, "keep")]);
        Assert.Equal("isrc/USABC2112345", MusicCopyEvidence.Key(file));
        file.Fields.Add(new(BridgeIdKeys.MusicBrainzRecordingId, Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), "change"));
        Assert.Null(MusicCopyEvidence.Key(file));
    }
}
