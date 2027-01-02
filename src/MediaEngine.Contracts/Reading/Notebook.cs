namespace MediaEngine.Contracts.Reading;

/// <summary>PDF regions and comic panels use fractions of the uncropped page.</summary>
public sealed record NotebookRegion(double Left, double Top, double Width, double Height);

public sealed record NotebookPosition(
    string? Cfi = null, int? Page = null, NotebookRegion? Region = null,
    double? Seconds = null, double? EndSeconds = null,
    int? Chapter = null, int? StartOffset = null, int? EndOffset = null);

public sealed record NotebookPlacement(Guid AssetId, string ContentHash, NotebookPosition Position);

/// <summary>Temporary review result. Only the chosen placement is saved.</summary>
public sealed record NotebookMatch(NotebookPlacement Placement, string? ChangedText = null);

public sealed record NotebookDetails(
    string? Note = null, string? Color = null, string[]? Tags = null, string[]? Collections = null,
    NotebookPlacement? Correction = null);

/// <summary>External IDs are scoped to the source file. Foreign locators are evidence, never navigation commands.</summary>
public sealed record NotebookSave(
    string Kind, NotebookPosition? Position = null, string? Label = null, string? Excerpt = null,
    string? Source = null, string? ExternalId = null, string? Reference = null,
    string? ContentHash = null, NotebookDetails? Details = null);

public sealed record NotebookItem(
    Guid Id, string Origin, Guid AssetId, string Title, string MediaType, Guid WorkId,
    string? OriginalHash, string SavedAt, NotebookSave Original, NotebookDetails Details,
    NotebookPlacement? Placement, string Revision, string[] PeopleAndTopics);

public sealed record NotebookEdition(Guid AssetId, Guid WorkId, string Title, string ContentHash, string MediaType);
public sealed record NotebookReview(long Receipt, long Version, Guid AssetId, Guid ItemId, string Title,
    string Device, string? Excerpt, bool LibraryDeleted, string? LibraryNote, string? LibraryColor,
    bool ReaderDeleted, string? ReaderNote, string? ReaderColor, string? Revision, string Reader = "Readest");
public sealed record NotebookDecision(string Choice, string? Revision, long Receipt = 0, long Version = 0);
public sealed record NotebookView(NotebookItem[] Items, NotebookEdition[] Editions, NotebookReview[]? Reviews = null);
public sealed record NotebookBatch(string ContentHash, NotebookSave[] Items);
public sealed record NotebookChange(string Origin, string Revision, NotebookDetails Details);
public sealed record NotebookResult(int Saved);
public sealed record NotebookExport(string Format, Guid[]? Ids = null, bool IncludeExcerpts = false);
public sealed record NotebookDownload(string FileName, string ContentType, string Text);
