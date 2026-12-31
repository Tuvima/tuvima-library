namespace MediaEngine.Contracts.Details;

/// <summary>Only completed, authorized evidence. Names are the forms already used in dialogue.</summary>
public sealed record LensScene(string Name, string? Speaker, string? Performer, Guid? Portrait,
    double Seconds, string Line, LensEvidence[] Earlier, LensEvidence[] Connections);

public sealed record LensEvidence(double Seconds, string Name, string Kind, string Line);
