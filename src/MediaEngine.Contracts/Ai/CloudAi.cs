namespace MediaEngine.Contracts.Ai;

public sealed record CloudLimits(decimal Daily = 0, decimal Monthly = 0, decimal PerRequest = 1,
    int HourlyRequests = 60, int DailyTokens = 5000000, int BatchSize = 25);

public sealed record CloudModel(string Provider, string Model, decimal SampleHold, decimal TaskHold, bool Available);
public sealed record CloudAccount(string Id, string Name, string Provider, bool Verified, bool Selected);
public sealed record CloudUsage(string Attempt, string Provider, string TaskName, long Started, long Tokens, decimal Amount, string Status);
public sealed record CloudOverview(string Owner, long Revision, CloudLimits Limits, decimal Today, decimal Month, decimal Held,
    IReadOnlyList<CloudModel> Models, IReadOnlyList<CloudAccount> Accounts, IReadOnlyList<CloudUsage> Activity, bool HasPersonalChoice = false);
public sealed record CloudCommand(string Operation, long Revision, string Owner, string? Id = null, string? Provider = null,
    string? Key = null, bool Approved = false, CloudLimits? Limits = null, decimal? Amount = null)
{
    public override string ToString() => "Cloud AI settings change";
}
public sealed record CloudResult(bool Success, string Message);
