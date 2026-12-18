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

    // A saved split or a hand-built group takes precedence over a shared identity.
    public static List<Guid[]> ArrangeFormats(IEnumerable<(Guid Id, string? Identity, string Media)> members, Guid[][]? saved)
    {
        var items = members.DistinctBy(m => m.Id).ToArray();
        var rows = Arrange(items.Select(m => m.Id), saved);
        var placed = (saved ?? []).SelectMany(row => row).ToHashSet();
        var singles = rows.Where(row => row.Length == 1).Select(row => row[0]).ToHashSet();
        var pairs = new Dictionary<Guid, Guid>();
        var joined = new HashSet<Guid>();
        foreach (var group in items.Where(m => m.Identity is { Length: > 1 } key && key[0] == 'Q'
                     && key[1] != '0' && key.Skip(1).All(char.IsAsciiDigit))
                 .GroupBy(m => m.Identity))
        {
            var pair = group.Where(m => MediaTypeParser.Parse(m.Media) is Enums.MediaType.Books or Enums.MediaType.Audiobooks).ToArray();
            if (pair.Length != 2 || MediaTypeParser.Parse(pair[0].Media) == MediaTypeParser.Parse(pair[1].Media))
            {
                continue;
            }

            var a = pair[0].Id;
            var b = pair[1].Id;
            if (!singles.Contains(a) || !singles.Contains(b) || (placed.Contains(a) && placed.Contains(b)))
            {
                continue;
            }

            if (placed.Contains(b))
            {
                (a, b) = (b, a);
            }

            pairs[a] = b;
            joined.Add(b);
        }
        return rows.Where(row => !joined.Contains(row[0]))
            .Select(row => pairs.TryGetValue(row[0], out var other) ? new[] { row[0], other } : row).ToList();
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
