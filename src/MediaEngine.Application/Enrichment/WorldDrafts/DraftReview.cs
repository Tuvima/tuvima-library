namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record WorldFact(Guid Target, DraftField Field, Guid? Subject, string Value,
    string Language, string SpoilerClass = "unplaced");

internal sealed record FactOrigin(Guid[] Evidence, string Method, string Model, long Revision);
internal sealed record DraftDecision(int Index, Guid? Match = null, string? Edit = null, bool Dismiss = false);
internal sealed record DraftDiff(int Index, DraftProposal Proposal, WorldItem[] Candidates, bool Dismissed);

/// <summary>Copy-on-write rehearsal for the WP14 editor. One scope per instance, no persistent writes.</summary>
internal sealed class DraftReview(DraftPacket packet, string model)
{
    private sealed class State
    {
        public Dictionary<Guid, WorldItem> Items { get; init; } = [];
        public Dictionary<WorldFact, FactOrigin> Facts { get; init; } = [];
        public Dictionary<Guid, Guid> Redirects { get; init; } = [];
        public HashSet<DraftProposalKey> Dismissed { get; init; } = [];

        public State Copy() => new()
        {
            Items = new(Items),
            Facts = new(Facts),
            Redirects = new(Redirects),
            Dismissed = new(Dismissed)
        };
    }

    private sealed record DraftProposalKey(DraftField Field, Guid? Subject, string Reference, string Value);

    private readonly Stack<State> _history = new();
    private State _state = new() { Items = packet.Items.Values.ToDictionary(x => x.Id) };
    public long Revision { get; private set; } = packet.Scope.Revision;
    public IReadOnlyList<WorldItem> Items => _state.Items.Values.ToArray();
    public IReadOnlyList<WorldFact> For(Guid item) =>
        _state.Facts.Keys.Where(x => x.Target == item || x.Subject == item).ToArray();
    public FactOrigin Origin(WorldFact fact) => _state.Facts[fact];

    private static DraftProposalKey Key(DraftProposal proposal) =>
        new(proposal.Field, proposal.Subject, proposal.Reference, proposal.Value);

    public DraftDiff[] Compare(DraftChanges changes) =>
        changes.Scope != packet.Scope ? [] : changes.Rows.Select((r, i) => new DraftDiff(i, r,
            r.Field == DraftField.Entry ? Items.Where(x => x.Kind == r.Kind &&
                string.Equals(x.Name.Trim(), r.Value.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray() : [],
            _state.Dismissed.Contains(Key(r)))).ToArray();

    private void Commit(State state)
    {
        _history.Push(_state);
        _state = state;
        Revision++;
    }

    public bool Apply(DraftChanges changes, IReadOnlyList<DraftDecision> decisions, WorldScope current,
        long expected, DateTimeOffset now)
    {
        if (current != packet.Scope || changes.Scope != current || expected != Revision ||
            decisions.Count == 0 || decisions.DistinctBy(d => d.Index).Count() != decisions.Count)
        {
            return false;
        }

        var diff = Compare(changes);
        var next = _state.Copy();
        var targets = packet.Items.ToDictionary(p => p.Key, p => p.Value.Id);
        var changed = false;
        foreach (var decision in decisions.OrderBy(d => d.Index))
        {
            if (decision.Index < 0 || decision.Index >= diff.Length || diff[decision.Index].Dismissed)
            {
                return false;
            }
            var row = diff[decision.Index];
            var proposal = row.Proposal;
            if (decision.Dismiss)
            {
                changed |= next.Dismissed.Add(Key(proposal));
                continue;
            }

            if (!proposal.Supported || proposal.Evidence.Length == 0 ||
                proposal.Evidence.Any(id => !packet.Evidence.Values.Any(e => e.Id == id && e.Expires > now)))
            {
                return false;
            }
            if (proposal.Field == DraftField.Entry)
            {
                if (decision.Edit != null)
                {
                    return false;
                }
                if (decision.Match is { } match)
                {
                    if (!row.Candidates.Any(i => i.Id == match))
                    {
                        return false;
                    }
                    targets[proposal.Reference] = match;
                }
                else
                {
                    if (next.Items.Values.Any(x => x.Kind == proposal.Kind &&
                        x.Name.Trim().Equals(proposal.Value, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                    var id = Guid.NewGuid();
                    next.Items.Add(id, new(id, proposal.Kind, proposal.Value, current.Continuity));
                    targets[proposal.Reference] = id;
                    changed = true;
                }
                continue;
            }

            if (!targets.TryGetValue(proposal.Reference, out var target) || !next.Items.ContainsKey(target) ||
                decision.Match != null || decision.Edit != null && proposal.Field != DraftField.Introduction ||
                decision.Edit is { } edit && (string.IsNullOrWhiteSpace(edit) || edit.Length > 500))
            {
                return false;
            }
            var fact = new WorldFact(target, proposal.Field, proposal.Subject, decision.Edit?.Trim() ?? proposal.Value, current.Language);
            if (next.Facts.TryGetValue(fact, out var old))
            {
                var sources = old.Evidence.Union(proposal.Evidence).ToArray();
                changed |= sources.Length != old.Evidence.Length;
                next.Facts[fact] = old with { Evidence = sources };
            }
            else
            {
                if (fact.Field == DraftField.Introduction && next.Facts.Keys.Any(f =>
                    f.Target == target && f.Field == fact.Field && f.Language == fact.Language))
                {
                    return false;
                }
                next.Facts.Add(fact, new(proposal.Evidence.ToArray(), decision.Edit == null ? "reviewed" : "user",
                    model, current.EvidenceRevision));
                changed = true;
            }
        }
        if (changed)
        {
            Commit(next);
        }
        return changed;
    }

    public bool Attach(Guid item, string authority, long expected)
    {
        if (expected != Revision || !_state.Items.TryGetValue(item, out var entry) || entry.Authority != null ||
            string.IsNullOrWhiteSpace(authority) || Items.Any(x => x.Authority == authority))
        {
            return false;
        }
        var next = _state.Copy();
        next.Items[item] = entry with { Authority = authority };
        Commit(next);
        return true;
    }

    public bool Merge(Guid from, Guid into, long expected)
    {
        if (expected != Revision || from == into || !_state.Items.TryGetValue(from, out var alias) ||
            !_state.Items.TryGetValue(into, out var item) || alias.Kind != item.Kind ||
            alias.Authority != null && alias.Authority != item.Authority)
        {
            return false;
        }
        var next = _state.Copy();
        next.Items.Remove(from);
        next.Redirects[from] = into;
        foreach (var (fact, origin) in _state.Facts.Where(p => p.Key.Target == from || p.Key.Subject == from))
        {
            next.Facts.Remove(fact);
            var merged = fact with { Target = fact.Target == from ? into : fact.Target, Subject = fact.Subject == from ? into : fact.Subject };
            if (next.Facts.TryGetValue(merged, out var existing))
            {
                next.Facts[merged] = existing with { Evidence = origin.Evidence.Union(existing.Evidence).ToArray() };
            }
            else
            {
                next.Facts.Add(merged, origin);
            }
        }
        Commit(next);
        return true;
    }

    // Splitting the most recent merge restores the exact prior graph, including separate provenance.
    public bool Undo(long expected)
    {
        if (expected != Revision || !_history.TryPop(out var previous))
        {
            return false;
        }
        _state = previous;
        Revision++;
        return true;
    }
}
