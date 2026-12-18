namespace MediaEngine.Domain.Models;

public enum AiRouteStatus { Disabled, Unassigned, BuiltIn, Disconnected, NeedsApproval, Incompatible, Ready }

public sealed record AiRoute(long Revision, long Generation, string Default, string Mood, bool AnalysisLocal,
    string Since, Guid? Cursor)
{
    public string Destination => Mood == "inherit" ? Default : Mood;

    public AiRouteStatus Resolve(bool enabled, bool verified, bool capable, bool approved)
    {
        if (!enabled || Mood == "off")
        {
            return AiRouteStatus.Disabled;
        }

        if (Destination == "none")
        {
            return AiRouteStatus.Unassigned;
        }

        if (Destination == "builtin")
        {
            return AiRouteStatus.BuiltIn;
        }

        if (!Guid.TryParseExact(Destination, "D", out _) || !verified)
        {
            return AiRouteStatus.Disconnected;
        }

        if (!capable)
        {
            return AiRouteStatus.Incompatible;
        }

        return approved ? AiRouteStatus.Ready : AiRouteStatus.NeedsApproval;
    }
}
