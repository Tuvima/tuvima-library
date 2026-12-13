namespace MediaEngine.Domain.Services;

/// <summary>The specific pressing supplied by local tags. A release group can contain many pressings.</summary>
public static class MusicReleaseIdentity
{
    public static string? FromTags(IReadOnlyDictionary<string, string> tags) =>
        tags.TryGetValue(BridgeIdKeys.MusicBrainzReleaseId, out var value)
        && Guid.TryParse(value, out var id) && id != Guid.Empty
            ? $"mb-release:{id:D}"
            : null;
}
