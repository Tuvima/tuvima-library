namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>Which copy of a film a version is. Order matters: best first.</summary>
public enum VersionKind
{
    Original,
    High,
    Mobile,
}

/// <summary>The connection the player reports.</summary>
public enum ConnectionQuality
{
    Good,
    Weak,
    Cellular,
}

/// <summary>A copy of the film that is ready to stream, with what it holds.</summary>
public sealed record ReadyVersion(
    VersionKind Kind,
    int HeightPx,
    string VideoCodec,
    bool IsHdr,
    IReadOnlyList<string> AudioLanguages);

/// <summary>What the player really reports it can show (Playback path D12, D15), not what its name suggests.</summary>
public sealed record DeviceAbilities(int MaxHeightPx, IReadOnlySet<string> VideoCodecs, bool SupportsHdr);

/// <summary>
/// Picks the ready version to stream (spec section 6d, D17, D18). Sound is chosen separately and never changes with the picture
/// version. For casting, pass the abilities of the screen being cast to. Moving down and up during a film is the caller re-asking
/// with the new connection; nothing here restarts anything.
/// </summary>
public static class VersionChooser
{
    /// <summary>
    /// The version to stream, or null when none qualifies and the existing live ladder (direct play, repackage, convert sound,
    /// encode picture) should be used.
    /// </summary>
    /// <param name="originalQualityChosen">The person chose Original quality: the original always wins (D17 rule 5).</param>
    /// <param name="readyVersions">Every version that is ready, the original included.</param>
    /// <param name="device">What the player reports it can show.</param>
    /// <param name="connection">The connection the player reports.</param>
    /// <param name="dataSaver">Data saver is on: one step lower than the connection alone would give.</param>
    /// <param name="preferredAudioLanguage">The person's audio language; only versions holding it qualify. Blank means any.</param>
    public static ReadyVersion? Choose(
        bool originalQualityChosen,
        IReadOnlyList<ReadyVersion> readyVersions,
        DeviceAbilities device,
        ConnectionQuality connection,
        bool dataSaver,
        string? preferredAudioLanguage = null)
    {
        if (originalQualityChosen)
        {
            return readyVersions.FirstOrDefault(version => version.Kind == VersionKind.Original);
        }

        var candidates = Qualifying(readyVersions, device, preferredAudioLanguage);
        if (candidates.Count == 0)
        {
            return null;
        }

        // A good connection takes the best version the device can show (an original that plays directly wins, so Mobile is not
        // forced on a phone at home). A weak or cellular connection takes the smallest. Data saver then goes one step lower.
        var index = connection == ConnectionQuality.Good ? 0 : candidates.Count - 1;
        if (dataSaver)
        {
            index = Math.Min(index + 1, candidates.Count - 1);
        }
        return candidates[index];
    }

    /// <summary>
    /// Every ready version the device can show that holds the person's audio language, best first (the original, then High, then Mobile).
    /// These are the versions a player may move among during a film (D17, D18).
    /// </summary>
    public static IReadOnlyList<ReadyVersion> Qualifying(
        IReadOnlyList<ReadyVersion> readyVersions,
        DeviceAbilities device,
        string? preferredAudioLanguage = null) =>
        [.. readyVersions
            .Where(version => HoldsLanguage(version, preferredAudioLanguage) && DeviceCanShow(device, version))
            .OrderBy(version => version.Kind)];

    // The device plays it directly: not taller than the device's maximum (D17 rule 4), a codec it handles, HDR only if it shows HDR.
    private static bool DeviceCanShow(DeviceAbilities device, ReadyVersion version)
        => version.HeightPx <= device.MaxHeightPx
           && device.VideoCodecs.Contains(version.VideoCodec, StringComparer.OrdinalIgnoreCase)
           && (!version.IsHdr || device.SupportsHdr);

    private static bool HoldsLanguage(ReadyVersion version, string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return true;
        }
        var wanted = PrimarySubtag(language);
        return version.AudioLanguages.Any(held => string.Equals(PrimarySubtag(held), wanted, StringComparison.OrdinalIgnoreCase));
    }

    // "en-US" and "en" are the same language.
    private static string PrimarySubtag(string language)
    {
        var trimmed = language.Trim();
        var dash = trimmed.IndexOfAny(['-', '_']);
        return dash < 0 ? trimmed : trimmed[..dash];
    }
}
