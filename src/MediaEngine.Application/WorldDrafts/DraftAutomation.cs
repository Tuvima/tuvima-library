using MediaEngine.Application.Enrichment;

namespace MediaEngine.Application.WorldDrafts;

internal sealed record LibraryDraftPolicy(Guid Library, Guid Administrator, long Revision, DraftMode Mode = DraftMode.Off,
    int Limit = 1, int AfterHour = 0, long MaximumMicros = 0);

internal sealed record DraftBatch(Guid Library, long Revision, string[] Jobs, long Ceiling, string Approval);

/// <summary>Bounded dry run. WP12 supplies gaps after normal enrichment. No subscription to ingestion.</summary>
internal sealed class DraftAutomation(LibraryDraftPolicy policy)
{
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _started = [];
    public CancellationToken Stopped => _stop.Token;
    public void Stop() => _stop.Cancel();

    public DraftBatch? Plan(IEnumerable<(DraftRequest Request, DraftQuote Quote, bool New)> input,
        bool existing, int hour)
    {
        if (_stop.IsCancellationRequested || policy.Mode == DraftMode.Off || policy.Limit is < 1 or > 25 ||
            policy.Administrator == Guid.Empty || policy.AfterHour is < 0 or > 23 || hour < policy.AfterHour || hour > 23)
        {
            return null;
        }
        var jobs = new HashSet<string>();
        long total = 0;
        foreach (var (request, quote, isNew) in input)
        {
            var scope = request.World.Scope;
            if (existing == isNew || !request.Background || !request.World.Administrator || !scope.Shared ||
                request.World.ImportFailed || request.PlaybackBusy || scope.Library != policy.Library ||
                scope.Profile != policy.Administrator || scope.PolicyRevision != policy.Revision ||
                quote.TaskName != Storage.DraftFunding.LibraryTask || quote.Payer != Storage.AiRoutingRepository.Shared ||
                quote.Micros < 0 || quote.Micros > policy.MaximumMicros - total || _started.Contains(quote.Fingerprint) ||
                !jobs.Add(quote.Fingerprint))
            {
                continue;
            }
            total += quote.Micros;
            if (jobs.Count == policy.Limit)
            {
                break;
            }
        }
        if (jobs.Count == 0)
        {
            return null;
        }
        var key = AiFeatureFingerprint.Compute(jobs.Order(), [policy.Library.ToString(), policy.Revision.ToString(),
            policy.Administrator.ToString(), existing.ToString(), total.ToString()]);
        return new(policy.Library, policy.Revision, jobs.ToArray(), total, existing ? key : "");
    }

    public bool Start(DraftBatch plan, string? approved, IEnumerable<(DraftRequest Request, DraftQuote Quote, bool New)> current,
        bool existing, int hour)
    {
        var next = Plan(current, existing, hour);
        if (next == null || plan.Library != next.Library || plan.Revision != next.Revision ||
            plan.Ceiling != next.Ceiling || !plan.Jobs.SequenceEqual(next.Jobs) || plan.Approval != next.Approval ||
            existing && approved != next.Approval)
        {
            return false;
        }
        _started.UnionWith(next.Jobs);
        return true;
    }

    public bool MayFill(DraftProposal row, DraftPacket packet, bool empty, bool locked, DateTimeOffset now) =>
        !_stop.IsCancellationRequested && policy.Mode == DraftMode.Verified && packet.Scope.Shared &&
        packet.Scope.Profile == policy.Administrator && packet.Scope.Library == policy.Library &&
        packet.Scope.PolicyRevision == policy.Revision && empty && !locked && row.Supported &&
        row.Field == DraftField.Entry && packet.Evidence.Values.Any(e => row.Evidence.Contains(e.Id) &&
            e.Independent && e.Expires > now && e.Subject != null && e.Target == row.Value &&
            packet.Items.Values.Any(i => i.Id == e.Subject && i.Authority != null && i.Kind == row.Kind));
}
