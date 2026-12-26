using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Tests.WorldQualification;

public sealed class WorldOperatorTests
{
    [Fact]
    public void EveryApprovalIsBoundToOneOperatorFreezeSetupTransportAndWindow()
    {
        var now = DateTimeOffset.UtcNow;
        var approval = new WorldOperator.Approval(Guid.NewGuid(), "operator", "review", "installation",
            "dotnet-choice-2-sse-v1", 288, now.AddHours(4), true, true, true);
        bool Allowed(WorldOperator.Approval value) => WorldOperator.Approved(value, "operator", "review", "installation", now);
        Assert.True(Allowed(approval));
        foreach (var denied in new[]
        {
            approval with { Operator = "other" }, approval with { TransportId = "python" },
            approval with { Run = Guid.Empty }, approval with { Limit = 0 }, approval with { Limit = 289 },
            approval with { FreezeSha256 = "changed" }, approval with { InstallationSha256 = "changed" },
            approval with { Until = now }, approval with { Until = now.AddHours(4).AddSeconds(1) },
            approval with { TransportReviewed = false }, approval with { InstallationChecked = false },
            approval with { ScoredCalls = false }
        })
        {
            Assert.False(Allowed(denied));
        }
    }

    [Fact]
    public void ReservationRemainsSpentAfterChildStartupFailure()
    {
        var dir = Directory.CreateTempSubdirectory("world-reservation-");
        var run = Guid.NewGuid();
        try
        {
            using (WorldOperator.Reserve(dir.FullName, run))
            {
                Assert.ThrowsAny<IOException>(() => WorldOperator.Reserve(dir.FullName, run));
            }
            Assert.ThrowsAny<IOException>(() => WorldOperator.Reserve(dir.FullName, run));
        }
        finally
        {
            File.Delete(Path.Combine(dir.FullName, run.ToString("N") + ".started"));
            dir.Delete();
        }
    }

    [Fact]
    public void ServerConfigurationIsPrivateSingleSlotAndOffline()
    {
        var start = WorldOperator.Server("owned-server", "local model.gguf", 12345, "fixture-secret", "scratch");
        Assert.False(start.UseShellExecute);
        Assert.True(start.CreateNoWindow);
        Assert.Contains("--offline", start.ArgumentList);
        Assert.Contains("--no-webui", start.ArgumentList);
        Assert.Contains("--log-disable", start.ArgumentList);
        Assert.Equal("127.0.0.1", start.ArgumentList[start.ArgumentList.IndexOf("--host") + 1]);
        Assert.Equal("1", start.ArgumentList[start.ArgumentList.IndexOf("-np") + 1]);
        Assert.DoesNotContain("fixture-secret", start.ArgumentList);
        Assert.Equal("fixture-secret", start.Environment["LLAMA_API_KEY"]);
        Assert.DoesNotContain("HF_TOKEN", start.Environment.Keys);
    }

    [Theory]
    [InlineData("ready", true)]
    [InlineData("redirect", false)]
    [InlineData("anonymous", false)]
    [InlineData("other-model", false)]
    [InlineData("wrong-path", false)]
    [InlineData("small", false)]
    [InlineData("busy", false)]
    [InlineData("exited", false)]
    public async Task ReadinessOnlyUsesMetadataAndRequiresExactResidentState(string scenario, bool expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        int sends = 0;
        string path = Path.GetFullPath("test.gguf");
        app.MapGet("/health", () => scenario == "redirect" ? Results.Redirect("/chat") : Results.Ok());
        app.MapGet("/v1/models", (HttpContext ctx) =>
        {
            if (scenario != "anonymous" && ctx.Request.Headers.Authorization != "Bearer fixture")
            {
                return Results.Unauthorized();
            }
            return Results.Json(new { data = new[] { new { id = scenario == "other-model" ? "other" : "Qwen_3_4b-Q6_K" } } });
        });
        app.MapGet("/props", () => Results.Json(new { model_path = scenario == "wrong-path" ? "other.gguf" : path }));
        app.MapGet("/slots", () => Results.Json(new[] { new { n_ctx = scenario == "small" ? 1024 : 8192, is_processing = scenario == "busy" } }));
        app.MapFallback(() =>
        {
            Interlocked.Increment(ref sends);
            return Results.StatusCode((int)HttpStatusCode.BadRequest);
        });
        await app.StartAsync();
        try
        {
            Assert.Equal(expected, await WorldOperator.ReadyAsync(new Uri(app.Urls.Single()).Port,
                "fixture", path, () => scenario != "exited", default));
            Assert.Equal(0, sends);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
