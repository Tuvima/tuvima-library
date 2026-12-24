using MediaEngine.Contracts.Metadata;

namespace MediaEngine.Web.Services.Integration;

public partial interface IEngineApiClient
{
    Task<MusicTagReviewDto?> PreviewMusicTagsAsync(Guid workId, CancellationToken ct = default) =>
        Task.FromResult<MusicTagReviewDto?>(null);

    Task<MusicTagResultDto?> ApproveMusicTagsAsync(Guid assetId, string revision, CancellationToken ct = default) =>
        Task.FromResult<MusicTagResultDto?>(null);

    Task<MusicTagResultDto?> ClassifyMusicCopyAsync(Guid first, Guid second, string decision, CancellationToken ct = default) =>
        Task.FromResult<MusicTagResultDto?>(null);
}

public sealed partial class EngineApiClient
{
    public Task<MusicTagReviewDto?> PreviewMusicTagsAsync(Guid workId, CancellationToken ct = default) =>
        GetAsync<MusicTagReviewDto>("Music tag review", $"/metadata/music-tags/{workId:D}", ct: ct);

    public Task<MusicTagResultDto?> ApproveMusicTagsAsync(Guid assetId, string revision, CancellationToken ct = default) =>
        PostAsync<MusicTagApprovalDto, MusicTagResultDto>("Approve music tags", $"/metadata/assets/{assetId:D}/music-tags",
            new MusicTagApprovalDto(revision), ct: ct);

    public Task<MusicTagResultDto?> ClassifyMusicCopyAsync(Guid first, Guid second, string decision, CancellationToken ct = default) =>
        PostAsync<MusicCopyChoiceDto, MusicTagResultDto>("Classify music copies", $"/metadata/assets/{first:D}/music-copy",
            new MusicCopyChoiceDto(second, decision), ct: ct);
}
