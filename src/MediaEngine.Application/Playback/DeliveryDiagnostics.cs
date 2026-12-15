using System.Diagnostics;
using System.Globalization;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed class DeliveryDiagnostics(PlaybackActivityRegistry registry, DeliveryHistoryStore store,
    IConfigurationLoader configuration, TimeProvider clock, EncodeSlotGate slots)
{
    private readonly Queue<ServerLoadDto> _samples = new();
    private DateTimeOffset _previous;
    private TimeSpan _cpu;
    private DateTimeOffset _nextExpiry;

    public ServerLoadDto[] Performance()
    {
        lock (_samples)
        {
            return _samples.Where(s => s.At > clock.GetUtcNow().AddMinutes(-15)).ToArray();
        }
    }

    internal async Task SampleAsync(double? share, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var elapsed = (now - _previous).TotalSeconds;
        var measured = _previous != default && elapsed > 0;
        var bytes = registry.TakeBytes();
        var jobs = registry.Encodes;
        var running = jobs.Where(e => !e.WaitingForSlot).ToArray();
        var occupied = running.Count(e => e.Kind == PlayingNowKinds.OfflineEncode || e.Step == PlayingNowSteps.EncodingPicture);
        var sample = new ServerLoadDto(now,
            measured ? Math.Clamp(100 * (cpu - _cpu).TotalSeconds / (elapsed * Environment.ProcessorCount), 0, 100) : null,
            process.WorkingSet64, share * 100, running.Length, jobs.Count - running.Length, occupied, slots.Limit,
            measured ? bytes * 8d / elapsed / 1_000_000 : null);
        _previous = now;
        _cpu = cpu;
        lock (_samples)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > 180)
            {
                _samples.Dequeue();
            }
        }

        var batch = new List<DeliveryInterval>();
        while (batch.Count < 512 && registry.Intervals.TryRead(out var item))
        {
            batch.Add(item);
        }

        if (batch.Count > 0 || now >= _nextExpiry)
        {
            await store.AppendAsync(batch, now.ToUnixTimeMilliseconds(), now >= _nextExpiry, ct).ConfigureAwait(false);
            _nextExpiry = now.AddMinutes(5);
        }
    }

    public Task SetRetentionAsync(int days, CancellationToken ct) =>
        store.SetRetentionAsync(days, clock.GetUtcNow().ToUnixTimeMilliseconds(), ct);

    public DeliveryReportDto Report(int days, string kind, DateOnly? date, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var zone = clock.LocalTimeZone;
        var last = date ?? DateOnly.FromDateTime(clock.GetLocalNow().Date);
        var first = last.AddDays(1 - days);
        var range = Boundaries(first, days, zone);
        var (keep, rows) = store.Read(range[0], range[^1], now.ToUnixTimeMilliseconds(), kind, ct);
        var libraries = configuration.LoadLibraries().Libraries;
        var hidden = libraries.Where(l => l.IsVault).Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = libraries.Where(l => !l.IsVault).ToLookup(l => l.Id, StringComparer.OrdinalIgnoreCase);
        var sessions = new List<DeliverySessionDto>();
        var intervals = new List<DeliveryRow>();
        foreach (var group in rows.Take(DeliveryHistoryStore.Limit).GroupBy(r => r.SessionId))
        {
            ct.ThrowIfCancellationRequested();
            var row = group.First();
            var library = row.LibraryId.ToString("D");
            if (hidden.Contains(library))
            {
                continue;
            }

            intervals.AddRange(group);
            var methods = group.Where(r => r.EndMs > r.StartMs).Reverse().Select(r => r.Method).Distinct().ToArray();
            sessions.Add(new DeliverySessionDto
            {
                ProfileId = row.ProfileId,
                Profile = row.Profile,
                Title = row.Title,
                Device = row.Device,
                Client = row.Client,
                Library = names[library].FirstOrDefault()?.Name,
                Kind = row.Kind,
                MediaType = row.MediaType,
                Connection = row.Connection,
                Outcome = row.Outcome,
                StartedAt = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(row.StartedAt, CultureInfo.InvariantCulture), zone),
                LastSeen = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(row.LastSeen, CultureInfo.InvariantCulture), zone),
                PositionSeconds = row.PositionSeconds,
                DurationSeconds = row.DurationSeconds,
                StartedInRange = group.Any(r => r.IsStart && r.StartMs >= range[0]),
                ViewerSeconds = group.Sum(r => Math.Min(r.EndMs, range[^1]) - Math.Max(r.StartMs, range[0])) / 1000d,
                Methods = methods,
                Method = methods.MaxBy(Cost) ?? "unknown",
            });
        }
        return new DeliveryReportDto
        {
            KeepDays = keep,
            TimeZone = zone.Id,
            AsOf = TimeZoneInfo.ConvertTime(now, zone),
            Truncated = rows.Count > DeliveryHistoryStore.Limit,
            Sessions = sessions,
            Days = Summarize(intervals, first, range),
        };
    }

    private static int Cost(string method) => method switch
    {
        PlayingNowSteps.EncodingPicture => 4,
        PlayingNowSteps.ConvertingAudio => 3,
        PlayingNowSteps.Repackaging => 2,
        PlayingNowSteps.PlayingDirectly => 1,
        _ => 0,
    };

    internal static long[] Boundaries(DateOnly first, int days, TimeZoneInfo zone) =>
        Enumerable.Range(0, days + 1).Select(i =>
        {
            var midnight = first.AddDays(i).ToDateTime(TimeOnly.MinValue);
            while (zone.IsInvalidTime(midnight))
            {
                midnight = midnight.AddMinutes(1);
            }

            var offset = zone.IsAmbiguousTime(midnight) ? zone.GetAmbiguousTimeOffsets(midnight).Max() : zone.GetUtcOffset(midnight);
            return new DateTimeOffset(midnight, offset).ToUnixTimeMilliseconds();
        }).ToArray();

    internal static DeliveryDayDto[] Summarize(List<DeliveryRow> intervals, DateOnly first, long[] range)
    {
        var days = new DeliveryDayDto[range.Length - 1];
        for (var i = 0; i < days.Length; i++)
        {
            var edges = new List<(long Time, int Delta)>();
            long total = 0;
            var starts = 0;
            foreach (var interval in intervals)
            {
                var start = Math.Max(interval.StartMs, range[i]);
                var end = Math.Min(interval.EndMs, range[i + 1]);
                if (start >= end)
                {
                    continue;
                }

                if (interval.IsStart && start == interval.StartMs)
                {
                    starts++;
                }

                total += end - start;
                edges.Add((start, 1));
                edges.Add((end, -1));
            }
            // ValueTuple sorts equal times by delta, so a stop precedes a simultaneous start.
            edges.Sort();
            var peak = 0;
            var active = 0;
            foreach (var edge in edges)
            {
                peak = Math.Max(peak, active += edge.Delta);
            }

            days[i] = new DeliveryDayDto(first.AddDays(i), starts, total / 1000d, peak);
        }
        return days;
    }
}
