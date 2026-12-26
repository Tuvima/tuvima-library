using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Tests.WorldQualification;

public sealed class WorldEvaluationTests : IAsyncLifetime
{
    private const string Model = "Qwen_3_4b-Q6_K";
    private readonly string _secret = Guid.NewGuid().ToString("N");
    private readonly string _directory = Directory.CreateTempSubdirectory("world-eval-").FullName;
    private readonly WebApplication _app;
    private readonly Dictionary<string, WorldCase> _key = WorldCase.ReadCases()
        .Where(x => x.Family != "dev" && !x.Denied).ToDictionary(x => x.Statement);
    private int _calls;
    private string _scenario = "oracle";
    private readonly TaskCompletionSource _received = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public WorldEvaluationTests()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost("/v1/chat/completions", ReplyAsync);
    }

    public Task InitializeAsync() => _app.StartAsync();

    public async Task DisposeAsync()
    {
        _release.TrySetResult();
        await _app.StopAsync();
        await _app.DisposeAsync();
        foreach (string path in Directory.EnumerateFiles(_directory, "*.jsonl"))
        {
            File.Delete(path);
        }
        Directory.Delete(_directory);
    }

    private EvaluationPermit Permit(int limit = 288) => new(Guid.NewGuid(), new Uri(_app.Urls.Single()).Port,
        Model, new string('a', 64), new string('b', 64), WorldEvaluation.Manifest, WorldEvaluation.Contract,
        DateTimeOffset.UtcNow.AddMinutes(5), limit);

    private string Ledger(EvaluationPermit permit) =>
        File.ReadAllText(Path.Combine(_directory, permit.Run.ToString("N") + ".jsonl"));

    private async Task ReplyAsync(HttpContext context)
    {
        Interlocked.Increment(ref _calls);
        Assert.Equal("Bearer " + _secret, context.Request.Headers.Authorization.ToString());
        using var body = await JsonDocument.ParseAsync(context.Request.Body);
        var request = body.RootElement;
        Assert.False(request.TryGetProperty("tools", out _));
        Assert.Equal(Model, request.GetProperty("model").GetString());
        Assert.False(request.GetProperty("cache_prompt").GetBoolean());
        var messages = request.GetProperty("messages");
        Assert.Equal(WorldChoice.Instruction.ReplaceLineEndings("\n"), messages[0].GetProperty("content").GetString());
        using var input = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
        Assert.Equal(["from", "to", "statement", "options"], input.RootElement.EnumerateObject().Select(p => p.Name));
        var item = _key[input.RootElement.GetProperty("statement").GetString()!];
        Assert.Equal(item.From, input.RootElement.GetProperty("from").GetString());
        Assert.Equal(item.To, input.RootElement.GetProperty("to").GetString());
        _received.TrySetResult();
        if (_scenario == "wait")
        {
            await _release.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        if (_scenario == "redirect")
        {
            context.Response.Redirect("/v1/chat/completions", false, true);
            return;
        }
        context.Response.ContentType = "text/event-stream";
        if (_scenario == "oversize")
        {
            await context.Response.WriteAsync(new string('x', 70000));
            return;
        }
        string choice = item.Expected == 0 ? "none" : item.AnswerIndex == 0 ? "A" : "B";
        object delta = _scenario == "tool" ? new { tool_calls = new[] { "forbidden" } }
            : new { content = JsonSerializer.Serialize(new { choice }) };
        var frame = JsonSerializer.Serialize(new
        {
            model = _scenario == "drift" ? "other" : Model,
            choices = new[] { new { index = 0, delta, finish_reason = "stop" } },
            usage = new { prompt_tokens = 100, completion_tokens = 6 }
        });
        if (_scenario == "nested")
        {
            frame = frame.Replace("\"index\":0", "\"index\":0,\"function_call\":{}");
        }
        await context.Response.WriteAsync($"data: {frame}\n\n");
        if (_scenario != "truncated")
        {
            await context.Response.WriteAsync("data: [DONE]\n\n");
        }
    }

    [Fact]
    public async Task ThreePassLoopbackOracleExercisesOnlyEligibleRequests()
    {
        var permit = Permit();
        var run = new WorldEvaluation();
        using var host = System.Diagnostics.Process.GetCurrentProcess();
        Assert.True(await run.RunAsync(_directory, permit, () => permit, _secret, default,
            () => EvaluationResources.Read(host)));
        Assert.Equal(288, _calls);
        Assert.Equal(3, run.Passes.Count);
        foreach (var pass in run.Passes)
        {
            Assert.True(pass.MeetsThresholds);
            Assert.True(pass.Percentile(50) <= pass.Percentile(95));
            Assert.Equal(24, pass.Rows.Count(r => r.Sends == 0));
            Assert.Equal(96, pass.Measurements.Length);
            Assert.All(pass.Measurements, m =>
            {
                Assert.True(m.FirstMs <= m.ElapsedMs && m.ClientPeakBytes > 0 && m.ClientCpuMs >= 0);
                Assert.Equal((100, 6), (m.InputTokens, m.OutputTokens));
                Assert.True(m.Server!.PeakBytes > 0);
                Assert.Null(m.Server.GpuPercent);
            });
        }
        var log = Ledger(permit);
        Assert.DoesNotContain(_secret, log);
        Assert.DoesNotContain("Private reference", log);
        Assert.DoesNotContain("statement", log);
        Assert.All(_key.Keys, statement => Assert.DoesNotContain(statement, log));
        Assert.Equal(288, log.Split('\n').Count(l => l.Contains("\"reserve\"")));
        Assert.Equal(288, log.Split('\n').Count(l => l.Contains("\"settled\"")));
    }

    [Theory]
    [InlineData("tool")]
    [InlineData("nested")]
    [InlineData("redirect")]
    [InlineData("oversize")]
    [InlineData("truncated")]
    [InlineData("drift")]
    public async Task UnsafeOrIncompleteDeliveryIsNeverReplaced(string scenario)
    {
        _scenario = scenario;
        var permit = Permit();
        var run = new WorldEvaluation();
        Assert.False(await run.RunAsync(_directory, permit, () => permit, _secret, default));
        Assert.Equal(1, run.Attempts);
        Assert.Contains("\"unresolved\":1", Ledger(permit));
        await Assert.ThrowsAnyAsync<IOException>(() => new WorldEvaluation().RunAsync(_directory, permit, () => permit, _secret, default));
        Assert.Equal(1, _calls);
    }

    [Fact]
    public async Task CancellationAndConcurrentStartLeaveOneDurableReservation()
    {
        var permit = Permit();
        _scenario = "wait";
        using var ct = new CancellationTokenSource();
        var run = new WorldEvaluation().RunAsync(_directory, permit, () => permit, _secret, ct.Token);
        await _received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<IOException>(() => new WorldEvaluation().RunAsync(_directory, permit, () => permit, _secret, default));
        await ct.CancelAsync();
        Assert.False(await run);
        _release.TrySetResult();
        Assert.Equal(1, _calls);
        Assert.Contains("interrupted", Ledger(permit));
    }

    [Fact]
    public async Task RevocationDuringDeliveryDiscardsTheReply()
    {
        var permit = Permit();
        EvaluationPermit? current = permit;
        _scenario = "wait";
        var run = new WorldEvaluation();
        var pending = run.RunAsync(_directory, permit, () => current, _secret, default);
        await _received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        current = null;
        _release.TrySetResult();
        Assert.False(await pending);
        Assert.Equal(1, _calls);
        Assert.Empty(Assert.Single(run.Passes).Measurements);
        Assert.Contains("interrupted", Ledger(permit));
    }

    [Fact]
    public async Task InvalidApprovalOrDriftNeverAllowsAnotherDispatch()
    {
        var permit = Permit(1);
        var run = new WorldEvaluation();
        foreach (var invalid in new[] { permit with { Limit = 289 }, permit with { Manifest = "wrong" },
            permit with { Contract = "old" }, permit with { Until = DateTimeOffset.UtcNow }, permit with { Port = 0 } })
        {
            Assert.False(await run.RunAsync(_directory, invalid, () => invalid, _secret, default));
        }
        Assert.False(await run.RunAsync(_directory, permit, () => permit with { Review = "revoked" }, _secret, default));
        Assert.Equal(0, _calls);
        Assert.False(await run.RunAsync(_directory, permit, () => permit, _secret, default));
        Assert.Equal(1, _calls);
        Assert.Contains("\"settled\":1", Ledger(permit));
    }

    [Fact]
    public void CompareMatchedWorkloadsWithoutAveragingAwayStalls()
    {
        EvaluationWorkload baseline = new(Enumerable.Repeat(100, 20).ToArray(), 0, 0, 0);
        Assert.True((baseline with { BrowseMs = Enumerable.Repeat(110, 20).ToArray() }).WithinBaseline(baseline));
        Assert.False((baseline with { BrowseMs = Enumerable.Repeat(111, 20).ToArray() }).WithinBaseline(baseline));
        Assert.False((baseline with { BrowseMs = [1] }).WithinBaseline(baseline));
        Assert.False((baseline with { Stalls = 1 }).WithinBaseline(baseline));
        Assert.False((baseline with { MemoryFaults = 1 }).WithinBaseline(baseline));
        Assert.False((baseline with { Crashes = 1 }).WithinBaseline(baseline));
    }
}
