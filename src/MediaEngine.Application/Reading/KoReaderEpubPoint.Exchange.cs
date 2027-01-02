using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    private static KoReaderEpubPoint? ExchangeText(XElement node, Match match, int offset, bool fromReader,
        bool block, string input, string xp, string cfi)
    {
        // XPointers number direct text runs. CFIs count the gaps between child elements,
        // including empty gaps. Only translate when both readers see the same sequence.
        var chunk = 1;
        var runs = new List<(int Chunk, string Text)>();
        foreach (var part in node.Nodes())
        {
            if (part is XElement child && child.Name.Namespace == node.Name.Namespace && Inline(child))
            {
                chunk += 2;
            }
            else if (part is XText text && !string.IsNullOrWhiteSpace(text.Value) &&
                (runs.Count == 0 || runs[^1].Chunk != chunk))
            {
                runs.Add((chunk, text.Value));
            }
            else
            {
                return null;
            }
        }

        var index = 0;
        if (fromReader)
        {
            if (match.Groups["run"].Success)
            {
                if (!int.TryParse(match.Groups["run"].Value, CultureInfo.InvariantCulture, out var ordinal) || ordinal < 1)
                {
                    return null;
                }
                index = ordinal - 1;
            }
            else if (block ? runs.Count == 0 || runs[0].Chunk != 1 : runs.Count != 1)
            {
                return null;
            }
        }
        else
        {
            if (!int.TryParse(match.Groups["chunk"].Value, CultureInfo.InvariantCulture, out var target))
            {
                return null;
            }
            index = runs.FindIndex(run => run.Chunk == target);
        }
        if (index < 0 || index >= runs.Count)
        {
            return null;
        }
        var (slot, value) = runs[index];
        if (offset > value.Length || value.Contains("  ", StringComparison.Ordinal) ||
            value.Any(c => char.IsSurrogate(c) || char.IsControl(c) || c == '\u00ad' || c != ' ' && char.IsWhiteSpace(c)) ||
            (slot == 1 && value.StartsWith(' ')) || (slot == chunk && value.EndsWith(' ')))
        {
            return null;
        }
        var suffix = runs.Count == 1 ? "" : FormattableString.Invariant($"[{index + 1}]");
        return fromReader
            ? new(input, FormattableString.Invariant($"{cfi}/{slot}:{offset})"))
            : new(FormattableString.Invariant($"{xp}/text(){suffix}.{offset}"), input);
    }
}
