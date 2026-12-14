using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>How a chosen version reaches the player.</summary>
public enum FilmVersionDelivery
{
    /// <summary>The player reads the version's own mp4 as it is (no packaging, no conversion).</summary>
    DirectFile,

    /// <summary>The version(s) are cut into one stream list that lets the player move between pictures (D18).</summary>
    Stream,
}

/// <summary>
/// What a film's start is made from when a ready version serves the device instead of a live conversion (spec 6d, D17, D18).
/// </summary>
/// <param name="Chosen">The version the player starts on (never the original: when the original is the right choice the existing ladder answers).</param>
/// <param name="Name">"Mobile" or "High", for the Playing now list and the reason text.</param>
/// <param name="Delivery">A single mp4 the player reads as it is, or one stream across the versions.</param>
/// <param name="Streams">The pictures (the chosen one first) and the one sound track.</param>
/// <param name="Reason">The plain reason, without the trailing summary.</param>
public sealed record FilmVersionPlan(VersionKind Chosen, string Name, FilmVersionDelivery Delivery, HlsVersionStreams Streams, string Reason)
{
    /// <summary>The stored label of the chosen version ("mobile" or "high"), for the file's address.</summary>
    public string ChosenLabel => Chosen == VersionKind.High ? MediaVersionLabels.High : MediaVersionLabels.Mobile;
}

/// <summary>Everything the choice needs from one manifest request; the caller has already decided how the original itself would play.</summary>
/// <param name="AssetId">The film's file.</param>
/// <param name="ProfileId">Whose player this is, for their audio language and the Playing now name; null when nobody is signed in.</param>
/// <param name="Profile">What this player plays (measured or fixed), with its maximum height already lowered by the device's Maximum resolution.</param>
/// <param name="Probe">The original's stored facts; null when ingestion has not inspected it, which means no version is used.</param>
/// <param name="OriginalPath">Where the original lives.</param>
/// <param name="Choices">The person's Video quality and Data saver choices and the device's Surround sound choice.</param>
/// <param name="Connection">What the player reports about its connection.</param>
/// <param name="Device">What the player reported about itself (surround channels, HDR, failures learned); null for a player that never reported.</param>
/// <param name="OriginalPlaysWithoutPictureEncode">True when the existing ladder plays the original as it is or by copying (so it is worth choosing); false when it would encode the picture, tone-map it or cap it for the connection.</param>
/// <param name="MaxHeight">The tallest picture the connection allows (remote quality caps), or null.</param>
/// <param name="MaxBitrateKbps">The most video bitrate the connection can carry, or null.</param>
/// <param name="PreferStream">True when the profile asked for prepared streams even for files that play as they are (Convert only when needed is off).</param>
/// <param name="Record">True when this is a player's own start (not a read that only describes the film): the version is noted as streamed and named in Playing now.</param>
public sealed record FilmVersionRequest(
    Guid AssetId,
    Guid? ProfileId,
    PlaybackProfileDto Profile,
    MediaProbeResult? Probe,
    string OriginalPath,
    PlaybackChoices Choices,
    PlaybackConnectionContextDto Connection,
    ClientCapabilitiesDto? Device,
    bool OriginalPlaysWithoutPictureEncode,
    int? MaxHeight,
    int? MaxBitrateKbps,
    bool PreferStream,
    bool Record);

/// <summary>
/// Tells whether the original's keyframes fall on the same two-second beat as the versions' (spec D18), so the original can be one step of the
/// stream list. When it cannot be told, the original is not a step: it is chosen only at the start (by the existing path) and High and Mobile still
/// switch with each other.
/// </summary>
public interface IOriginalKeyframeAlignment
{
    Task<bool> IsAlignedAsync(Guid assetId, string path, MediaProbeResult probe, CancellationToken ct);
}

/// <summary>Used until the Engine records the keyframes of originals: nothing is known, so the original is treated as not lining up.</summary>
public sealed class UnknownOriginalKeyframeAlignment : IOriginalKeyframeAlignment
{
    public Task<bool> IsAlignedAsync(Guid assetId, string path, MediaProbeResult probe, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>The pure rules behind <see cref="FilmVersionPlayback"/>, kept apart so they can be tested as tables.</summary>
public static class FilmVersionRules
{
    /// <summary>Surround needs at least this many channels reported by the device.</summary>
    public const int SurroundChannels = 6;

    public static string NameOf(VersionKind kind) => kind switch
    {
        VersionKind.High => "High",
        VersionKind.Mobile => "Mobile",
        _ => "Original",
    };

    /// <summary>
    /// The connection the player reports, as the chooser understands it. A measured speed that carries the original with a fifth to spare is good
    /// anywhere; a slower one is weak at home and cellular away from it. With no measurement, home is good and away is cellular.
    /// </summary>
    public static ConnectionQuality ConnectionFor(PlaybackConnectionContextDto connection, int? originalBitrateKbps)
    {
        var home = connection.ConnectionPath == PlaybackConnectionPaths.Local;
        if (connection.EstimatedBandwidthMbps is > 0 and var megabits)
        {
            return originalBitrateKbps is not > 0 || megabits * 800d >= originalBitrateKbps.Value
                ? ConnectionQuality.Good
                : home ? ConnectionQuality.Weak : ConnectionQuality.Cellular;
        }

        return home ? ConnectionQuality.Good : ConnectionQuality.Cellular;
    }

    /// <summary>What the player really reports it can show: its maximum height (already lowered by the device's cap), codecs and HDR.</summary>
    public static DeviceAbilities AbilitiesOf(PlaybackProfileDto profile, ClientCapabilitiesDto? device, PlaybackChoices choices) => new(
        profile.MaxHeight is > 0 ? profile.MaxHeight.Value : int.MaxValue,
        profile.SupportedVideoCodecs.Select(PlaybackStreamFacts.NormalizeCodecName).Where(codec => codec.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase),
        choices.AllowHdr && device?.SupportsHdr == true);

    /// <summary>The picture height a version's summary names ("480p H.264" is 480), or the height its label is made at.</summary>
    public static int HeightOf(MediaVersionRow row)
    {
        var summary = row.PictureSummary?.TrimStart() ?? string.Empty;
        var digits = new string(summary.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var height) && height > 0
            ? height
            : row.Label == MediaVersionLabels.High ? 1080 : 480;
    }

    /// <summary>The stream's bitrate in kilobits a second, from the file's size and the film's length, or <paramref name="fallbackKbps"/> when either is unknown.</summary>
    public static int BitrateOf(long sizeBytes, double durationSeconds, int fallbackKbps) =>
        sizeBytes > 0 && durationSeconds > 0
            ? (int)Math.Clamp(sizeBytes * 8d / durationSeconds / 1000d, 100, 100_000)
            : fallbackKbps;

    /// <summary>The bitrate a version is made at (config/transcoding.json: Mobile 700k, High 5400k), used while the file's size is not known.</summary>
    public static int DefaultBitrateOf(string label) => label == MediaVersionLabels.High ? 5400 : 700;

    /// <summary>The audio codecs a stream carries as they are: what the player accepts among those transport streams can hold.</summary>
    public static IReadOnlyList<string> CopyAudioFor(PlaybackProfileDto profile) => profile.SupportedAudioCodecs
        .Select(PlaybackStreamFacts.NormalizeCodecName)
        .Where(codec => codec is "aac" or "mp3" or "ac3" or "eac3")
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>
    /// True when the device may be given the original's surround sound: it reported six or more channels, its Surround sound setting is not
    /// "Stereo only", and the track has more than two channels (D18).
    /// </summary>
    public static bool SurroundAllowed(ClientCapabilitiesDto? device, PlaybackChoices choices, int? sourceChannels) =>
        !choices.StereoOnly && device?.MaxAudioChannels is >= SurroundChannels && sourceChannels is > 2;

    /// <summary>True when a single mp4 of a version can be read as it is: the player lists mp4 and, if it lists sound formats, AAC.</summary>
    public static bool PlaysMp4AsItIs(PlaybackProfileDto profile) =>
        profile.SupportedContainers.Contains("mp4", StringComparer.OrdinalIgnoreCase)
        && (profile.SupportedAudioCodecs.Count == 0
            || profile.SupportedAudioCodecs.Select(PlaybackStreamFacts.NormalizeCodecName).Contains("aac", StringComparer.OrdinalIgnoreCase));
}

/// <summary>
/// The step in front of any live conversion for a film (mobile-versions-of-films WP11, spec 6d, D17, D18): takes the film's ready versions and
/// the original, asks <see cref="VersionChooser"/> which one the device and connection want, and when a ready version is the answer, says how to
/// serve it, as the version's own file or as one stream across the versions with one sound track. Nothing here converts anything. A film with no
/// ready version, an Original quality choice, an old device with no codecs, or nothing that qualifies gets no plan, so the existing ladder runs.
/// </summary>
public sealed class FilmVersionPlayback(
    MediaVersionRepository versions,
    IUserPlaybackSettingsService playbackSettings,
    IOriginalKeyframeAlignment keyframes,
    PlaybackActivityRegistry activity,
    TimeProvider clock,
    ILogger<FilmVersionPlayback> logger)
{
    private const string StereoName = "Stereo";

    /// <summary>A player reads a version's file in many requests; "last used" is written at most this often per version.</summary>
    internal static readonly TimeSpan MarkUsedEvery = TimeSpan.FromMinutes(5);

    // When each version was last marked used (in memory only: after a restart the first read marks it again).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid AssetId, string Label), DateTimeOffset> _lastMarkedUsed = new();

    /// <summary>The plan for this start, or null when the existing ladder should answer.</summary>
    public async Task<FilmVersionPlan?> PlanAsync(FilmVersionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rows = await versions.ListByAssetAsync(request.AssetId, ct).ConfigureAwait(false);
        var ready = rows
            .Where(row => row.State == MediaVersionStates.Ready && !string.IsNullOrWhiteSpace(row.Path) && File.Exists(row.Path))
            .ToList();
        if (ready.Count == 0 || request.Probe is not { } probe)
        {
            // A film with no ready version behaves exactly as it always did.
            return null;
        }

        var quality = PlaybackChoiceRules.EffectiveQuality(request.Choices, request.Connection);
        var originalQualityChosen = PlaybackChoiceRules.NormalizeQuality(quality) == PlaybackPreferenceValues.High;
        var dataSaver = PlaybackChoiceRules.NormalizeQuality(quality) == PlaybackPreferenceValues.DataSaver;
        var device = FilmVersionRules.AbilitiesOf(request.Profile, request.Device, request.Choices);
        if (originalQualityChosen || device.VideoCodecs.Count == 0)
        {
            // Original quality always wins; a player that has not told us its codecs gets the existing ladder.
            await NoteAsync(request, VersionKind.Original, [], ct).ConfigureAwait(false);
            return null;
        }

        var duration = probe.Duration.TotalSeconds;
        var preferred = await PreferredLanguageAsync(request.ProfileId, ct).ConfigureAwait(false);
        // A track that does not name its language is taken to hold the person's, since a copy keeps exactly one track.
        string Spoken(string? language) => EncodeTrackSelector.LanguageKey(language) ?? preferred ?? string.Empty;
        var originalVersion = request.OriginalPlaysWithoutPictureEncode
            ? new ReadyVersion(
                VersionKind.Original, probe.Height ?? 0, PlaybackStreamFacts.NormalizeCodecName(probe.VideoCodec), PlaybackChoiceRules.IsHdr(probe),
                [.. probe.AudioStreams.Select(stream => Spoken(stream.Language))])
            : null;
        var originalBitrate = FilmVersionRules.BitrateOf(probe.FileSizeBytes, duration, 8000);

        var pictures = new List<(ReadyVersion Ready, MediaVersionRow? Row)>();
        foreach (var row in ready)
        {
            var kind = row.Label == MediaVersionLabels.High ? VersionKind.High : VersionKind.Mobile;
            var height = FilmVersionRules.HeightOf(row);
            var bitrate = FilmVersionRules.BitrateOf(row.SizeBytes, duration, FilmVersionRules.DefaultBitrateOf(row.Label));
            if ((request.MaxHeight is { } tallest && height > tallest) || (request.MaxBitrateKbps is { } fastest && bitrate > fastest))
            {
                continue;
            }

            pictures.Add((new ReadyVersion(kind, height, "h264", false, [Spoken(row.AudioLanguage)]), row));
        }

        var readyVersions = pictures.Select(picture => picture.Ready).ToList();
        if (originalVersion is not null)
        {
            readyVersions.Add(originalVersion);
        }

        if (preferred is not null && !readyVersions.Any(version => version.AudioLanguages.Any(held => string.Equals(held, preferred, StringComparison.OrdinalIgnoreCase))))
        {
            // Nothing holds the person's language (a film that was never dubbed for them): any version will do rather than none.
            preferred = null;
        }

        var connection = FilmVersionRules.ConnectionFor(request.Connection, originalBitrate);
        var chosen = VersionChooser.Choose(false, readyVersions, device, connection, dataSaver, preferred);
        if (chosen is null)
        {
            await NoteAsync(request, VersionKind.Original, [], ct).ConfigureAwait(false);
            return null;
        }

        if (chosen.Kind == VersionKind.Original)
        {
            // The original plays as it is (or by copying) on this connection: the existing ladder serves it, as D17 rule 1 asks.
            await NoteAsync(request, VersionKind.Original, [], ct).ConfigureAwait(false);
            return null;
        }

        var learned = request.Device is null ? null : LearnedPlaybackLimits.MinimumRung(request.Device.LearnedLimits, ".mp4", new MediaProbeResult { VideoCodec = "h264" });
        if (learned == PlaybackRungs.EncodePicture)
        {
            // This player already failed on a copied H.264 stream of this kind: nothing a version can offer will do better.
            await NoteAsync(request, VersionKind.Original, [], ct).ConfigureAwait(false);
            return null;
        }

        // The versions a player may move among: every one the device can show, best first, plus the original when it can be one step of the list.
        var steps = new List<HlsVersionPicture>();
        var qualifying = VersionChooser.Qualifying(readyVersions, device, preferred);
        var originalStep = qualifying.Any(version => version.Kind == VersionKind.Original)
            && await OriginalCanBeAStepAsync(request, probe, ct).ConfigureAwait(false);
        foreach (var version in qualifying)
        {
            if (version.Kind == VersionKind.Original)
            {
                if (originalStep)
                {
                    steps.Add(new HlsVersionPicture("Original", null, request.OriginalPath, version.HeightPx, originalBitrate, probe.FileSizeBytes));
                }

                continue;
            }

            var row = pictures.First(picture => picture.Ready.Kind == version.Kind).Row!;
            steps.Add(new HlsVersionPicture(
                FilmVersionRules.NameOf(version.Kind), row.Label, row.Path!, version.HeightPx,
                FilmVersionRules.BitrateOf(row.SizeBytes, duration, FilmVersionRules.DefaultBitrateOf(row.Label)), row.SizeBytes));
        }

        // The version the player starts on goes first, so the player begins there and then steps by the connection.
        var start = steps.First(step => step.Name == FilmVersionRules.NameOf(chosen.Kind));
        steps.Remove(start);
        steps.Insert(0, start);

        var chosenRow = pictures.First(picture => picture.Ready.Kind == chosen.Kind).Row!;
        // The stereo track always comes from the same file (Mobile when it qualifies), so it never changes with the picture the player starts on.
        var stereoRow = qualifying.Any(version => version.Kind == VersionKind.Mobile)
            ? pictures.First(picture => picture.Ready.Kind == VersionKind.Mobile).Row!
            : chosenRow;
        var sound = ChooseSound(request, probe, stereoRow, preferred);
        var singlePicture = steps.Count == 1;
        var delivery = singlePicture && !request.PreferStream && learned is null && sound.Path == chosenRow.Path && sound.Name == StereoName && FilmVersionRules.PlaysMp4AsItIs(request.Profile)
            ? FilmVersionDelivery.DirectFile
            : FilmVersionDelivery.Stream;

        var name = FilmVersionRules.NameOf(chosen.Kind);
        var why = !request.OriginalPlaysWithoutPictureEncode
            ? $"the original would need converting for {request.Profile.DisplayName}"
            : dataSaver ? "Data saver is on"
            : connection != ConnectionQuality.Good ? "the connection is weak"
            : $"{request.Profile.DisplayName} can show it";
        var plan = new FilmVersionPlan(
            chosen.Kind, name, delivery, new HlsVersionStreams(steps, sound),
            $"The {name} version of this film plays instead of a live conversion ({why})");
        await NoteAsync(request, chosen.Kind, [.. steps.Where(step => step.Label is not null).Select(step => step.Label!)], ct).ConfigureAwait(false);
        return plan;
    }

    /// <summary>
    /// A phone asked to download a film whose Mobile version is still waiting: it goes to the front of the queue (spec D2, on demand), and the
    /// download is handed the finished copy as soon as it is ready instead of converting the film a second time.
    /// </summary>
    public Task AskForMobileNowAsync(Guid assetId, CancellationToken ct) =>
        versions.SetMakeNowAsync(assetId, MediaVersionLabels.Mobile, clock.GetUtcNow(), ct);

    /// <summary>
    /// The file of a film's own Mobile or High version for a player that is reading it now, or null when there is no such version, it is not ready
    /// or its file is gone. Reading it counts as watching and marks the version used.
    /// </summary>
    public async Task<string?> OpenVersionFileAsync(Guid assetId, string label, CancellationToken ct,
        MediaEngine.Domain.Authorization.RequestAuthority? reader = null)
    {
        var wanted = (label ?? string.Empty).Trim().ToLowerInvariant();
        if (wanted is not (MediaVersionLabels.Mobile or MediaVersionLabels.High))
        {
            return null;
        }

        var version = await versions.GetAsync(assetId, wanted, ct).ConfigureAwait(false);
        if (version is not { State: MediaVersionStates.Ready, Path: { Length: > 0 } path } || !File.Exists(path))
        {
            return null;
        }

        activity.NoteRead(assetId, reader: reader);
        var now = clock.GetUtcNow();
        var key = (assetId, wanted);
        if (!_lastMarkedUsed.TryGetValue(key, out var last) || now - last >= MarkUsedEvery)
        {
            await versions.MarkUsedAsync(assetId, wanted, now, ct).ConfigureAwait(false);
            _lastMarkedUsed[key] = now;
        }

        return path;
    }

    /// <summary>The version whose file lives at <paramref name="path"/> was downloaded now.</summary>
    public Task NoteDownloadedAsync(string path, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : versions.MarkUsedByPathAsync(path, clock.GetUtcNow(), ct);

    /// <summary>The original joins the stream list only when it can be cut as it is (8-bit H.264), the existing ladder plays it without a picture encode, and its keyframes line up.</summary>
    private async Task<bool> OriginalCanBeAStepAsync(FilmVersionRequest request, MediaProbeResult probe, CancellationToken ct)
    {
        var tenBit = probe.PixelFormat?.Contains("10", StringComparison.Ordinal) == true;
        return request.OriginalPlaysWithoutPictureEncode
            && PlaybackStreamFacts.NormalizeCodecName(probe.VideoCodec) == "h264"
            && !tenBit
            && File.Exists(request.OriginalPath)
            && await keyframes.IsAlignedAsync(request.AssetId, request.OriginalPath, probe, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sound is chosen once from the device's abilities and never follows the picture (D18): the original's own track (surround when the device and
    /// its Surround sound setting allow) or the stereo track of the version the player starts on.
    /// </summary>
    private static HlsVersionSound ChooseSound(FilmVersionRequest request, MediaProbeResult probe, MediaVersionRow chosenRow, string? preferred)
    {
        var original = EncodeTrackSelector.ChooseAudio(probe.AudioStreams, new EncodeLanguages(preferred, null));
        var channels = original?.Channels is > 0 ? original.Channels : probe.Channels;
        if (original is not null && File.Exists(request.OriginalPath) && FilmVersionRules.SurroundAllowed(request.Device, request.Choices, channels))
        {
            var conversion = AudioConversion.Choose(request.Profile, channels, request.Device?.MaxAudioChannels, stereoOnly: false).ForTrack(channels);
            return new HlsVersionSound(
                "Original sound", request.OriginalPath, original.Index, original.Codec, original.Language,
                FilmVersionRules.CopyAudioFor(request.Profile), conversion, channels, probe.FileSizeBytes);
        }

        return new HlsVersionSound(
            StereoName, chosenRow.Path!, 0, "aac", chosenRow.AudioLanguage, ["aac"], AudioConversion.StereoAac, 2, chosenRow.SizeBytes);
    }

    private async Task<string?> PreferredLanguageAsync(Guid? profileId, CancellationToken ct)
    {
        if (profileId is not { } profile)
        {
            return null;
        }

        try
        {
            var language = (await playbackSettings.GetAsync(profile, ct).ConfigureAwait(false)).Subtitles.AudioLanguage;
            return EncodeTrackSelector.LanguageKey(language);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The language only decides between copies; without it any ready version may be used.
            logger.LogWarning(ex, "The audio language of profile {ProfileId} could not be read; any version may be used", profile);
            return null;
        }
    }

    /// <summary>Names the version in Playing now and marks the versions the stream carries as used, but only for a player's own start.</summary>
    private async Task NoteAsync(FilmVersionRequest request, VersionKind kind, IReadOnlyList<string> usedLabels, CancellationToken ct)
    {
        if (!request.Record)
        {
            return;
        }

        if (request.ProfileId is { } profile)
        {
            activity.NoteVersion(request.AssetId, profile, FilmVersionRules.NameOf(kind));
        }

        var now = clock.GetUtcNow();
        foreach (var label in usedLabels)
        {
            await versions.MarkUsedAsync(request.AssetId, label, now, ct).ConfigureAwait(false);
        }
    }
}
