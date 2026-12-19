namespace MediaEngine.Contracts.Ai;

public sealed record CompanionDestination(string Id, string Name, bool Cloud, bool Personal);
public sealed record CompanionPreferences(Guid ProfileId, long Revision, string Choice, bool ConfirmCloud, bool NeedsReview,
    IReadOnlyList<CompanionDestination> Options, string Version);
public sealed record CompanionPreferenceChange(Guid ProfileId, long Revision, string Choice, bool ConfirmCloud, string Version);
public sealed record CompanionFunding(Guid ProfileId, string Name, long Revision, bool Allowed);
public sealed record CompanionFundingChange(Guid ProfileId, long Revision, bool Allowed);
