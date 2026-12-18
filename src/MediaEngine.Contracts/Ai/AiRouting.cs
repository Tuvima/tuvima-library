namespace MediaEngine.Contracts.Ai;

public sealed record AiServiceSummary(
    Guid Id, string Name, string Origin, string Model, bool Verified, int Requests, int Completed, string? LastOutcome, bool Direct);

public sealed record AiRoutingSummary(
    long Revision, string LibraryDefault, string MoodChoice, bool AnalysisLocal,
    IReadOnlyList<AiServiceSummary> Services, bool PluginEnabled);

public sealed record AiRoutingChange(
    string Operation, long Revision, string? Choice = null, bool AnalysisLocal = false,
    string? Name = null, string? Origin = null, string? Model = null, string? Key = null,
    bool Approved = false, bool IncludeExisting = false, Guid? ServiceId = null, bool Direct = false)
{
    public override string ToString() => $"AI settings operation {Operation} at revision {Revision}";
}

public sealed record AiRoutingResult(bool Success, string Message, IReadOnlyList<string>? Models = null);
