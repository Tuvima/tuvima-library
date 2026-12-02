using System.Globalization;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// The plain estimate shown to the host before inviting remote friends (spec D10 and WP5): "About 4 Mbps per person at 1080p". Every away
/// friend streams from the host's own upload, so the total is the per-person figure times the number of away friends. The figures are what a
/// typical converted stream needs at each picture size, not a measurement of this connection.
/// </summary>
public static class WatchTogetherBandwidthEstimator
{
    public const int DefaultHeight = 1080;
    public const int MaxPeople = WatchTogetherSyncRules.MaxMembers;

    /// <summary>Typical Mbps for one converted stream at each picture height, tallest first.</summary>
    private static readonly (int Height, double Mbps)[] Table =
    [
        (2160, 15d),
        (1440, 8d),
        (1080, 4d),
        (720, 2.5d),
        (480, 1.5d),
    ];

    public static WatchTogetherBandwidthEstimateDto Estimate(int? height, int? people)
    {
        var rung = Table.FirstOrDefault(entry => entry.Height == (height ?? DefaultHeight));
        if (rung == default)
        {
            // Any other height is read as the next size up that is listed, so an odd picture size is never under-counted.
            rung = Table.Reverse().FirstOrDefault(entry => entry.Height >= (height ?? DefaultHeight));
            if (rung == default)
            {
                rung = Table[0];
            }
        }

        var count = Math.Clamp(people ?? 1, 1, MaxPeople);
        var total = rung.Mbps * count;
        return new WatchTogetherBandwidthEstimateDto
        {
            People = count,
            Height = rung.Height,
            PerPersonMbps = rung.Mbps,
            TotalMbps = total,
            PerPersonText = string.Create(CultureInfo.InvariantCulture, $"About {rung.Mbps:0.#} Mbps per person at {rung.Height}p"),
            TotalText = string.Create(
                CultureInfo.InvariantCulture,
                $"About {total:0.#} Mbps of your upload for {count} {(count == 1 ? "person" : "people")}"),
        };
    }
}
