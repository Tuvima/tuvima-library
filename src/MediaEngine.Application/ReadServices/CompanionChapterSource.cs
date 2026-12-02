using MediaEngine.Storage.Display;

namespace MediaEngine.Application.ReadServices;

/// <summary>One chapter of a book or audiobook as the companion lists it.</summary>
public sealed record CompanionChapter(int Index, string Title, double? StartSeconds = null);

/// <summary>Where the companion gets chapter names from, so the context read does not depend on files or players.</summary>
public interface ICompanionChapterSource
{
    /// <summary>The chapters of the Work's file in reading or listening order; empty when none are known.</summary>
    Task<IReadOnlyList<CompanionChapter>> GetChaptersAsync(DisplayWorkRow row, Guid? profileId, CancellationToken ct = default);
}
