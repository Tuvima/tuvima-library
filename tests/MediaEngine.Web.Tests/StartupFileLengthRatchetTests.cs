namespace MediaEngine.Web.Tests;

/// <summary>
/// A ratchet on the Dashboard's start-up file (health pass WP29): <c>Program.cs</c> is a short list of calls into the modules in
/// <c>Startup/</c>. The limit may only go down; a change that needs more lines puts the new wiring in a module.
/// </summary>
public sealed class StartupFileLengthRatchetTests
{
    private const int DashboardProgramLineLimit = 70;

    [Fact]
    public void TheDashboardsStartupFile_StaysUnderTheLineLimit()
    {
        var lines = DashboardStartupSource.Program.Split('\n').Length;

        Assert.True(
            lines <= DashboardProgramLineLimit,
            $"src/MediaEngine.Web/Program.cs has {lines} lines; the limit is {DashboardProgramLineLimit}. Put the wiring in a module under src/MediaEngine.Web/Startup/ and call it from Program.cs.");
    }

    [Theory]
    [InlineData("builder.Services.AddScoped<")]
    [InlineData("builder.Services.AddSingleton<")]
    [InlineData("builder.Services.AddHttpClient(")]
    [InlineData("builder.Services.AddAuthentication(")]
    [InlineData("app.MapGet(")]
    [InlineData("app.MapMethods(")]
    public void TheDashboardsStartupFile_HoldsNoneOfTheWiringThatHasAModule(string inlineWiring)
    {
        Assert.DoesNotContain(inlineWiring, DashboardStartupSource.Program, StringComparison.Ordinal);
    }
}
