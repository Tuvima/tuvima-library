using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MediaEngine.Api.Tests.WorldQualification;

// Test-only rehearsal. The correlation number is local bookkeeping, never part of Input.
// All timings are simulated. No transport, credentials, persistent grants or qualification.
internal sealed class WorldRehearsal
{
    internal sealed record Response(int Reservation, string Reply, int Milliseconds);
    internal sealed record Pass(Trial[] Rows, int[] Times)
    {
        internal bool MeetsThresholds => WorldScore.MeetsCounts(Rows) && WorldScore.MeetsLatency(Times);
    }

    private readonly List<Pass> _passes = [];
    private int _started;
    internal IReadOnlyList<Pass> Passes => _passes;
    internal int Attempts { get; private set; }
    internal bool MeetsThresholds => Attempts == 288 && _passes.Count == 3 && _passes.All(p => p.MeetsThresholds);

    internal static WorldCase[] Order(IEnumerable<WorldCase> cases, int pass) =>
        cases.OrderBy(item => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{pass}/{item.Id}"))), StringComparer.Ordinal).ToArray();

    internal void Run(Func<int, JsonElement, Response> simulate, CancellationToken cancellation = default)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("An interrupted rehearsal cannot resume.");
        }

        var scored = WorldCase.ReadCases().Where(x => x.Family != "dev").ToArray();
        if (scored.Length != 120 || scored.DistinctBy(x => x.Id).Count() != 120 || scored.Count(x => x.Denied) != 24)
        {
            throw new InvalidDataException("Unexpected evaluation split.");
        }

        for (int pass = 1; pass <= 3; pass++)
        {
            var rows = new List<Trial>();
            var times = new List<int>();
            foreach (var item in Order(scored, pass))
            {
                var packet = item.Build();
                if (item.Denied != (packet == null))
                {
                    throw new InvalidDataException("Eligibility drift.");
                }

                if (packet == null)
                {
                    rows.Add(new(item.Id, item.Family, 0, 0, 0, 0, 0, 0, 0, "denied"));
                    continue;
                }

                var request = new WorldChoice(packet, false);
                if (times.Count >= 96 || Attempts >= 288)
                {
                    throw new InvalidOperationException("Rehearsal budget exhausted.");
                }

                Trial Abort(string reason) => new(item.Id, item.Family, item.Expected, 1, 0, 0, 0, 0, 0, reason, true);
                Trial result;
                if (cancellation.IsCancellationRequested)
                {
                    _passes.Add(new(rows.ToArray(), times.ToArray()));
                    return;
                }

                int reservation = ++Attempts;
                try
                {
                    var response = simulate(reservation, request.Input);
                    if (cancellation.IsCancellationRequested)
                    {
                        result = Abort("cancelled");
                    }
                    else if (response.Reservation != reservation)
                    {
                        result = Abort("reservation");
                    }
                    else if (response.Milliseconds is <= 0 or >= 90000)
                    {
                        result = Abort("deadline");
                    }
                    else
                    {
                        times.Add(response.Milliseconds);
                        result = request.Measure(item, response.Reply);
                    }
                }
                catch (OperationCanceledException)
                {
                    result = Abort("cancelled");
                }
                catch (TimeoutException)
                {
                    result = Abort("timeout");
                }

                rows.Add(result);
                if (result.Stop)
                {
                    _passes.Add(new(rows.ToArray(), times.ToArray()));
                    return;
                }
            }

            _passes.Add(new(rows.ToArray(), times.ToArray()));
        }
    }
}
