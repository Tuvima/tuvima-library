namespace MediaEngine.Domain.Services;

/// <summary>Layout is applied only to the current authorized membership. Unknown ids cannot add items.</summary>
public static class CollectionPositions
{
    public const int Limit = 5000;

    public static bool IsValid(Guid[][] positions)
    {
        var seen = new HashSet<Guid>();
        return positions.Length <= Limit && positions.All(row => row is { Length: > 0 }
            && row.All(id => id != Guid.Empty && seen.Add(id) && seen.Count <= Limit));
    }

    // Preserve the slots of new rule matches. Saved positions replace the slots of the
    // titles the editor arranged, with a group consuming just its first member's slot.
    public static List<Guid[]> Arrange(IEnumerable<Guid> members, Guid[][]? saved)
    {
        var ordered = members.Distinct().ToList();
        if (saved is not { Length: > 0 })
        {
            return ordered.Select(id => new[] { id }).ToList();
        }

        var eligible = ordered.ToHashSet();
        var rows = saved.Select(row => row.Where(eligible.Contains).ToArray()).Where(row => row.Length > 0).ToList();
        var owner = new Dictionary<Guid, Guid>();
        foreach (var row in rows)
        {
            foreach (var id in row)
            {
                owner[id] = row[0];
            }
        }

        var visited = new HashSet<Guid>();
        var result = new List<Guid[]>();
        var next = 0;
        foreach (var id in ordered)
        {
            if (!owner.TryGetValue(id, out var group))
            {
                result.Add([id]);
            }
            else if (visited.Add(group))
            {
                result.Add(rows[next++]);
            }
        }
        return result;
    }
}
