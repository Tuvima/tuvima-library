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

    [Theory]
    [InlineData("\u0645\u06cc\u200c\u062e\u0648\u0627\u0647\u0645")] // Persian: ZWNJ between two letters
    [InlineData("\u0915\u094d\u200d\u0937")] // Devanagari: ZWJ after a virama mark, before a letter
    [InlineData("\u0b95\u0bcd\u200c\u0bb7")] // Tamil: ZWNJ between a mark and a letter
    public void AJoinerBetweenLettersOrMarks_IsKept_ForPersianAndIndicNames(string value)
    {
        Assert.True(SignInNameRules.IsValid(value));
        Assert.Equal(value, SignInNameRules.Clean(value));
    }

    [Theory]
    [InlineData("\u200cowner")] // leading
    [InlineData("owner\u200c")] // trailing
    [InlineData("\u200downer")]
    [InlineData("owner\u200d")]
    [InlineData("own \u200cer")] // next to a space
    [InlineData("own\u200c er")]
    [InlineData("own\u200c\u200cer")] // two in a row
    [InlineData("own\u200c\u200der")]
    [InlineData("own\u200c1")] // next to a digit
    [InlineData("1\u200downer")]
    [InlineData("own\u200b\u200cer")] // beside another invisible character
    [InlineData("own\u200c\u200ber")]
    [InlineData("own\u2060er")] // other format characters stay refused between letters
    [InlineData("own\ufeffer")]
    public void AJoinerAnywhereElse_AndEveryOtherInvisibleCharacter_IsStillRefused(string value)
    {
        Assert.False(SignInNameRules.IsValid(value));
        var refused = Assert.Throws<ArgumentException>(() => SignInNameRules.Clean(value));
        Assert.StartsWith(SignInNameRules.InvalidMessage, refused.Message, StringComparison.Ordinal);
    }
}
