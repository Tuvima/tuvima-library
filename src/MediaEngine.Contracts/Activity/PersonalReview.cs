namespace MediaEngine.Contracts.Activity;

public sealed record ManualCopy(Guid Id, Guid WorkId, string Label, string Unit, int Position, int? Total, bool Finished,
    long Revision = 0);

public sealed record ReviewOptions(bool Enabled = false, int DayGoal = 0, int TitleGoal = 0);
public sealed record ReviewAction(int Year, ReviewOptions? Options = null, ManualCopy? Save = null);
public sealed record ReviewTitle(Guid WorkId, string Name, string Format);
public sealed record ReviewDay(DateOnly Day, int Titles, int Finished, long PlayedSeconds);
public sealed record ReviewFormat(string Format, int Titles, int Finished, long PlayedSeconds);
public sealed record ReviewYear(int Year, ReviewDay[] Days, ReviewFormat[] Formats, int Titles, int Finished,
    long PlayedSeconds, long LifetimeWordsRead, long LifetimeReadingSeconds);
public sealed record PersonalReview(ReviewTitle[] Titles, ManualCopy[] Copies, ReviewOptions Options, ReviewYear? Year);
