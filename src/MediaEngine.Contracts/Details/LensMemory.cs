namespace MediaEngine.Contracts.Details;

/// <summary>All references belong to the currently authorized asset. No private note or chapter body travels here.</summary>
public sealed record LensMoment(string Kind, string Label, PortableWorldPlacement Position, string Source,
    string? Reference = null);

public sealed record LensMemory(LensMoment[] Timeline, LensMoment[] Encounters, string[] Subjects,
    int? PlayCount = null, string? LastPlayed = null);
