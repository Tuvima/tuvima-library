namespace MediaEngine.Contracts.Reading;

public sealed record OfflinePublication(string Hash, string Format, long Bytes, string Title, string? Author, int Days, string Sha256);

public sealed record OfflineReadingNote(Guid Id, string Hash, string Text, int? Page = null, string? Cfi = null);
