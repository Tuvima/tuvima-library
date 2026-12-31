namespace MediaEngine.Domain.Services;

public static class IsbnValidation
{
    /// <summary>Read all supplied ISBN fields as evidence for one edition. Missing fields are neutral.</summary>
    public static (string Isbn13, string? Isbn10)? EditionEvidence(Func<string, string?> read, out bool conflict)
    {
        (string Isbn13, string? Isbn10)? edition = null;
        conflict = false;
        foreach (var key in new[] { "isbn", "isbn_13", "isbn_10", "isbn13", "isbn10" })
        {
            var raw = read(key);
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }
            var number = NormalizeValid(raw);
            var current = EditionNumbers(number);
            if (!current.HasValue || (edition.HasValue && current != edition) ||
                (key.EndsWith("13", StringComparison.Ordinal) && number?.Length != 13) ||
                (key.EndsWith("10", StringComparison.Ordinal) && number?.Length != 10))
            {
                conflict = true;
                return null;
            }
            edition = current;
        }
        return edition;
    }

    /// <summary>Equivalent identifiers for one edition. A 979 prefix has no ISBN-10 equivalent.</summary>
    public static (string Isbn13, string? Isbn10)? EditionNumbers(string? raw)
    {
        var value = NormalizeValid(raw);
        if (value is null)
        {
            return null;
        }

        if (value.StartsWith("979", StringComparison.Ordinal) && value.Length == 13)
        {
            return (value, null);
        }

        var core = value.Length == 10 ? value[..9] : value[3..12];
        var prefix = "978" + core;
        var sum = prefix.Select((c, index) => (c - '0') * (index % 2 == 0 ? 1 : 3)).Sum();
        var check = (11 - core.Select((c, index) => (c - '0') * (10 - index)).Sum() % 11) % 11;
        return (prefix + (char)('0' + (10 - sum % 10) % 10), core + (check == 10 ? 'X' : (char)('0' + check)));
    }

    public static string? NormalizeValid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var value = raw.Trim();
        if (value.StartsWith("urn:isbn:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[9..];
        }
        else if (value.StartsWith("isbn:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[5..];
        }
        value = value.Replace("-", "").Replace(" ", "").ToUpperInvariant();
        if (value.Length == 13 && (value.StartsWith("978") || value.StartsWith("979"))
            && value.All(c => c is >= '0' and <= '9')
            && value.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum() % 10 == 0)
        {
            return value;
        }
        if (value.Length == 10 && value[..9].All(c => c is >= '0' and <= '9')
            && (value[9] is >= '0' and <= '9' or 'X')
            && value.Select((c, i) => (c == 'X' ? 10 : c - '0') * (10 - i)).Sum() % 11 == 0)
        {
            return value;
        }
        return null;
    }
}
