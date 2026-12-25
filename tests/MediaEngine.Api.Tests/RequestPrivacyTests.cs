using MediaEngine.Api.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Api.Tests;

public sealed class RequestPrivacyTests
{
    [Fact]
    public async Task SearchTermsStayOutOfPersistedEngineLogs()
    {
        var logs = Directory.CreateTempSubdirectory("library-request-");
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.Host.UseEngineLogging(logs.FullName);
            await using (var app = builder.Build())
            {
                app.Urls.Add("http://127.0.0.1:0");
                app.MapGet("/search", (string q) => q);
                await app.StartAsync();
                app.Logger.LogWarning("Diagnostic control");
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                Assert.Equal("private742 term", await client.GetStringAsync("/search?q=private742%20term"));
                using var missing = await client.GetAsync("/missing?q=private881");
                Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
                await app.StopAsync();
            }

            var text = string.Join("\n", logs.GetFiles().Select(file => File.ReadAllText(file.FullName)));
            Assert.Contains("Diagnostic control", text);
            Assert.DoesNotContain("private742", text);
            Assert.DoesNotContain("private881", text);
        }
        finally
        {
            foreach (var file in logs.GetFiles())
            {
                file.Delete();
            }
            logs.Delete();
        }
    }
}
