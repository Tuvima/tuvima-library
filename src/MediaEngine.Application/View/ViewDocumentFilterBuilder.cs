using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.View;

/// <summary>Turns the Documents page's query values into one filter (moved unchanged from the View connection point).</summary>
internal static class ViewDocumentFilterBuilder
{
    /// <summary>Turns the Documents page's query values into one filter, or null when none were sent.</summary>
    internal static LocalAssetDocumentFilter? BuildDocumentFilter(
        Guid[]? tags, Guid[]? correspondent, Guid[]? documentType, DateOnly? from, DateOnly? to,
        string? filingState, string[]? fields, string? sort = null, bool anyTag = false)
    {
        var fieldFilters = new List<LocalAssetFieldFilter>();
        foreach (var field in fields ?? [])
        {
            var separator = field.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || !Guid.TryParse(field.AsSpan(0, separator), out var fieldId) || separator == field.Length - 1)
            {
                throw new ArgumentException("A field filter must look like <field id>:<value>.");
            }

            fieldFilters.Add(new LocalAssetFieldFilter(fieldId, field[(separator + 1)..]));
        }

        if ((tags is null || tags.Length == 0) && correspondent is not { Length: > 0 } && documentType is not { Length: > 0 } && from is null
            && to is null && string.IsNullOrWhiteSpace(filingState) && fieldFilters.Count == 0 && string.IsNullOrWhiteSpace(sort))
        {
            return null;
        }

        return new LocalAssetDocumentFilter(
            tags is { Length: > 0 } ? tags : null, null, null, from, to,
            string.IsNullOrWhiteSpace(filingState) ? null : filingState, fieldFilters.Count == 0 ? null : fieldFilters,
            string.IsNullOrWhiteSpace(sort) ? null : sort.Trim().ToLowerInvariant(),
            CorrespondentIds: correspondent, DocumentTypeIds: documentType, AnyTag: anyTag);
    }
}
