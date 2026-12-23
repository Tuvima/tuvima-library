namespace MediaEngine.Application.Enrichment.WorldDrafts;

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

    // AuthorityRoot is the upstream authority, assigned by the trusted source adapter.
    // Multiple citations, mirrors and generated summaries of a single source count once.
    public bool MayFill(DraftProposal row, DraftPacket packet, bool empty, bool locked, DateTimeOffset now)
    {
        var scope = packet.Scope;
        if (_stop.IsCancellationRequested || !StoryAccount.From(scope).Valid || policy.Mode != DraftMode.Verified || !scope.Shared ||
            scope.Profile != policy.Administrator || scope.Library != policy.Library ||
            scope.PolicyRevision != policy.Revision || !empty || locked || !row.Supported ||
            row.Field != DraftField.Entry || WorldVocabulary.FromV1(row.Kind) is not { LegacyLabel: null })
        {
            return false;
        }

        var evidence = packet.Evidence.Values.Where(e => row.Evidence.Contains(e.Id)).ToArray();
        if (evidence.Length != row.Evidence.Length || evidence.Length < 2 ||
            evidence.Select(e => e.Id).Distinct().Count() != evidence.Length ||
            evidence.Any(e => e.Field != row.Field || e.Work != scope.Work || e.Edition != scope.Edition ||
                e.Continuity != scope.Continuity || !e.Independent || !e.AutomaticField || !e.Public || !e.Display || !e.Retain ||
                e.Expires <= now || e.Target != row.Value || e.Value != row.Kind ||
                e.AuthorityRoot is null || e.AuthorityRoot == Guid.Empty || e.Subject != evidence[0].Subject))
        {
            return false;
        }

        return evidence.Select(e => e.AuthorityRoot).Distinct().Count() >= 2 &&
            packet.Items.Values.Any(i => i.Id == evidence[0].Subject && i.Continuity == scope.Continuity &&
                !string.IsNullOrWhiteSpace(i.Authority) && i.Kind == row.Kind && i.Name == row.Value);
    }
}
