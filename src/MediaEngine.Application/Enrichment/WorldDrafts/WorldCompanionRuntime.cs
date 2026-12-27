using System.Text.Json;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record WorldQuestionGrant(Guid Subject, WorldReading Reading, WorldPlayback Playback,
    string Choice, long Revision, string Version, DateTimeOffset Until);

// The issuer must atomically consume
// one confirmation for the exact question, device, visible evidence and qualified route.
internal abstract class WorldCompanionRuntime
{
    internal virtual bool Enabled => false;
    internal abstract WorldQuestionGrant? Consume(CompanionQuestion request, string device);
    internal abstract WorldReading? Refresh(WorldQuestionGrant grant);
    internal abstract long? ChapterPosition(WorldQuestionGrant grant, int chapter);
    internal abstract Task<JsonElement?> SendAsync(WorldQuestionGrant grant, object input, CancellationToken ct);

    internal virtual Task<JsonElement?> SendCheckedAsync(WorldQuestionGrant grant, object input,
        Func<CancellationToken, Task<bool>> recheck, CancellationToken ct) => SendAsync(grant, input, ct);

    internal async Task<WorldAnswer?> LookupAsync(CompanionQuestion request, string device,
        Func<CancellationToken, Task<CompanionPreferences?>> preferences,
        Func<CancellationToken, Task<CompanionSessionDto>> session, TimeProvider clock, CancellationToken ct,
        Func<WorldReading, CancellationToken, Task<bool>>? allowed = null)
    {
        if (!Enabled || request.WorldApproval is not Guid token || token == Guid.Empty ||
            string.IsNullOrWhiteSpace(device) || ct.IsCancellationRequested ||
            await preferences(ct) is not { NeedsReview: false } initial ||
            initial.ProfileId != request.ProfileId || initial.Choice == "off" ||
            !initial.Options.Any(x => x.Id == initial.Choice && !x.Cloud && !x.Personal) ||
            Consume(request, device) is not { } grant || grant.Playback.Device != device ||
            grant.Reading.Account.Owner != request.ProfileId || grant.Reading.Account.Work != request.WorkId ||
            grant.Reading.Playback != grant.Playback || grant.Version != initial.Version ||
            grant.Choice != initial.Choice || grant.Revision != initial.Revision)
        {
            return null;
        }

        var turn = WorldCompanion.Prepare(grant.Reading, grant.Subject, request.Question, clock.GetUtcNow());
        if (turn == null)
        {
            return null;
        }

        var selected = await session(ct);
        WorldReading? Current() => Enabled && !ct.IsCancellationRequested && grant.Until > clock.GetUtcNow() &&
            Refresh(grant) is { } reading && reading.Playback == grant.Playback
            ? WorldPlaybackPolicy.Bind(reading, selected, grant.Playback, clock.GetUtcNow(),
                chapter => ChapterPosition(grant, chapter)) : null;

        async Task<bool> Recheck(CancellationToken cancellation)
        {
            selected = await session(cancellation);
            var view = await preferences(cancellation);
            return view is { NeedsReview: false } && view.ProfileId == request.ProfileId &&
                view.Choice == grant.Choice && view.Version == grant.Version && view.Revision == grant.Revision &&
                view.Options.Any(x => x.Id == view.Choice && !x.Cloud && !x.Personal) &&
                (allowed == null || await allowed(grant.Reading, cancellation)) && turn.Valid(Current(), clock.GetUtcNow());
        }

        var answer = await turn.AskAsync(true, Current, async (payload, cancellation) =>
            await Recheck(cancellation) ? await SendCheckedAsync(grant, payload, Recheck, cancellation) : null, clock, ct);
        return answer != null && await Recheck(ct) ? turn.Display(Current(), clock.GetUtcNow()) : null;
    }
}
