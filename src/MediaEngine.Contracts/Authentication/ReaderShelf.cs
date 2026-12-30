namespace MediaEngine.Contracts.Authentication;

public sealed record ReaderShelfItem(Guid Id, string Title, string? Author, bool Selected, bool OnShelf);
public sealed record ReaderShelfCollection(Guid Id, string Name, bool Selected);
public sealed record ReaderShelf(bool ProgressExchange, bool EnrichedEpub, bool AutomaticNext,
    DateTimeOffset? LastCatalog, DateTimeOffset? LastProgress, int Ready,
    ReaderShelfItem[] Items, ReaderShelfCollection[] Collections, bool More);
public sealed record ReaderShelfChange(Guid? AssetId, Guid? CollectionId, bool Selected);
