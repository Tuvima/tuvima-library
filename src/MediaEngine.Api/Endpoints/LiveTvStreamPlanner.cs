using System.Security.Claims;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.LiveTv;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Lets a live stream go through the playback decision ladder (spec live-tv-and-dvr D4). The ladder lives in the shell, so the shell builds the
/// answer for one player (what it can play, the person's and the device's video choices, the remote quality cap) and hands the Live TV service a
/// function that turns what the stream holds into a plan. A live stream is always cut into pieces so pause and rewind work, so the ladder is
/// asked for a streamable copy and never plays "as it is".
/// </summary>
internal sealed class LiveTvStreamPlanner(
    ClientAuthorizationService authorization,
    BrowserPlaybackAbilityRegistryService browserAbilities,
    VideoOptionsService videoOptions,
    NetworkConnectionClassifier classifier,
    IConfigurationLoader configuration)
{
    internal const string StreamableCopyReason = "Live TV is cut into pieces so it can be paused and rewound";

    public async Task<Func<MediaProbeResult?, LiveStreamPlan>> PrepareAsync(
        HttpContext http, ClaimsPrincipal user, StartLiveStreamRequest request, CancellationToken ct)
    {
        var connection = classifier.Classify(http, request.ConnectionPath, request.Provider, request.BandwidthMbps, request.LatencyMs, null);
        var profileId = PlaybackEndpoints.ClaimGuid(user, TuvimaClaimTypes.ActiveProfileId);
        var capabilities = await PlaybackEndpoints.CallerCapabilitiesAsync(user, request.Browser, authorization, browserAbilities, ct).ConfigureAwait(false);
        var choices = await videoOptions.ResolveChoicesAsync(profileId, capabilities, ct).ConfigureAwait(false);
        var client = PlaybackEndpoints.TrustedClient(user, request.Client);
        var profile = PlaybackCapabilitiesService.ResolveProfile(string.IsNullOrWhiteSpace(client) ? "web" : client.Trim().ToLowerInvariant(), capabilities);
        profile = profile with { MaxHeight = PlaybackChoiceRules.CapPlayerHeight(profile.MaxHeight, choices) };
        var network = configuration.LoadNetwork().Streaming;
        var tenBit = capabilities is { SchemaVersion: >= 2 } ? capabilities.TenBitVideoCodecs : null;
        return probe => Decide(probe, profile, choices, connection, network, tenBit, capabilities?.MaxAudioChannels);
    }

    /// <summary>The plan for one stream. Pure, so every row of the ladder can be tested without a request.</summary>
    internal static LiveStreamPlan Decide(
        MediaProbeResult? probe,
        PlaybackProfileDto profile,
        PlaybackChoices choices,
        PlaybackConnectionContextDto connection,
        NetworkStreamingSettings network,
        IReadOnlyList<string>? tenBitVideoCodecs,
        int? maxAudioChannels)
    {
        var (cap, capReason) = PictureCap(probe, choices, connection, network);
        var encodeForSize = cap is { } limit && probe?.Height > limit;
        var decision = PlaybackLadder.Decide(new PlaybackLadderInput(
            "ts", profile, probe, ForceStreamableCopy: true, ForceEncodePicture: encodeForSize, EncodeReason: capReason, MinimumRung: null,
            TenBitVideoCodecs: tenBitVideoCodecs, StereoOnly: choices.StereoOnly, StreamableCopyReason: StreamableCopyReason, MaxAudioChannels: maxAudioChannels));

        // Live is never played as it is; a stream cut into pieces with the picture copied is the lightest.
        var rung = decision.Rung == PlaybackRungs.Direct ? PlaybackRungs.Repackage : decision.Rung;
        var encoding = rung == PlaybackRungs.EncodePicture;
        var audio = PlaybackStreamFacts.NormalizeCodecName(probe?.AudioCodec);
        var copyAudio = audio.Length > 0 && rung != PlaybackRungs.ConvertSound && decision.CopyAudioCodecs.Contains(audio, StringComparer.OrdinalIgnoreCase);
        var conversion = decision.Conversion.ForTrack(probe is null ? null : AudioConversion.SourceChannels(probe, 0));
        var tallest = new[] { cap, profile.MaxHeight }.Where(height => height is > 0).Select(height => height!.Value).DefaultIfEmpty().Min();
        // Nothing is wrong with a live channel's container, so a stream that is only cut into pieces says why in Live TV's own words.
        var said = rung == PlaybackRungs.Repackage ? decision with { Rung = rung, Reason = StreamableCopyReason } : decision with { Rung = rung };
        var path = PlaybackPathBuilder.ForStream(said, "preparing", null, null);
        return new LiveStreamPlan(rung, decision.Code, !encoding, copyAudio, conversion.Codec, conversion.MaxChannels, tallest > 0 ? tallest : null, path);
    }

    /// <summary>The tallest picture the connection and the person's quality choice allow, and the plain reason; null when nothing caps it.</summary>
    internal static (int? Height, string? Reason) PictureCap(
        MediaProbeResult? probe, PlaybackChoices choices, PlaybackConnectionContextDto connection, NetworkStreamingSettings network)
    {
        int? cap = null;
        string? reason = null;
        if (connection.ConnectionPath != PlaybackConnectionPaths.Local)
        {
            var remote = network.RemoteQuality switch
            {
                RemoteStreamingQualities.Hd1080 => 1080,
                RemoteStreamingQualities.Hd720 => 720,
                RemoteStreamingQualities.DataSaver => 480,
                _ => (int?)null,
            };
            if (remote is { } remoteHeight)
            {
                cap = remoteHeight;
                reason = $"Remote streaming quality is capped at {remoteHeight}p for this connection.";
            }
        }

        if (PlaybackChoiceRules.QualityCap(choices, connection, probe?.Height) is { } quality && (cap is null || quality.Height < cap))
        {
            cap = quality.Height;
            reason = quality.Reason;
        }

        return (cap, reason);
    }
}
