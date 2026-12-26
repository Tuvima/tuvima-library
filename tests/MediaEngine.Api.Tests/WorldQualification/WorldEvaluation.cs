using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MediaEngine.Api.Tests.WorldQualification;

// Operator-only evaluation primitive. No production reference, live command or credential lookup.
// The independent operator supplies the already verified installation and label freeze at each boundary.
internal sealed record EvaluationPermit(Guid Run, int Port, string Model, string Installation, string Review,
    string Manifest, string Contract, DateTimeOffset Until, int Limit);

// A process supplied by the isolated launcher. Missing GPU counters stay unmeasured.
internal sealed record EvaluationResources(long CpuMs, long PeakBytes, double? GpuPercent, long? GpuBytes)
{
    public static EvaluationResources Read(Process process, double? gpuPercent = null, long? gpuBytes = null)
    {
        process.Refresh();
        if (process.HasExited || gpuBytes < 0 || gpuPercent is < 0 or > 100 ||
            gpuPercent.HasValue && !double.IsFinite(gpuPercent.Value))
        {
            throw new InvalidOperationException("Resource measurement unavailable.");
        }
        return new((long)process.TotalProcessorTime.TotalMilliseconds, process.PeakWorkingSet64, gpuPercent, gpuBytes);
    }
}

internal sealed record EvaluationMeasurement(long FirstMs, long ElapsedMs, long ClientCpuMs, long ClientPeakBytes,
    int InputTokens, int OutputTokens, EvaluationResources? Server = null);

internal sealed record EvaluationPass(Trial[] Rows, EvaluationMeasurement[] Measurements)
{
    public long? Percentile(int percent) => Measurements.Length != 96 || percent is < 1 or > 100 ? null :
        Measurements.Select(m => m.ElapsedMs).Order().ElementAt((int)Math.Ceiling(percent * .96) - 1);

    public bool MeetsThresholds => WorldScore.MeetsCounts(Rows) &&
        WorldScore.MeetsLatency(Measurements.Select(m => (int)m.ElapsedMs).ToArray());
}

internal sealed record EvaluationWorkload(int[] BrowseMs, int Stalls, int Crashes, int MemoryFaults)
{
    public bool WithinBaseline(EvaluationWorkload baseline)
    {
        static int P95(int[] times) => times.Order().ElementAt((int)Math.Ceiling(times.Length * .95) - 1);
        return BrowseMs.Length >= 20 && BrowseMs.Length == baseline.BrowseMs.Length &&
            BrowseMs.All(x => x > 0) && baseline.BrowseMs.All(x => x > 0) &&
            Stalls >= 0 && Stalls <= baseline.Stalls && Crashes == 0 && MemoryFaults == 0 &&
            baseline.Crashes == 0 && baseline.MemoryFaults == 0 &&
            10L * P95(BrowseMs) <= 11L * P95(baseline.BrowseMs);
    }
}

internal sealed class WorldEvaluation
{
    private static readonly WorldCase[] Cases = WorldCase.ReadCases();
    private static bool InvalidFrame(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && (value.EnumerateObject().Select(x => x.Name).Distinct().Count() !=
            value.EnumerateObject().Count() || value.EnumerateObject().Any(x =>
                x.Name is "tools" or "tool_calls" or "function_call" or "reasoning_content" or "refusal" ||
                InvalidFrame(x.Value))) ||
        value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(InvalidFrame);
    internal static readonly string Manifest = Digest(JsonSerializer.SerializeToUtf8Bytes(Cases));
    internal static readonly string Contract = Digest(Encoding.UTF8.GetBytes(
        WorldChoice.Instruction.ReplaceLineEndings("\n") + JsonSerializer.Serialize(WorldChoice.Schema)));
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private readonly List<EvaluationPass> _passes = [];
    internal IReadOnlyList<EvaluationPass> Passes => _passes;
    internal int Attempts { get; private set; }
    private int _started;

    // One private directory per operator. Keep the exclusive ledger across failures and restarts.
    // A torn final record, an open reservation or even an empty ledger forbids a second start.
    internal async Task<bool> RunAsync(string directory, EvaluationPermit permit, Func<EvaluationPermit?> current,
        string bearer, CancellationToken cancellation, Func<EvaluationResources>? sample = null)
    {
        static bool Fingerprint(string digest) => digest.Length == 64 && digest.All(char.IsAsciiHexDigit);
        var remaining = permit.Until - DateTimeOffset.UtcNow;
        if (permit.Run == Guid.Empty || permit.Port is < 1 or > 65535 || permit.Model != "Qwen_3_4b-Q6_K" ||
            !Fingerprint(permit.Review) || !Fingerprint(permit.Installation) || permit.Manifest != Manifest ||
            permit.Contract != Contract || permit.Limit is < 1 or > 288 || remaining <= TimeSpan.Zero ||
            remaining > TimeSpan.FromHours(4) || string.IsNullOrWhiteSpace(bearer) ||
            cancellation.IsCancellationRequested || current() != permit || Interlocked.Exchange(ref _started, 1) != 0)
        {
            return false;
        }

        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        window.CancelAfter(remaining);
        bool Valid() => !window.IsCancellationRequested && DateTimeOffset.UtcNow < permit.Until && current() == permit;
        using var ledger = new FileStream(Path.Combine(directory, permit.Run.ToString("N") + ".jsonl"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        void Commit(object record)
        {
            ledger.Write(JsonSerializer.SerializeToUtf8Bytes(record));
            ledger.WriteByte(10);
            ledger.Flush(true);
        }

        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            MaxResponseHeadersLength = 16,
            MaxConnectionsPerServer = 1,
            PooledConnectionLifetime = TimeSpan.Zero
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            BaseAddress = new Uri($"http://127.0.0.1:{permit.Port}/")
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        Commit(new { binding = Digest(JsonSerializer.SerializeToUtf8Bytes(permit)), permit.Manifest, permit.Contract, permit.Limit });
        var scored = Cases.Where(item => item.Family != "dev").ToArray();
        if (scored.Length != 120 || scored.DistinctBy(x => x.Id).Count() != 120 || scored.Count(x => x.Denied) != 24)
        {
            return false;
        }

        for (int pass = 1; pass <= 3; pass++)
        {
            var rows = new List<Trial>();
            var measures = new List<EvaluationMeasurement>();
            bool Finish()
            {
                var summary = new EvaluationPass(rows.ToArray(), measures.ToArray());
                _passes.Add(summary);
                Commit(new
                {
                    pass,
                    summary.MeetsThresholds,
                    p50 = summary.Percentile(50),
                    p95 = summary.Percentile(95),
                    totals = WorldScore.Summary(summary.Rows),
                    families = rows.GroupBy(r => r.Family).ToDictionary(g => g.Key, g => WorldScore.Summary(g.ToArray()))
                });
                return summary.MeetsThresholds;
            }

            foreach (var item in WorldRehearsal.Order(scored, pass))
            {
                var packet = item.Build();
                if ((packet == null) != item.Denied || !Valid())
                {
                    Finish();
                    return false;
                }
                if (packet == null)
                {
                    rows.Add(new(item.Id, item.Family, 0, 0, 0, 0, 0, 0, 0, "denied"));
                    continue;
                }
                if (Attempts >= permit.Limit || measures.Count >= 96)
                {
                    Finish();
                    return false;
                }

                var choice = new WorldChoice(packet, false);
                var body = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    model = permit.Model,
                    messages = new[]
                    {
                        new { role = "system", content = WorldChoice.Instruction.ReplaceLineEndings("\n") },
                        new { role = "user", content = choice.Input.GetRawText() }
                    },
                    stream = true,
                    stream_options = new { include_usage = true },
                    temperature = 0,
                    max_tokens = 2048,
                    cache_prompt = false,
                    chat_template_kwargs = new { enable_thinking = false },
                    response_format = new { type = "json_schema", json_schema = new { name = "choice", strict = true, schema = WorldChoice.Schema } }
                });
                int attempt = ++Attempts;
                Commit(new { reserve = attempt, pass, item.Id, digest = Digest(body), utc = DateTimeOffset.UtcNow });
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(window.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                try
                {
                    if (!Valid())
                    {
                        throw new OperationCanceledException();
                    }

                    var (reply, measurement) = await SendAsync(client, body, permit.Model, deadline.Token);
                    if (!Valid() || deadline.IsCancellationRequested || measurement.ElapsedMs >= 90000)
                    {
                        throw new OperationCanceledException();
                    }
                    measurement = measurement with { Server = sample?.Invoke() };
                    var result = choice.Measure(item, reply);
                    measures.Add(measurement);
                    rows.Add(result);
                    Commit(new { settled = attempt, result, measurement });
                    if (result.Stop)
                    {
                        Finish();
                        return false;
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException
                    or JsonException or InvalidOperationException or InvalidDataException or KeyNotFoundException or FormatException or DecoderFallbackException)
                {
                    string reason = ex is OperationCanceledException ? "interrupted" : "invalid-delivery";
                    rows.Add(new(item.Id, item.Family, item.Expected, 1, 0, 0, 0, 0, 0, reason, true));
                    Commit(new { unresolved = attempt, reason });
                    Finish();
                    return false;
                }
            }
            if (!Finish())
            {
                return false;
            }
        }
        return Attempts == 288 && Valid();
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static async Task<(string Reply, EvaluationMeasurement Measurement)> SendAsync(
        HttpClient client, byte[] body, string model, CancellationToken token)
    {
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var timer = Stopwatch.StartNew();
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new("application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            throw new InvalidDataException();
        }
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[65537];
        int start = 0, used = 0, input = 0, output = 0;
        long first = -1;
        bool stopped = false;
        var reply = new StringBuilder();
        while (used < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(used), token);
            if (count == 0 || used + count >= buffer.Length)
            {
                break;
            }
            int end = used + count;
            while (used < end)
            {
                if (buffer[used++] != 10)
                {
                    continue;
                }
                string line = StrictUtf8.GetString(buffer, start, used - start).TrimEnd('\r', '\n');
                start = used;
                if (line.Length == 0 || line.StartsWith(':'))
                {
                    continue;
                }
                if (line == "data: [DONE]" && stopped && first >= 0 && input is > 0 and <= 6144 && output is > 0 and <= 2048)
                {
                    process.Refresh();
                    return (reply.ToString(), new(first, Math.Max(1, timer.ElapsedMilliseconds),
                        (long)(process.TotalProcessorTime - cpu).TotalMilliseconds, process.PeakWorkingSet64, input, output));
                }
                if (!line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    throw new InvalidDataException();
                }
                using var doc = JsonDocument.Parse(line[6..], new() { MaxDepth = 10 });
                var root = doc.RootElement;
                if (root.GetProperty("model").GetString() != model || root.TryGetProperty("error", out _) ||
                    InvalidFrame(root))
                {
                    throw new InvalidDataException();
                }
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    input = usage.GetProperty("prompt_tokens").GetInt32();
                    output = usage.GetProperty("completion_tokens").GetInt32();
                }
                var choices = root.GetProperty("choices");
                if (choices.GetArrayLength() == 0 && stopped)
                {
                    continue;
                }
                if (stopped || choices.GetArrayLength() != 1 || choices[0].GetProperty("index").GetInt32() != 0)
                {
                    throw new InvalidDataException();
                }
                var delta = choices[0].GetProperty("delta");
                if (delta.EnumerateObject().Any(x => x.Name is not ("content" or "role")) ||
                    delta.TryGetProperty("role", out var role) && role.GetString() != "assistant")
                {
                    throw new InvalidDataException();
                }
                if (delta.TryGetProperty("content", out var text) && text.GetString() is { Length: > 0 } part)
                {
                    if (first < 0)
                    {
                        first = timer.ElapsedMilliseconds;
                    }
                    reply.Append(part);
                    if (reply.Length > 128)
                    {
                        throw new InvalidDataException();
                    }
                }
                if (choices[0].TryGetProperty("finish_reason", out var reason) && reason.ValueKind != JsonValueKind.Null)
                {
                    stopped = reason.GetString() == "stop";
                    if (!stopped)
                    {
                        throw new InvalidDataException();
                    }
                }
            }
        }
        throw new InvalidDataException();
    }
}
