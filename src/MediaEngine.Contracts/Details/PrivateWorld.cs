namespace MediaEngine.Contracts.Details;

public sealed record PrivateWorld(string Version, Guid? Guide, WorldLink[] Links, Guid? Receipt = null, string? Error = null);
public sealed record WorldLink(Guid Id, Guid From, string Name, string Label, Guid To, string Target,
    string Type, string Reference, string Accepted);
public sealed record CrewEdit(string Version, Guid Operation, Guid? Undo = null,
    Guid? Character = null, string? Name = null, Guid? Craft = null, string? Vessel = null,
    string? Type = null, string? Role = null, string? Reference = null,
    bool Confirmed = false, bool Introduction = false, int? Reveal = null);
