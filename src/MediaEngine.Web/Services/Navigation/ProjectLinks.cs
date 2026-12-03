namespace MediaEngine.Web.Services.Navigation;

/// <summary>
/// Public addresses of the project. The documentation lives in the tuvima-docs repository;
/// the address must match the site address in tuvima-docs <c>site/scripts/content-contract.mjs</c>.
/// </summary>
public static class ProjectLinks
{
    /// <summary>The published Library documentation (docs.tuvima.com), opened by the Help menu item.</summary>
    public const string DocsSite = "https://docs.tuvima.com/products/library/";

    /// <summary>The guide behind the Learn more link on the Tuvima ID card in Settings > Security.</summary>
    public const string TuvimaIdGuide = DocsSite + "guides/signing-in-with-tuvima-id/";
}
