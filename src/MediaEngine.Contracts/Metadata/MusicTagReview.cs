namespace MediaEngine.Contracts.Metadata;

/// <summary>One physical file. Only fields marked change belong to this exact review.</summary>
public sealed record MusicTagFileDto(
    Guid AssetId, string FileName, string? Revision, string? Blocked, List<MusicTagFieldDto> Fields);

public sealed record MusicTagFieldDto(string Key, string? Current, string? Proposed, string State);
public sealed record MusicCopyDto(Guid First, Guid Second, string Evidence, string? Decision);
public sealed record MusicTagReviewDto(List<MusicTagFileDto> Files, List<MusicCopyDto> Copies, bool CanClassify);
public sealed record MusicTagApprovalDto(string Revision);
public sealed record MusicCopyChoiceDto(Guid OtherAssetId, string Decision);
public sealed record MusicTagResultDto(bool Accepted);
