namespace MediaEngine.Contracts.Progress;

public sealed record ReadestVersionResponse(string PluginVersion, string ServerVersion, string[] Capabilities);
public sealed record ReadestMatch(string Hash, int BookId, int BookFileId);
public sealed record ReadestMatchResponse(ReadestMatch[] Matches, string LibraryVersion);
public sealed record ReadestAcknowledgement(bool Accepted);
public sealed record ReadestAnnotation(long ServerId, long Version, string Key, string Datetime, string DatetimeUpdated,
    string Drawer, string Color, string Text, string? Note, string PosFormat, string Pos0, string? Pos1);
public sealed record ReadestDeletion(long ServerId, string Key, string? Datetime);
public sealed record ReadestChanges(IReadOnlyList<ReadestAnnotation> Add, IReadOnlyList<ReadestAnnotation> Edit, IReadOnlyList<ReadestDeletion> Delete);
public sealed record ReadestBookResult(string Hash, int BookId, ReadestChanges ToApply, bool More, int SkippedNoPosition);
public sealed record ReadestExchangeResponse(ReadestBookResult[] Results, string[] Unmatched);
