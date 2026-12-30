namespace MediaEngine.Contracts.Notifications;

public sealed record ReleaseTopic(string Key, string Kind, string Name, string[] Roles, bool Following,
    bool Suggested, bool Dismissed);

public sealed record ReleaseItem(string Key, string Title, string Format, string Source, string? Region,
    string? Date, bool Uncertain, string Stage, Guid? Work, string Progress, string[] Topics,
    double? Chronology = null, double? Recommended = null, bool Optional = false, bool Adaptation = false,
    bool Wished = false, string? PreviousDate = null, string? Alert = null);

public sealed record ReleaseSettings(string Following, string Creators, string Wishes);

public sealed record ReleaseFeed(ReleaseTopic[] Topics, ReleaseItem[] Items, ReleaseSettings Settings);

/// <summary>Only keys from the current authorized projection may be followed, wished for or dismissed.</summary>
public sealed record ReleaseAction(string Operation, string? Key = null, ReleaseSettings? Settings = null);
