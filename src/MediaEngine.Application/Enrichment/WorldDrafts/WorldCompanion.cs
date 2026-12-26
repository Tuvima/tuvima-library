using System.Collections.Frozen;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record WorldReading(CompanionBoundary Session, StoryAccount Account, Guid Asset,
    Guid Edition, long Position, WorldIdentities Ids, FrozenSet<Guid> Visible, Assertion[] Claims,
    FrozenSet<(Guid Source, long Revision)> Shareable, bool Authorized);

internal sealed record WorldAnswer(string Statement, Citation Citation)
{
    public override string ToString() => "Reviewed World answer";
}

// No registration. Only a reviewed graph can supply a fact. Drafts, unconfirmed placements
// and generated prose have no conversion to an answer. The caller must recheck at display.
internal sealed class WorldCompanion
{
    private readonly WorldReading _start;
    private readonly Guid _subject;
    private readonly WorldAnswer[] _answers;
    private readonly CompanionTurn _turn;
    private WorldAnswer? _selected;

    private WorldCompanion(WorldReading start, Guid subject, string question, WorldAnswer[] answers)
    {
        _start = start;
        _subject = subject;
        _answers = answers;
        _turn = new(start.Session, question, answers.Select(x => new CompanionFact(x.Statement, true, true, start.Position)),
            start.Position, false, true);
    }

    private static WorldAnswer[] Project(WorldReading reading, Guid subject, DateTimeOffset now)
    {
        var session = reading.Session;
        if (!reading.Authorized || session.PrivateGuide || session.Session == Guid.Empty ||
            session.Profile != reading.Account.Owner || reading.Ids.Account != reading.Account ||
            reading.Asset == Guid.Empty || session.Asset != reading.Asset || reading.Edition == Guid.Empty ||
            !Guid.TryParse(session.Edition, out var edition) || edition != reading.Edition ||
            !Guid.TryParse(session.Guide, out var guide) || guide != reading.Account.Continuity ||
            reading.Position < 0 || session.Revision != reading.Ids.Revision || session.Access <= 0)
        {
            return [];
        }
        var graph = new WorldConnections(reading.Ids,
            new(reading.Account, reading.Edition, reading.Position, now, reading.Visible), reading.Claims);
        if (!graph.Contains(subject))
        {
            return [];
        }
        var answers = new List<WorldAnswer>();
        foreach (var link in graph.Links(subject))
        {
            var citation = link.Sources.FirstOrDefault(x => reading.Shareable.Contains((x.Source, x.Revision))
                && x.Reference.Length <= 160 && !x.Reference.Any(char.IsControl));
            if (citation == null)
            {
                continue;
            }
            string statement = $"{reading.Ids.Entries[subject].Name} · {link.Label} · {reading.Ids.Entries[link.To].Name}";
            if (statement.Length <= 350 && !statement.Any(char.IsControl))
            {
                answers.Add(new(statement, citation));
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

    private bool Valid(WorldReading? state, DateTimeOffset now)
    {
        if (state == null || state.Account != _start.Account || state.Session != _start.Session ||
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
