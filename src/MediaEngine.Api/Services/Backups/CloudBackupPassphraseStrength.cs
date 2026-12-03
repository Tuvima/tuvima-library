using System.Text;

namespace MediaEngine.Api.Services.Backups;

public enum CloudBackupPassphraseLevel
{
    TooShort,
    Weak,
    Fair,
    Strong,
}

/// <summary>A hint for the passphrase box. <see cref="Hint"/> is plain English for the person; it is advice, not a guarantee.</summary>
public sealed record CloudBackupPassphraseStrength(CloudBackupPassphraseLevel Level, int EstimatedBits, string Hint)
{
    private static readonly string[] CommonPasswords =
    [
        "password", "passphrase", "letmein", "welcome", "qwerty", "qwertyuiop", "iloveyou", "admin", "monkey", "dragon",
        "football", "baseball", "abc123", "123456", "12345678", "123456789", "1234567890", "tuvima", "trustno1", "sunshine",
        "princess", "master", "login", "starwars", "whatever", "freedom", "shadow", "superman",
    ];

    /// <summary>True when the passphrase is long enough to be sealed with at all.</summary>
    public static bool MeetsMinimum(string? passphrase) => passphrase is { } p && p.Length >= CloudBackupSealer.MinPassphraseLength && !string.IsNullOrWhiteSpace(p);

    /// <summary>
    /// A rough guess at how hard the passphrase is to guess offline. It counts length and the kinds of characters used,
    /// ignores repeats and runs, and treats common words as weak. It never sees or sends the passphrase anywhere.
    /// </summary>
    public static CloudBackupPassphraseStrength Estimate(string? passphrase)
    {
        var text = passphrase ?? string.Empty; // never trimmed: the sealer uses the text exactly as typed
        if (text.Length < CloudBackupSealer.MinPassphraseLength)
        {
            return new CloudBackupPassphraseStrength(CloudBackupPassphraseLevel.TooShort, 0,
                $"Use at least {CloudBackupSealer.MinPassphraseLength} characters. A few unrelated words in a row is a good choice.");
        }

        var lowered = text.ToLowerInvariant();
        var stripped = StripDigitsAndSeparators(lowered);
        foreach (var common in CommonPasswords)
        {
            if (lowered == common || stripped == common)
            {
                return new CloudBackupPassphraseStrength(CloudBackupPassphraseLevel.Weak, 10,
                    "That is a very common passphrase. Try a few unrelated words instead.");
            }
        }

        var pool = 0;
        if (text.Any(char.IsAsciiLetterLower))
        {
            pool += 26;
        }
        if (text.Any(char.IsAsciiLetterUpper))
        {
            pool += 26;
        }
        if (text.Any(char.IsAsciiDigit))
        {
            pool += 10;
        }
        if (text.Any(c => c == ' '))
        {
            pool += 1;
        }
        if (text.Any(c => char.IsAscii(c) && !char.IsAsciiLetterOrDigit(c) && c != ' '))
        {
            pool += 32;
        }
        if (text.Any(c => !char.IsAscii(c)))
        {
            pool += 64;
        }

        var effectiveLength = EffectiveLength(text);
        var bits = (int)Math.Floor(effectiveLength * Math.Log2(Math.Max(pool, 2)));

        // Words in a row from a normal vocabulary are far easier to guess than random characters of the same length.
        if (pool <= 27)
        {
            bits = (int)Math.Floor(bits * 0.75);
        }

        if (bits < 45)
        {
            return new CloudBackupPassphraseStrength(CloudBackupPassphraseLevel.Weak, bits,
                "This could be guessed. Make it longer, such as four or five unrelated words.");
        }

        if (bits < 70)
        {
            return new CloudBackupPassphraseStrength(CloudBackupPassphraseLevel.Fair, bits,
                "Decent. A longer passphrase is safer, because a forgotten one cannot be recovered by anyone.");
        }

        return new CloudBackupPassphraseStrength(CloudBackupPassphraseLevel.Strong, bits,
            "Strong. Keep it somewhere safe: no one can recover it for you.");
    }

    /// <summary>Length after dropping repeated characters and simple runs (aaaa, 1234, abcd).</summary>
    private static double EffectiveLength(string text)
    {
        double length = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (i == 0)
            {
                length += 1;
                continue;
            }

            var step = text[i] - text[i - 1];
            if (step == 0)
            {
                length += 0.1;
            }
            else if (step is 1 or -1)
            {
                length += 0.4;
            }
            else if (text[..i].Contains(text[i]))
            {
                length += 0.7;
            }
            else
            {
                length += 1;
            }
        }

        return length;
    }

    private static string StripDigitsAndSeparators(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetter(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
