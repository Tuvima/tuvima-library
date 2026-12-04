using System.Globalization;
using System.Text;

namespace MediaEngine.Domain.Authorization;

/// <summary>
/// The one rule for a sign-in name: what is accepted, how it is shown and how two names are compared. A sign-in name is a plain
/// name (not an email address) that is unique in the Library, ignoring case and spacing. A name is folded to Unicode form NFKC, so a
/// full-width or composed look-alike is the same name, and refuses invisible characters, so two names that look the same are one name.
/// </summary>
public static class SignInNameRules
{
    /// <summary>The longest sign-in name accepted.</summary>
    public const int MaxLength = 64;

    /// <summary>Shown when no name was given.</summary>
    public const string RequiredMessage = "Enter a sign-in name.";

    /// <summary>Shown when the name is longer than <see cref="MaxLength"/> or has characters that cannot be typed.</summary>
    public const string InvalidMessage = "Use a sign-in name of up to 64 characters.";

    /// <summary>Shown when another sign-in already has the name.</summary>
    public const string TakenMessage = "That sign-in name is already used.";

    /// <summary>The name as it is shown: folded to Unicode form NFKC, trimmed, with runs of spaces made one.</summary>
    /// <exception cref="ArgumentException">The name is empty, too long, or has control or invisible (zero-width, format, private-use) characters.</exception>
    public static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(RequiredMessage, nameof(value));
        }

        string folded;
        try
        {
            folded = value.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // Not valid Unicode text (a lone surrogate, say): it cannot be typed.
            throw new ArgumentException(InvalidMessage, nameof(value));
        }

        var builder = new StringBuilder(folded.Length);
        var lastWasSpace = false;
        foreach (var character in folded.Trim().EnumerateRunes())
        {
            if (Rune.IsControl(character) || IsInvisible(character))
            {
                throw new ArgumentException(InvalidMessage, nameof(value));
            }

            if (Rune.IsWhiteSpace(character))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            lastWasSpace = false;
            builder.Append(character.ToString());
        }

        if (builder.Length > MaxLength)
        {
            throw new ArgumentException(InvalidMessage, nameof(value));
        }

        return builder.ToString();
    }

    // Zero-width spaces and joiners, byte-order marks, bidirectional marks and private-use characters (the Unicode "format" and
    // "private use" categories) draw nothing, so a name holding one would look like another person's name.
    private static bool IsInvisible(Rune character) =>
        Rune.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;

    /// <summary>The form two names are compared in (cleaned, then upper case in the invariant culture). Unique per Library.</summary>
    public static string Normalize(string? value) => Clean(value).ToUpper(CultureInfo.InvariantCulture);

    /// <summary>True when <paramref name="value"/> would be accepted by <see cref="Clean"/>.</summary>
    public static bool IsValid(string? value)
    {
        try
        {
            _ = Clean(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
