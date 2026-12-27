using System.Collections.Frozen;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record WorldReading(CompanionBoundary Session, StoryAccount Account, Guid Asset,
    Guid Edition, long Position, WorldIdentities Ids, FrozenSet<Guid> Visible, Assertion[] Claims,
    FrozenSet<(Guid Source, long Revision)> Shareable, bool Authorized, WorldPlayback? Playback = null, WorldEncounter[]? Related = null,
    WorldPlacement[]? Placements = null);

internal sealed record WorldAnswer(string Statement, Citation Citation, Connection Fact, Guid Work)
{
    public override string ToString() => "Reviewed World answer";
}

// Only a reviewed graph can supply a fact. Drafts, unconfirmed placements
// and generated prose have no conversion to an answer. The caller must recheck at display.
internal sealed class WorldCompanion
{
    private readonly WorldReading _start;
    private readonly Guid _subject;
    private readonly WorldAnswer[] _answers;
    private readonly CompanionTurn _turn;
    internal string[] Statements => _answers.Select(a => a.Statement).ToArray();
    private WorldAnswer? _selected;

    private WorldCompanion(WorldReading start, Guid subject, string question, WorldAnswer[] answers)
    {
        _start = start;
        _subject = subject;
        _answers = answers;
        _turn = new(start.Session, question, answers.Select(x => new CompanionFact(x.Statement, true, true, start.Position)),
            start.Position, false, true);
    }

    internal static WorldAnswer? OneDetail(WorldReading state, Guid subject, Connection fact, DateTimeOffset now) =>
        state.Playback is { AllowDetail: true } ? Current(state, subject, now, true, fact).FirstOrDefault() : null;

    private static WorldAnswer[] Project(WorldReading reading, Guid subject, DateTimeOffset now)
    {
        var mode = reading.Playback?.Mode ?? WorldSpoilers.Strict;
        var answers = Current(reading, subject, now, mode == WorldSpoilers.Unrestricted).ToList();
        if (mode != WorldSpoilers.Strict && reading.Related != null && InScope(reading) &&
            reading.Visible.Contains(subject) && reading.Ids.Entries.TryGetValue(subject, out var entry) &&
            entry.Authority is { } authority)
        {
            foreach (var prior in reading.Related.Take(12))
            {
                var other = prior.Reading;
                if (!prior.Confirmed || other.Account.Work == reading.Account.Work ||
                    other.Account != (reading.Account with { Work = other.Account.Work }) ||
                    !other.Ids.Entries.TryGetValue(prior.Subject, out var match) ||
                    match.Authority != authority || match.Class != entry.Class)
                {
                    continue;
                }
                // Keep separate citations and never borrow the current work's position.
                answers.AddRange(Current(other, prior.Subject, now, mode == WorldSpoilers.Unrestricted)
                    .Select(x => x with { Statement = "Related work · " + x.Statement }));
            }
        }
        return answers.Where(x => x.Statement.Length <= 350)
            .GroupBy(x => x.Statement, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single()).Take(6).ToArray();
    }

    private static bool InScope(WorldReading reading)
    {
        var session = reading.Session;
        if (!reading.Authorized || session.PrivateGuide || session.Session == Guid.Empty ||
            session.Profile != reading.Account.Owner || reading.Ids.Account != reading.Account ||
            reading.Asset == Guid.Empty || session.Asset != reading.Asset || reading.Edition == Guid.Empty ||
            !Guid.TryParse(session.Edition, out var edition) || edition != reading.Edition ||
            !Guid.TryParse(session.Guide, out var guide) || guide != reading.Account.Continuity ||
            reading.Position < 0 || session.Revision != reading.Ids.Revision || session.Access <= 0)
        {
            return false;
        }
        return true;
    }

    private static WorldAnswer[] Current(WorldReading reading, Guid subject, DateTimeOffset now, bool unrestricted, Connection? only = null)
    {
        if (!InScope(reading))
        {
            return [];
        }
        var sources = reading.Claims.Concat((reading.Placements ?? []).Where(p => p.Applies(reading)).Select(p => p.Claim));
        var graph = new WorldConnections(reading.Ids,
            new(reading.Account, reading.Edition, unrestricted ? long.MaxValue : reading.Position, now, reading.Visible), sources);
        if (!graph.Contains(subject))
        {
            return [];
        }
        var answers = new List<WorldAnswer>();
        foreach (var link in graph.Links(subject))
        {
            if (only != null && link.Fact != only)
            {
                continue;
            }
            var citation = link.Sources.FirstOrDefault(x => reading.Shareable.Contains((x.Source, x.Revision))
                && x.Reference.Length <= 160 && !x.Reference.Any(char.IsControl));
            if (citation == null)
            {
                continue;
            }
            string statement = $"{reading.Ids.Entries[subject].Name} · {link.Label} · {reading.Ids.Entries[link.To].Name}";
            if (statement.Length <= 350 && !statement.Any(char.IsControl))
            {
                answers.Add(new(statement, citation, link.Fact, reading.Account.Work));
            }
        }
        return answers.GroupBy(x => x.Statement, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single()).Take(6).ToArray();
    }

    internal static WorldCompanion? Prepare(WorldReading state, Guid subject, string question, DateTimeOffset now)
    {
        var answers = Project(state, subject, now);
        return answers.Length == 0 ? null : new(state, subject, question, answers);
    }

    internal bool Valid(WorldReading? state, DateTimeOffset now)
    {
        if (state == null || state.Account != _start.Account || state.Session != _start.Session || state.Playback != _start.Playback ||
            state.Position < _start.Position)
        {
            return false;
        }

        var visible = Project(state, _subject, now);
        return _answers.All(visible.Contains);
    }

    internal async Task<WorldAnswer?> AskAsync(bool confirmed, Func<WorldReading?> current,
        Func<object, CancellationToken, Task<System.Text.Json.JsonElement?>> simulate,
        TimeProvider clock, CancellationToken cancellation)
    {
        (CompanionBoundary, long) Current()
        {
            var state = current();
            return Valid(state, clock.GetUtcNow()) ? (state!.Session, state.Position) : (_start.Session, -1);
        }

        var result = await _turn.RunAsync(confirmed, Current, simulate, cancellation);
        if (result == null || cancellation.IsCancellationRequested)
        {
            return null;
        }
        _selected = _answers.Single(x => x.Statement == result);
        return Display(current(), clock.GetUtcNow());
    }

    internal WorldAnswer? Display(WorldReading? current, DateTimeOffset now)
    {
        if (!Valid(current, now))
        {
            _selected = null;
        }
        return _selected;
    }
}
