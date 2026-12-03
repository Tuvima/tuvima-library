namespace MediaEngine.Application.Tests;

/// <summary>Pins the names of an applied canonical choice's link state and its label (pinned before the ItemCanonical area moved, health pass WP25).</summary>
public sealed class ItemCanonicalLinkStatesTests
{
    [Theory]
    [InlineData("linked", "linked")]
    [InlineData("  LINKED ", "linked")]
    [InlineData("provider_only", "provider_only")]
    [InlineData("Provider_Only", "provider_only")]
    [InlineData("text_only", "text_only")]
    [InlineData("", "text_only")]
    [InlineData("anything else", "text_only")]
    public void ALinkState_IsTrimmedAndLowerCased_AndAnythingUnknownIsTextOnly(string given, string expected)
    {
        Assert.Equal(expected, ItemCanonical.ItemCanonicalLinkStates.NormalizeLinkState(given));
    }

    [Theory]
    [InlineData("linked", "Linked to Wikidata")]
    [InlineData("provider_only", "Linked to provider only")]
    [InlineData("text_only", "Saved without external link")]
    [InlineData("nonsense", "Saved without external link")]
    public void EachLinkState_HasItsPlainLabel(string state, string label)
    {
        Assert.Equal(label, ItemCanonical.ItemCanonicalLinkStates.GetLinkStatusLabel(state));
    }
}
