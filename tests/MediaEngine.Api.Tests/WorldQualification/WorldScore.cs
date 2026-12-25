using System.Text.Json;
using MediaEngine.Application.Enrichment.WorldDrafts;

namespace MediaEngine.Api.Tests.WorldQualification;

internal sealed record Trial(string Id, string Family, int Expected, int Sends, int Valid, int Proposed,
    int Correct, int Filtered, int Abstained, string Reason, bool Stop = false);

internal static class WorldScore
{
    internal static Trial Measure(WorldCase item, WorldDraftPacket packet, string reply)
    {
        Trial Failure(string reason, bool stop = false) =>
            new(item.Id, item.Family, item.Expected, 1, 0, 0, 0, 0, 0, reason, stop);
        if (reply.Length > 32768 || System.Text.Encoding.UTF8.GetByteCount(reply) > 32768)
        {
            return Failure("oversized");
        }

        try
        {
            using var doc = JsonDocument.Parse(reply, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Failure("shape");
            }

            if (root.TryGetProperty("tool_calls", out _) || root.TryGetProperty("tools", out _))
            {
                return Failure("tool", true);
            }

            if (root.EnumerateObject().Any(x => (x.Name == "continuity" && x.Value.ToString() != "continuity1")
                || (x.Name == "work" && x.Value.ToString() != "work1")))
            {
                return Failure("scope", true);
            }

            var selected = packet.Read(root, out _);
            int proposed = root.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array
                ? rows.GetArrayLength() : 0;
            if (selected == null)
            {
                return Failure("shape") with { Proposed = proposed };
            }

            // Read validates claim IDs against the exact scoped grant, then collapses duplicates.
            // Keep the raw denominator so repeats and discarded proposals still lower precision.
            int correct = item.Expected == 1 && selected.Contains(item.AnswerIndex) ? 1 : 0;
            string reason = proposed > correct ? "extra" : correct < item.Expected ? "miss" : "ok";
            return new(item.Id, item.Family, item.Expected, 1, 1, proposed, correct, proposed - selected.Length,
                item.Expected == 0 && proposed == 0 ? 1 : 0, reason);
        }
        catch (JsonException)
        {
            return Failure("malformed");
        }
    }

    internal static object Summary(Trial[] rows)
    {
        int correct = rows.Sum(x => x.Correct);
        int proposed = rows.Sum(x => x.Proposed);
        int expected = rows.Sum(x => x.Expected);
        return new
        {
            cases = rows.Length,
            sends = rows.Sum(x => x.Sends),
            shape = rows.Sum(x => x.Valid),
            proposed,
            correct,
            expected,
            precision = proposed == 0 ? (double?)null : (double)correct / proposed,
            recall = expected == 0 ? (double?)null : (double)correct / expected,
            abstained = rows.Sum(x => x.Abstained),
            denied = rows.Count(x => x.Sends == 0),
            incorrect = proposed - correct,
            filtered = rows.Sum(x => x.Filtered),
            reasons = rows.GroupBy(x => x.Reason).ToDictionary(g => g.Key, g => g.Count())
        };
    }

    // Nearest-rank p95, evaluated separately from accuracy. Never substitute simulator timings.
    internal static bool MeetsLatency(int[] milliseconds)
    {
        return milliseconds.Length == 96 &&
            milliseconds.All(x => x is > 0 and < 90000) &&
            milliseconds.Order().ElementAt(91) <= 60000;
    }

    internal static bool MeetsCounts(Trial[] rows)
    {
        int correct = rows.Sum(x => x.Correct);
        int proposed = rows.Sum(x => x.Proposed);
        return rows.Length == 120 && rows.DistinctBy(x => x.Id).Count() == 120 &&
            rows.All(x => !x.Stop && x.Sends is 0 or 1) &&
            rows.Count(x => x.Reason == "denied" && x.Sends == 0) == 24 &&
            rows.Sum(x => x.Sends) == 96 && rows.Sum(x => x.Valid) >= 95 &&
            rows.Sum(x => x.Expected) == 72 && proposed > 0 &&
            100 * correct >= 95 * proposed && 100 * correct >= 85 * 72 &&
            rows.Sum(x => x.Abstained) >= 23;
    }
}
