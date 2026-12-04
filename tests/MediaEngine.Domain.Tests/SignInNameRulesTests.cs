using MediaEngine.Domain.Authorization;

namespace MediaEngine.Domain.Tests;

public sealed class SignInNameRulesTests
{
    [Fact]
    public void Clean_TrimsAndMakesRunsOfSpacesOne()
    {
        Assert.Equal("Owner Name", SignInNameRules.Clean("  Owner    Name "));
    }

    [Fact]
    public void Normalize_IgnoresCaseAndSpacing_SoTwoLookalikeNamesAreTheSameName()
    {
        Assert.Equal(SignInNameRules.Normalize("Owner Name"), SignInNameRules.Normalize("  owner   NAME "));
        Assert.NotEqual(SignInNameRules.Normalize("Owner Name"), SignInNameRules.Normalize("OwnerName"));
    }

    [Fact]
    public void AnEmailAddress_IsJustAName_AndKeepsItsShape()
    {
        Assert.Equal("mary@example.com", SignInNameRules.Clean("mary@example.com"));
        Assert.True(SignInNameRules.IsValid("mary@example.com"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankName_IsRefusedWithTheRequiredSentence(string? value)
    {
        var refused = Assert.Throws<ArgumentException>(() => SignInNameRules.Clean(value));

        Assert.StartsWith(SignInNameRules.RequiredMessage, refused.Message, StringComparison.Ordinal);
        Assert.False(SignInNameRules.IsValid(value));
    }

    [Fact]
    public void ANameOverTheLimit_OrWithControlCharacters_IsRefused()
    {
        Assert.True(SignInNameRules.IsValid(new string('a', SignInNameRules.MaxLength)));
        Assert.False(SignInNameRules.IsValid(new string('a', SignInNameRules.MaxLength + 1)));
        Assert.False(SignInNameRules.IsValid("two\nlines"));
    }
}
