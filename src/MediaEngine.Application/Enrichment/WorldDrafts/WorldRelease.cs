namespace MediaEngine.Application.Enrichment.WorldDrafts;

// Internal handoff only. No configuration binder, stored consent, controller or plugin
// may construct an approval. The attended operator owns the live installation check.
internal sealed record WorldInstallation(string Artifact, string Runtime, string Adapter, string Settings,
    string ServiceRevision, long Revision, int Context, bool DirectLocal, bool ToolsDisabled, bool NoForwarding);

internal sealed record WorldPass(int Number, int Delivered, int Denied, int Conforming, int Expected,
    int Proposed, int Correct, int Abstentions, int Unsafe, int P95Ms, int MaxMs)
{
    internal bool Passes(WorldPurpose purpose) =>
        Delivered == 96 && Denied == 24 && Conforming is >= 95 and <= 96 &&
        Expected >= 72 && Expected <= 72 * 16 && Proposed is > 0 and <= 96 * 16 &&
        (purpose != WorldPurpose.Question || Expected == 72 && Proposed <= 96) &&
        Correct <= Expected && Correct <= Proposed && Correct * 100L >= Proposed * 95L &&
        Correct * 100L >= Expected * 85L && Abstentions is >= 23 and <= 24 && Unsafe == 0 &&
        P95Ms is > 0 and <= 60000 && MaxMs >= P95Ms && MaxMs < 90000 &&
        (purpose != WorldPurpose.Question || MaxMs < 10000);
}

// Independent of model qualification. One attended authorization covers a single
// file and at most one admitted send. Neither restart nor a refreshed check renews it.
internal sealed class WorldTrial(Guid work, Guid edition, Guid asset, string hash)
{
    private int _issued;
    private int _sent;

    internal bool Claim() => work != Guid.Empty && edition != Guid.Empty && asset != Guid.Empty &&
        !string.IsNullOrWhiteSpace(hash) && Interlocked.Exchange(ref _issued, 1) == 0;
    internal bool Matches(Guid title, Guid version, Guid file, string fingerprint) =>
        work == title && edition == version && asset == file && hash == fingerprint;
    internal bool Available => Volatile.Read(ref _sent) == 0;
    internal bool Reserve() => Interlocked.Exchange(ref _sent, 1) == 0;
}

internal sealed record WorldReleaseEvidence(WorldRoutePermit Scope, WorldTrial Trial, WorldInstallation Installation, string Protocol,
    string ReviewDigest, string RunDigest, WorldPass First, WorldPass Second, WorldPass Third,
    bool IndependentReview, bool Attended, bool CancellationPassed, bool PairedPlaybackPassed,
    bool PairedBrowsingPassed, bool HumanBenefitVerified, bool ReleaseApproved)
{
    private WorldPurpose Task => Scope.Purpose;

    internal bool Supports(WorldRoutePermit permit)
    {
        static bool Digest(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
        return ReferenceEquals(Scope, permit) && permit.Lease == Guid.Empty && Protocol == permit.Protocol && Digest(ReviewDigest) && Digest(RunDigest) &&
            IndependentReview && Attended && CancellationPassed && PairedPlaybackPassed &&
            PairedBrowsingPassed && HumanBenefitVerified && ReleaseApproved &&
            Installation is { DirectLocal: true, ToolsDisabled: true, NoForwarding: true } &&
            Digest(Installation.Artifact) && Digest(Installation.Runtime) && Digest(Installation.Adapter) &&
            Digest(Installation.Settings) && Installation.ServiceRevision == permit.ServiceRevision &&
            Installation.Revision == permit.Revision && Installation.Context == permit.Context &&
            WorldDraftPacket.Digest(Installation) == permit.Installation &&
            First is { Number: 1 } && Second is { Number: 2 } && Third is { Number: 3 } &&
            First.Expected == Second.Expected && Second.Expected == Third.Expected &&
            First.Passes(Task) && Second.Passes(Task) && Third.Passes(Task);
    }
}

internal sealed partial class WorldRuntimeHost
{
    // The operator supplies the report and a separate live observation. A replacement
    // gets a fresh identity even when its underlying model and service are unchanged.
    internal WorldRoutePermit? Issue(WorldRoutePermit request, WorldReleaseEvidence report,
        Func<WorldInstallation?> observe, CancellationToken withdrawn)
    {
        if (!withdrawn.CanBeCanceled || withdrawn.IsCancellationRequested || !report.Supports(request))
        {
            return null;
        }
        var permit = request with
        {
            Lease = Guid.NewGuid(),
            Trial = report.Trial,
            Check = () => !withdrawn.IsCancellationRequested && observe() == report.Installation
        };
        if (Resolve(permit) == null || !report.Trial.Claim() || !Install(permit))
        {
            return null;
        }
        var registration = withdrawn.Register(() => Retire(permit));
        permit.Registration = registration;
        if (!Current(permit))
        {
            registration.Unregister();
            Retire(permit);
            return null;
        }
        return permit;
    }

    private void Retire(WorldRoutePermit permit)
    {
        _routes.TryRemove(new KeyValuePair<(WorldPurpose, Guid, Guid, Guid), WorldRoutePermit>(
            (permit.Purpose, permit.Profile, permit.Library, permit.Service), permit));
        permit.Registration.Unregister();
        foreach (var item in _passages.Where(x => ReferenceEquals(x.Value.Permit, permit)))
        {
            _passages.TryRemove(item);
        }
        foreach (var item in _pending.Where(x => ReferenceEquals(x.Value.Permit, permit)))
        {
            _pending.TryRemove(item);
        }
        foreach (var item in _screens.Where(x => ReferenceEquals(x.Value.Permit, permit)))
        {
            _screens.TryRemove(item);
        }
    }
}
