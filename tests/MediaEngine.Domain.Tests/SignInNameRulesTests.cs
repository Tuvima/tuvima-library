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
    public void FullWidthAndComposedLookAlikes_AreTheSameNameAsThePlainOne()
    {
        // Full-width "owner", and "Zoe" with a combining diaeresis, both fold to the plain form.
        Assert.Equal(SignInNameRules.Normalize("owner"), SignInNameRules.Normalize("ｏｗｎｅｒ"));
        Assert.Equal(SignInNameRules.Normalize("Zoë"), SignInNameRules.Normalize("Zoë"));
        Assert.Equal("Zoë", SignInNameRules.Clean("Zoë"));
    }

    [Theory]
    [InlineData("ow​ner")]
    [InlineData("owner‍")]
    [InlineData("﻿owner")]
    [InlineData("own‮er")]
    [InlineData("own­er")]
    [InlineData("owner")]
    [InlineData("own\U000E0041er")]
    public void InvisibleCharacters_AreRefused_SoNoNameCanLookLikeAnother(string value)
    {
        var refused = Assert.Throws<ArgumentException>(() => SignInNameRules.Clean(value));

        Assert.StartsWith(SignInNameRules.InvalidMessage, refused.Message, StringComparison.Ordinal);
        Assert.False(SignInNameRules.IsValid(value));
    }

    [Fact]
    public void ANameWithALoneSurrogate_IsRefusedWithTheSameSentence()
    {
        Assert.False(SignInNameRules.IsValid("owner\uD800"));
        var refused = Assert.Throws<ArgumentException>(() => SignInNameRules.Normalize("owner\uD800"));
        Assert.StartsWith(SignInNameRules.InvalidMessage, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANameThatGrowsPastTheLimitWhenFolded_IsRefused()
    {
        // U+FDFA folds to eighteen characters, so four of them are over the limit.
        Assert.False(SignInNameRules.IsValid(string.Concat(Enumerable.Repeat("ﷺ", 4))));
    }

    [Fact]
    public void ANameOverTheLimit_OrWithControlCharacters_IsRefused()
    {
        Assert.True(SignInNameRules.IsValid(new string('a', SignInNameRules.MaxLength)));
        Assert.False(SignInNameRules.IsValid(new string('a', SignInNameRules.MaxLength + 1)));
        Assert.False(SignInNameRules.IsValid("two\nlines"));
    }
}
