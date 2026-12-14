namespace MediaEngine.Api.Tests;

/// <summary>
/// A ratchet on the Engine's start-up file (health pass WP29): it stays a short list of steps and module calls, and the rate
/// limits, security wiring, log setup, health checks and request pipeline live in focused modules under
/// <c>DependencyInjection/</c>. The limit may only go down; a change that needs more lines moves the new wiring into a module.
/// </summary>
public sealed class StartupFileLengthRatchetTests
{
    private const int EngineProgramLineLimit = 250;

    [Fact]
    public void TheEnginesStartupFile_StaysUnderTheLineLimit()
    {
        var lines = EngineStartupSources.Program.Split('\n').Length;

        Assert.True(
            lines <= EngineProgramLineLimit,
            $"src/MediaEngine.Api/Program.cs has {lines} lines; the limit is {EngineProgramLineLimit}. Move the wiring into a focused module under src/MediaEngine.Api/DependencyInjection/ and call it from Program.cs.");
    }

    [Theory]
    [InlineData("builder.Services.AddRateLimiter(")]
    [InlineData("builder.Services.AddAuthorization(")]
    [InlineData("builder.Services.AddAuthentication(")]
    [InlineData("builder.Services.AddCors(")]
    [InlineData("builder.Services.AddSwaggerGen(")]
    [InlineData("builder.Host.UseSerilog(")]
    [InlineData("app.UseExceptionHandler(")]
    [InlineData("app.UseRateLimiter(")]
    public void TheEnginesStartupFile_HoldsNoneOfTheWiringThatHasAModule(string inlineWiring)
    {
        Assert.DoesNotContain(inlineWiring, EngineStartupSources.Program, StringComparison.Ordinal);
    }
}
