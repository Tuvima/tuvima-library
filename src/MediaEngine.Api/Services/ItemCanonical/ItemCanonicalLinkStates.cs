namespace MediaEngine.Api.Services.ItemCanonical;

/// <summary>How an applied canonical choice is named: the link state it saves and the label the editor shows for it.</summary>
internal static class ItemCanonicalLinkStates
{
    internal static string NormalizeLinkState(string linkState) => linkState.Trim().ToLowerInvariant() switch
    {
        "linked" => "linked",
        "provider_only" => "provider_only",
        _ => "text_only",
    };

    internal static string GetLinkStatusLabel(string linkState) => NormalizeLinkState(linkState) switch
    {
        "linked" => "Linked to Wikidata",
        "provider_only" => "Linked to provider only",
        _ => "Saved without external link",
    };
}
