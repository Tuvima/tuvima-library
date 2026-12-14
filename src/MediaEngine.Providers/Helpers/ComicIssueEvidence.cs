using MediaEngine.Domain;
using MediaEngine.Domain.Services;

namespace MediaEngine.Providers.Helpers;

/// <summary>Keep typed issue identifiers distinct from volume and character identifiers.</summary>
internal static class ComicIssueEvidence
{
    internal const string GcdIssue = "gcd_issue_id";

    internal static Dictionary<string, string> IssueIds(IReadOnlyDictionary<string, string>? ids)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ids is null)
        {
            return result;
        }

        if (ids.TryGetValue(BridgeIdKeys.ComicVineId, out var value))
        {
            var id = value.Split("::", 2)[0].Trim();
            if (id.StartsWith("4000-", StringComparison.Ordinal))
            {
                id = id[5..];
            }

            if (id.Length > 0 && id[0] != '0' && id.All(char.IsAsciiDigit))
            {
                result[BridgeIdKeys.ComicVineId] = "4000-" + id;
            }
        }
        if (ids.TryGetValue(GcdIssue, out var issue)
            && IdentifierNormalizationService.NormalizeRaw("P11308", issue) is { } valid)
        {
            result[GcdIssue] = valid;
        }

        return result;
    }

    internal static bool Matches(IReadOnlyDictionary<string, string>? expected,
        IReadOnlyDictionary<string, string>? returned)
    {
        var issueIds = IssueIds(expected);
        if (returned is null || issueIds.Count == 0)
        {
            return false;
        }

        var matched = false;
        foreach (var (key, id) in issueIds)
        {
            if (!returned.TryGetValue(key, out var actual))
            {
                continue;
            }

            if (actual != id)
            {
                return false;
            }

            matched = true;
        }
        return matched;
    }
}
