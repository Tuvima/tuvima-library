using System.Globalization;
using System.Text;
using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Adapters;

namespace MediaEngine.Providers.Workers.WikidataBridge;

internal static class BookEvidence
{
    internal static (string Type, string Number)? TypedIsbn(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(c => !char.IsAsciiDigit(c)
            && !char.IsWhiteSpace(c) && c is not ('-' or 'x' or 'X')))
        {
            return null;
        }

        var compact = string.Concat(value.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        return compact.Length switch
        {
            13 when (compact.StartsWith("978", StringComparison.Ordinal) || compact.StartsWith("979", StringComparison.Ordinal))
                && IdentifierNormalizationService.NormalizeRaw("P212", compact) == compact => (BridgeIdKeys.Isbn13, compact),
            10 when IdentifierNormalizationService.NormalizeRaw("P957", compact) == compact => (BridgeIdKeys.Isbn10, compact),
            _ => null,
        };
    }

    internal static bool RequiresIndependentCheck(BridgeJobContext ctx) =>
        ctx.MediaType == MediaType.Books && ctx.Job.State == nameof(IdentityJobState.RetailMatchedNeedsReview);

    internal static bool ConflictsWithFile(string? title, string? series, string? author,
        IReadOnlyList<MetadataClaim> claims)
    {
        var file = claims.Where(c => c.IsCurrent && c.ProviderId == WellKnownProviders.LocalProcessor).ToArray();
        var fileTitles = file.Where(c => c.ClaimKey == MetadataFieldConstants.Title)
            .Select(c => ReconciliationAdapter.IndividualBookTitle(c.ClaimValue, series))
            .Where(t => !string.IsNullOrWhiteSpace(t) && !ReconciliationAdapter.SameSeriesLabel(t, series)).ToArray();
        var fileAuthors = file.Where(c => c.ClaimKey == MetadataFieldConstants.Author)
            .Select(c => c.ClaimValue).Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
        return (fileTitles.Length > 0 && !fileTitles.Any(t => ExactTitle(t, ReconciliationAdapter.IndividualBookTitle(title, series))))
            || (fileAuthors.Length > 0 && !fileAuthors.Any(a => ExactTitle(author, a)));
    }

    internal static bool CanVerifyAmbiguousBook(BridgeJobContext ctx) =>
        RequiresIndependentCheck(ctx) && !ctx.BookSourceConflict && !ctx.LookupSkipped && !string.IsNullOrWhiteSpace(ctx.TitleHint)
        && !string.IsNullOrWhiteSpace(ctx.AuthorHint)
        && !ReconciliationAdapter.SameSeriesLabel(ctx.TitleHint, ctx.SeriesHint)
        && ctx.BridgeIds.Any(id => id.IdType is BridgeIdKeys.Isbn10 or BridgeIdKeys.Isbn13 or "apple_books_id");

    internal static bool Confirms(string? title, string? series, string? author,
        IEnumerable<string?> titles, IEnumerable<string?> authors)
    {
        var individual = ReconciliationAdapter.IndividualBookTitle(title, series);
        if (ReconciliationAdapter.SameSeriesLabel(individual, series))
        {
            return false;
        }

        return titles.Any(t => ExactTitle(individual, ReconciliationAdapter.IndividualBookTitle(t, series)))
            && authors.Any(a => ExactTitle(author, a));
    }

    // Keep words and their order. Punctuation, accents and spaces between initials vary by edition.
    internal static bool ExactTitle(string? left, string? right)
    {
        static string Normalize(string? value) => string.Concat((value ?? "").Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c)))
            .ToUpperInvariant();
        var expected = Normalize(left);
        return expected.Length != 0 && expected == Normalize(right);
    }
}
