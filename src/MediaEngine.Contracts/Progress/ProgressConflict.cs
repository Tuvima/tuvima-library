namespace MediaEngine.Contracts.Progress;

public sealed record ProgressPoint(double Percent, DateTimeOffset RecordedAt, double? Seconds, int? Page, int? Chapter,
    string? TextPosition = null);

public sealed record ProgressConflict(Guid Id, Guid AssetId, string Title, long Revision, string? DeviceName,
    ProgressPoint? Library, ProgressPoint Device, bool SameVersion, string? LibraryDeviceName = null);

public sealed record ProgressChoice(long? ExpectedRevision, bool? UseDevice);
