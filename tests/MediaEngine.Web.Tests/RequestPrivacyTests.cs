using MediaEngine.Web.Startup;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Tests;

public sealed class RequestPrivacyTests
{
    [Fact]
    public async Task SearchTermsStayOutOfDashboardLogs()
    {
        var builder = WebApplication.CreateBuilder();
        using var logs = new CapturingLoggerProvider();
        builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Information);
        builder.Logging.ProtectRequestQueries();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapGet("/search", (string q) => q);
        await app.StartAsync();
        app.Logger.LogInformation("Diagnostic control");
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        Assert.Equal("private742 term", await client.GetStringAsync("/search?q=private742%20term"));
        using var missing = await client.GetAsync("/missing?q=private881");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
        await app.StopAsync();

        var text = string.Join("\n", logs.Entries.Select(entry => entry.Message));
        Assert.Contains("Diagnostic control", text);
        Assert.DoesNotContain("private742", text);
        Assert.DoesNotContain("private881", text);
    }
}
