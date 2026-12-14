using System.IO;

namespace MediaEngine.Web.Tests;

public sealed class MetadataSettingsCompositionTests
{
    [Fact]
    public void Connections_OnlyExposeAccounts()
    {
        var page = Read("src/MediaEngine.Web/Components/Settings/MetadataSettingsPage.razor");
        var nav = Read("src/MediaEngine.Web/Models/ViewDTOs/SettingsNav.cs");

        Assert.DoesNotContain("IngestionFlowEditor", page, StringComparison.Ordinal);
        Assert.DoesNotContain("ProvidersPage()", page, StringComparison.Ordinal);
        Assert.DoesNotContain("ProviderDetailPage()", page, StringComparison.Ordinal);
        Assert.DoesNotContain("\"providers\", \"Providers\"", nav, StringComparison.Ordinal);
        Assert.Contains("new(SettingsSection.Connections, \"server\", \"connections\"", nav, StringComparison.Ordinal);
        Assert.DoesNotContain("\"enrichment\", \"Enrichment\"", nav, StringComparison.Ordinal);
        Assert.DoesNotContain("\"canonical\", \"Canonical & Universes\"", nav, StringComparison.Ordinal);
    }

    [Fact]
    public void MetadataSourcesAreExcludedFromPluginControls()
    {
        var tab = Read("src/MediaEngine.Web/Components/Settings/PluginSettingsTab.razor");
        Assert.Contains("Where(plugin => !IsProvider(plugin))", tab, StringComparison.Ordinal);
        Assert.DoesNotContain("/settings/matching", tab, StringComparison.Ordinal);
        var page = Read("src/MediaEngine.Web/Components/Settings/MetadataSettingsPage.razor");
        Assert.Contains("ProviderOnboardingDialog", page);
        Assert.DoesNotContain("GetPipelinesAsync", page);
        Assert.DoesNotContain("SaveProviderConfigAsync", page);
    }

    [Fact]
    public void ProviderConfiguration_ProtectsSecretsAndRequiredProviders()
    {
        var page = Read("src/MediaEngine.Web/Components/Settings/Plugins/PluginSetupPage.razor") + Read("src/MediaEngine.Web/Resources/SharedStrings.resx");
        var dialog = Read("src/MediaEngine.Web/Components/Shared/Providers/ProviderOnboardingDialog.razor");
        var form = Read("src/MediaEngine.Web/Components/Shared/Providers/ProviderCredentialForm.razor");

        Assert.Contains("Replace key", page, StringComparison.Ordinal);
        Assert.Contains("Remove key", page, StringComparison.Ordinal);
        Assert.DoesNotContain("CredentialReplacements", page, StringComparison.Ordinal);
        Assert.Contains("The stored value is encrypted and is never returned", form, StringComparison.Ordinal);
        Assert.Contains("field.InputType, \"password\"", form, StringComparison.Ordinal);
        Assert.Contains("AppInputType.Password", form, StringComparison.Ordinal);
        Assert.Contains("AppDialogShell", dialog, StringComparison.Ordinal);
        Assert.Contains("TestProviderAsync", page, StringComparison.Ordinal);
        Assert.Contains("TestProviderCredentialsAsync", dialog, StringComparison.Ordinal);
        Assert.Contains("SaveProviderCredentialsAsync", dialog, StringComparison.Ordinal);
        Assert.Contains("TestProviderAsync", page, StringComparison.Ordinal);
        Assert.DoesNotContain("UpdateHydrationSettingsAsync", page, StringComparison.Ordinal);
    }

    [Fact]
    public void RemovedMetadataWorkspaceComponents_RemainRetired()
    {
        Assert.False(File.Exists(PathFor("src/MediaEngine.Web/Components/Settings/ProviderPriorityTab.razor")));
        Assert.False(File.Exists(PathFor("src/MediaEngine.Web/Components/Settings/ProviderPrioritySurface.razor")));
        Assert.False(File.Exists(PathFor("src/MediaEngine.Web/Components/Settings/ProviderHealthSurface.razor")));
    }

    private static string Read(string relativePath) => LocalizedSource.ReadAllText(PathFor(relativePath));

    private static string PathFor(string relativePath) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", relativePath));
}
