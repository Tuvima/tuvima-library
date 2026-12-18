namespace MediaEngine.Contracts.Ai;

public static class AiTaskOwners
{
    private static readonly Dictionary<string, string> Owners = new()
    {
        ["DescriptionIntelligence"] = "tuvima.ai-description-insights",
        ["Contributors"] = "tuvima.ai-description-insights",
        ["SeriesAlignment"] = "tuvima.ai-series-order",
        ["TasteSummary"] = "tuvima.ai-taste-summary",
        ["SmartLabeling"] = "tuvima.ai-smart-filing",
        ["TypeLogic"] = "tuvima.ai-smart-filing"
    };
    public static string Owner(string id) => Owners.GetValueOrDefault(id) ?? "";
    public static IEnumerable<string> ForPlugin(string plugin) => Owners.Where(x => x.Value == plugin).Select(x => x.Key);
}

public sealed record AiServiceSummary(
    Guid Id, string Name, string Origin, string Model, bool Verified, int Requests, int Completed, string? LastOutcome, bool Direct);

public sealed record AiRoutingSummary(
    long Revision, string LibraryDefault, string MoodChoice, bool AnalysisLocal,
    IReadOnlyList<AiServiceSummary> Services, bool PluginEnabled, IReadOnlyList<AiTaskSetting>? Tasks = null,
    IReadOnlyDictionary<string, string>? Libraries = null, bool MoodNeedsApproval = false);

public sealed record AiTaskSetting(string TaskId, string Choice, string? ApprovedDestination = null,
    long Generation = 0, string Since = "", string? Library = null, int Requests = 0, int Completed = 0)
{
    public string Target(string fallback) => Choice == "inherit" ? fallback : Choice;
}

public sealed record AiRoutingChange(
    string Operation, long Revision, string? Choice = null, bool AnalysisLocal = false,
    string? Name = null, string? Origin = null, string? Model = null, string? Key = null,
    bool Approved = false, bool IncludeExisting = false, Guid? ServiceId = null, bool Direct = false, string? TaskId = null, string? Library = null, bool AcceptCharges = false)
{
    public override string ToString() => $"AI settings operation {Operation} at revision {Revision}";
}

public sealed record AiRoutingResult(bool Success, string Message, IReadOnlyList<string>? Models = null);
