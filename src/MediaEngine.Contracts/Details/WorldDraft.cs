namespace MediaEngine.Contracts.Details;

// References, never caller-supplied evidence, authority, profile, provider URLs or prices.
public sealed record WorldDraftCommand(string Action, string Version = "", string? Connection = null,
    bool Enabled = false, bool NewEntries = true, int Index = 0, Guid? From = null, Guid? To = null,
    string? Name = null, string? Target = null, int? Reveal = null, bool Confirmed = false);

public sealed record WorldDraftRoute(string Id, string Label, string Destination, string Model,
    string? Availability = null, int? Context = null);
public sealed record WorldDraftChoice(Guid Id, string Name, string Type);
public sealed record WorldDraftRow(int Index, string Name, string Subject, string Relation, string Label, string Target,
    string Type, string Reference, int? Reveal, bool Dismissed, WorldDraftChoice[] Matches);
public sealed record WorldDraftView(string Stage, string Version = "", bool Enabled = false, string? Connection = null,
    string? Default = null, WorldDraftRoute[]? Routes = null, WorldDraftRoute? Route = null, string? Preview = null,
    long Ceiling = 0, long Remaining = 0, WorldDraftRow[]? Rows = null, int Excluded = 0, string? Error = null,
    Guid? Receipt = null, bool NewEntries = true, long? Expires = null,
    string? Reason = null, string[]? Statements = null)
{
    [global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? LocalAttempts { get; init; }
}
