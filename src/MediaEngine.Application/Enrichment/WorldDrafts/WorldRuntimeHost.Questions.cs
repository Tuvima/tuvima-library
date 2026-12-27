using System.Collections.Concurrent;
using System.Text.Json;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class WorldRuntimeHost
{
    private readonly record struct Screen(Guid Profile, string Device, Guid Work);
    private sealed record Published(Guid Subject, Func<WorldReading?> Read, Func<int, long?> Chapter);
    private sealed record Pending(Guid Token, string Digest, Published Source, WorldRoutePermit Permit, WorldQuestionGrant Grant);
    private readonly ConcurrentDictionary<Screen, Published> _screens = new();
    private readonly ConcurrentDictionary<Screen, Pending> _pending = new();

    // Only reviewed, rights-cleared World Builder projections. PrivateWorldStore is deliberately absent.
    internal void Attach(Guid profile, string device, Guid work, Guid subject, Func<WorldReading?> read, Func<int, long?> chapter)
    {
        Detach(profile, device, work);
        _screens[new(profile, device, work)] = new(subject, read, chapter);
    }

    internal void Detach(Guid profile, string device, Guid work)
    {
        var screen = new Screen(profile, device, work);
        _screens.TryRemove(screen, out _);
        _pending.TryRemove(screen, out _);
    }

    internal bool Attached(CompanionQuestion request, string device) => Active(WorldPurpose.Question) &&
        _screens.ContainsKey(new(request.ProfileId, device, request.WorkId));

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
            Resolve(permit) is not { } model ||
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
