using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;

namespace MediaEngine.Ingestion.Services;

/// <summary>One matching identifier suggests a review, never automatic deletion or edition merging.</summary>
public static class MusicCopyEvidence
{
    public static string? Key(MusicTagFileDto file)
    {
        foreach (var key in new[] { BridgeIdKeys.MusicBrainzRecordingId, BridgeIdKeys.Isrc })
        {
            var field = file.Fields.FirstOrDefault(f => f.Key == key);
            if (field is null)
            {
                continue;
            }
            if (field.State is "conflict" or "excluded"
                || (!string.IsNullOrWhiteSpace(field.Current) && !string.IsNullOrWhiteSpace(field.Proposed)
                    && !field.Current.Equals(field.Proposed, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            var value = field.Current ?? field.Proposed;
            if (key == BridgeIdKeys.MusicBrainzRecordingId)
            {
                return Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? $"recording/{id:D}" : null;
            }

            var code = value?.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
            return code is { Length: 12 } && code.Take(2).All(char.IsAsciiLetter)
                && code.Skip(2).Take(3).All(char.IsAsciiLetterOrDigit) && code.Skip(5).All(char.IsAsciiDigit)
                ? $"isrc/{code}" : null;
        }
        return null;
    }
}
