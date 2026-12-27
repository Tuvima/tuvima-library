using System.Collections.Concurrent;
using System.Text.Json;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class WorldRuntimeHost
{
    private readonly record struct Screen(Guid Profile, string Device, Guid Work);
    private sealed record Published(WorldRoutePermit Permit, Guid Subject, Func<WorldReading?> Read, Func<int, long?> Chapter);
    private sealed record Pending(Guid Token, string Digest, Published Source, WorldRoutePermit Permit, WorldQuestionGrant Grant);
    private readonly ConcurrentDictionary<Screen, Published> _screens = new();
    private readonly ConcurrentDictionary<Screen, Pending> _pending = new();

    // Only reviewed, rights-cleared World Builder projections. PrivateWorldStore is deliberately absent.
    private bool Attach(WorldRoutePermit permit, string device, Guid work, Guid subject,
        Func<WorldReading?> read, Func<int, long?> chapter)
    {
        if (permit.Purpose != WorldPurpose.Question || string.IsNullOrWhiteSpace(device) ||
            work == Guid.Empty || subject == Guid.Empty || !Current(permit))
        {
            return false;
        }
        Detach(permit.Profile, device, work);
        WorldReading? Reviewed()
        {
            if (!Current(permit) || read() is not { Authorized: true, Playback: { } playback } reading ||
                reading.Session.PrivateGuide || reading.Session.Profile != permit.Profile ||
                reading.Account.Owner != permit.Profile || reading.Account.Library != permit.Library ||
                reading.Account.Work != work || playback.Device != device || !reading.Visible.Contains(subject))
            {
                return null;
            }
            return reading;
        }
        if (Reviewed() == null)
        {
            return false;
        }
        _screens[new(permit.Profile, device, work)] = new(permit, subject, Reviewed, chapter);
        return true;
    }

    internal void Detach(Guid profile, string device, Guid work)
    {
        var screen = new Screen(profile, device, work);
        _screens.TryRemove(screen, out _);
        _pending.TryRemove(screen, out _);
    }

    // Select the workflow from the current publication and its pending approval.
    // Consume repeats the checks and removes the exact approval atomically.
    internal bool TryResolveLookup(CompanionQuestion request, string device, out WorldCompanionRuntime? confirmation)
    {
        confirmation = null;
        var key = new Screen(request.ProfileId, device, request.WorkId);
        if (!_screens.TryGetValue(key, out var screen) || screen.Permit.Trial?.Available != true || !Current(screen.Permit))
        {
            return false;
        }
        if (request.WorldApproval == null)
        {
            return true;
        }
        if (!_pending.TryGetValue(key, out var item) || item.Token != request.WorldApproval ||
            item.Grant.Until <= Clock.GetUtcNow() || !ReferenceEquals(screen, item.Source))
        {
            return false;
        }
        confirmation = Questions();
        return true;
    }

    internal CompanionPreview? Preview(CompanionQuestion request, string device, CompanionPreferences? preferences,
        CompanionSessionDto session)
    {
        var screen = new Screen(request.ProfileId, device, request.WorkId);
        _pending.TryRemove(screen, out _);
        var now = Clock.GetUtcNow();
        if (request.WorldApproval != null || string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 180 ||
            preferences is not { NeedsReview: false } view || view.ProfileId != request.ProfileId ||
            !view.Options.Any(x => x.Id == view.Choice && !x.Cloud && !x.Personal) ||
            !Guid.TryParse(view.Choice == "inherit" ? Routing.Current().Default : view.Choice, out var id) ||
            !_screens.TryGetValue(screen, out var source) || source.Read() is not { Playback: { } playback } reading ||
            playback.Device != device || reading.Account.Owner != request.ProfileId || reading.Account.Work != request.WorkId ||
            !_routes.TryGetValue((WorldPurpose.Question, request.ProfileId, reading.Account.Library, id), out var permit) ||
            permit.Trial?.Available != true || !ReferenceEquals(source.Permit, permit) || Resolve(permit) is not { } model ||
            WorldPlaybackPolicy.Bind(reading, session, playback, now, source.Chapter) is not { } bound ||
            WorldCompanion.Prepare(bound, source.Subject, request.Question, now) is not { } turn)
        {
            return null;
        }

        var until = now.AddSeconds(60) < permit.Until ? now.AddSeconds(60) : permit.Until;
        var grant = new WorldQuestionGrant(source.Subject, bound, playback, view.Choice, view.Revision, view.Version, until);
        var token = Guid.NewGuid();
        var facts = turn.Statements;
        _pending[screen] = new(token, WorldDraftPacket.Digest(new { request.Question, facts }), source, permit, grant);
        return new(token, permit.Label, model.Model, request.Question, facts, until.ToUnixTimeSeconds());
    }

    internal async Task<CompanionPreview?> AuthorizedPreviewAsync(CompanionQuestion request, string device,
        CompanionPreferences? preferences, Func<CancellationToken, Task<CompanionSessionDto>> session,
        Func<WorldReading, CancellationToken, Task<bool>> allowed, CancellationToken ct)
    {
        var result = Preview(request, device, preferences, await session(ct));
        var key = new Screen(request.ProfileId, device, request.WorkId);
        if (result == null || !_pending.TryGetValue(key, out var pending) || pending.Token != result.Approval)
        {
            return null;
        }
        if (await allowed(pending.Grant.Reading, ct) && await session(ct) is { } live && Current(pending.Permit) &&
            _pending.TryGetValue(key, out var latest) && ReferenceEquals(latest, pending) &&
            pending.Grant.Until > Clock.GetUtcNow() && pending.Source.Read() is { } reading &&
            WorldPlaybackPolicy.Bind(reading, live, pending.Grant.Playback, Clock.GetUtcNow(), pending.Source.Chapter) is { } bound &&
            WorldCompanion.Prepare(pending.Grant.Reading, pending.Grant.Subject, request.Question, Clock.GetUtcNow())
                ?.Valid(bound, Clock.GetUtcNow()) == true)
        {
            return result;
        }
        _pending.TryRemove(new KeyValuePair<Screen, Pending>(key, pending));
        return null;
    }

    internal WorldCompanionRuntime Questions() => new QuestionSession(this);

    private sealed class QuestionSession(WorldRuntimeHost host) : WorldCompanionRuntime
    {
        private Pending? _approval;
        private Screen _screen;
        internal override bool Enabled => host.Active(WorldPurpose.Question);
        internal override WorldQuestionGrant? Consume(CompanionQuestion request, string device)
        {
            _screen = new(request.ProfileId, device, request.WorkId);
            var now = host.Clock.GetUtcNow();
            if (_approval != null || !host._pending.TryGetValue(_screen, out var item) || item.Token != request.WorldApproval ||
                !host._pending.TryRemove(new KeyValuePair<Screen, Pending>(_screen, item)) ||
                item.Grant.Until <= now || !host.Current(item.Permit) ||
                WorldCompanion.Prepare(item.Grant.Reading, item.Grant.Subject, request.Question, now) is not { } turn ||
                WorldDraftPacket.Digest(new { request.Question, facts = turn.Statements }) != item.Digest)
            {
                return null;
            }
            _approval = item;
            return item.Grant;
        }

        internal override WorldReading? Refresh(WorldQuestionGrant grant) =>
            _approval is { } item && ReferenceEquals(grant, item.Grant) && host.Current(item.Permit) &&
            host._screens.TryGetValue(_screen, out var live) && ReferenceEquals(live, item.Source) ? live.Read() : null;

        internal override long? ChapterPosition(WorldQuestionGrant grant, int chapter) => _approval?.Source.Chapter(chapter);
        internal override Task<JsonElement?> SendAsync(WorldQuestionGrant grant, object input, CancellationToken ct) =>
            throw new InvalidOperationException();
        internal override async Task<JsonElement?> SendCheckedAsync(WorldQuestionGrant grant, object input,
            Func<CancellationToken, Task<bool>> recheck, CancellationToken ct) =>
            await host.DispatchAsync(_approval!.Permit, input, recheck, ct);
    }
}
