namespace MediaEngine.Contracts.Details;

public sealed record PrivateWorld(string Version, Guid? Guide, WorldLink[] Links, Guid? Receipt = null, string? Error = null,
    WorldSource[]? Sources = null, WorldRule[]? Rules = null, WorldJoin[]? Joins = null);
public sealed record WorldSource(Guid Asset, string Label, bool Visible);
public sealed record WorldRule(string Relation, string Label, string[] Subjects, string[] Targets);
public sealed record WorldJoin(Guid Id, Guid Alias, string Name, Guid Into, string Target, string Reason, string Accepted);
public sealed record WorldLink(Guid Id, Guid From, string Name, string Label, Guid To, string Target,
    string Type, string Reference, string Accepted, bool Forward = true, string Relation = "Crew", string? Role = null,
    int? Reveal = null, string? Picture = null, string? Origin = null);
public sealed record CrewEdit(string Version, Guid Operation, Guid? Undo = null,
    Guid? Character = null, string? Name = null, Guid? Craft = null, string? Vessel = null,
    string? Type = null, string? Role = null, string? Reference = null,
    bool Confirmed = false, bool Introduction = false, int? Reveal = null,
    string Subject = "individual", string Relation = "Crew", string? Illustration = null, Guid? Replace = null);
