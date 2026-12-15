namespace MediaEngine.Contracts.Persons;

public sealed record PersonMatchRequest(string Input, PersonMatchPreview? Confirmation = null);

public sealed record PersonMatchPreview(
    string CreditedName, string Roles, string Qid, string Name, string Occupation,
    string Language, string Source, string? Warning);

public sealed record PersonMatchResult(string Message, PersonMatchPreview? Preview = null, bool Saved = false);
