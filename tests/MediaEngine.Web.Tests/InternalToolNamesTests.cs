using MediaEngine.Web.Components.Pages;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Stored-names audit (health pass WP16): Settings finds its three internal tool tabs by the full text name of their
/// component and quietly shows "not included in this build" when a name stops matching, so each name is pinned.
/// </summary>
public sealed class InternalToolNamesTests
{
    [Theory]
    [InlineData("MediaEngine.Web.Components.Settings.DevHarnessTab")]
    [InlineData("MediaEngine.Web.Components.Settings.ProviderTesterToolTab")]
    [InlineData("MediaEngine.Web.Components.Settings.EnrichmentTesterToolTab")]
    public void EachInternalToolTabSettingsFindsByName_ExistsUnderThatName(string typeName)
    {
        Assert.NotNull(typeof(Settings).Assembly.GetType(typeName, throwOnError: false));
    }

    [Fact]
    public void SettingsStillFindsItsInternalToolsByTheseThreeNames()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "MediaEngine.Web", "Components", "Pages", "Settings.razor"));
        foreach (var name in new[] { "DevHarnessTab", "ProviderTesterToolTab", "EnrichmentTesterToolTab" })
        {
            Assert.Contains($"\"MediaEngine.Web.Components.Settings.{name}\"", source, StringComparison.Ordinal);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
