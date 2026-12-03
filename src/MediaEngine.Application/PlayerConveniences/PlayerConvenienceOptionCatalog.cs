using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>
/// The ONE definition of the "Skipping and skip lengths" list (spec player-conveniences D4, D5, D8): ids, labels, choices and defaults.
/// Every client draws the list the Engine serves from here, so a new client reads it instead of being rebuilt. The rows reuse the shape of
/// the "Video quality and devices" list, so the same row drawing works for both.
/// </summary>
public static class PlayerConvenienceOptionCatalog
{
    public const string Title = "Skipping and skip lengths";

    /// <summary>Back 5, 10, 15 or 30 seconds (D5). The default stays 10.</summary>
    public static IReadOnlyList<int> SkipBackChoices { get; } = [5, 10, 15, 30];

    /// <summary>Forward 10, 15, 30 or 60 seconds (D5). The default stays 30.</summary>
    public static IReadOnlyList<int> SkipForwardChoices { get; } = [10, 15, 30, 60];

    public static IReadOnlyList<string> Ids { get; } =
    [
        PlayerConvenienceOptionIds.AutoSkipIntro,
        PlayerConvenienceOptionIds.AutoSkipCredits,
        PlayerConvenienceOptionIds.AutoSkipRecap,
        PlayerConvenienceOptionIds.AutoSkipCommercials,
        PlayerConvenienceOptionIds.SkipBackSeconds,
        PlayerConvenienceOptionIds.SkipForwardSeconds,
    ];

    private static readonly IReadOnlyList<VideoOptionChoiceDto> AutoSkipChoices =
    [
        Choice(AutoSkipModes.Off, "Off"),
        Choice(AutoSkipModes.Ask, "Show a Skip button"),
        Choice(AutoSkipModes.Auto, "Skip automatically"),
    ];

    public static bool IsOption(string id) => Ids.Contains(id);

    /// <summary>The list with one person's saved values; the defaults when <paramref name="watching"/> is null.</summary>
    public static VideoPlaybackOptionsDto Build(WatchingSettingsDto? watching)
    {
        watching ??= new WatchingSettingsDto();
        const string autoHelp = "Automatic skipping shows \"Skipping\" for two seconds with an Undo before it jumps.";
        return new VideoPlaybackOptionsDto
        {
            Title = Title,
            Options =
            [
                Row(PlayerConvenienceOptionIds.AutoSkipIntro, "Intros", AutoSkipChoices, Mode(watching.AutoSkipIntro), AutoSkipModes.Ask, autoHelp),
                Row(PlayerConvenienceOptionIds.AutoSkipCredits, "Credits", AutoSkipChoices, Mode(watching.AutoSkipCredits), AutoSkipModes.Ask),
                Row(PlayerConvenienceOptionIds.AutoSkipRecap, "Recaps", AutoSkipChoices, Mode(watching.AutoSkipRecap), AutoSkipModes.Ask),
                Row(PlayerConvenienceOptionIds.AutoSkipCommercials, "Commercials", AutoSkipChoices, Mode(watching.AutoSkipCommercials), AutoSkipModes.Ask),
                Row(PlayerConvenienceOptionIds.SkipBackSeconds, "Skip back", Seconds(SkipBackChoices), watching.SkipBackSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "10"),
                Row(PlayerConvenienceOptionIds.SkipForwardSeconds, "Skip forward", Seconds(SkipForwardChoices), watching.SkipForwardSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "30"),
            ],
        };
    }

    /// <summary>The modes of one person.</summary>
    public static AutoSkipModesDto ModesOf(WatchingSettingsDto? watching)
    {
        watching ??= new WatchingSettingsDto();
        return new AutoSkipModesDto
        {
            Intro = Mode(watching.AutoSkipIntro),
            Credits = Mode(watching.AutoSkipCredits),
            Recap = Mode(watching.AutoSkipRecap),
            Commercials = Mode(watching.AutoSkipCommercials),
        };
    }

    /// <summary>Puts one choice into a person's settings; false when the id is not in the list or the value is not one it offers.</summary>
    public static bool TryApply(WatchingSettingsDto watching, string id, string value)
    {
        var trimmed = value?.Trim().ToLowerInvariant() ?? string.Empty;
        switch (id)
        {
            case PlayerConvenienceOptionIds.AutoSkipIntro when IsMode(trimmed):
                watching.AutoSkipIntro = trimmed;
                return true;
            case PlayerConvenienceOptionIds.AutoSkipCredits when IsMode(trimmed):
                watching.AutoSkipCredits = trimmed;
                return true;
            case PlayerConvenienceOptionIds.AutoSkipRecap when IsMode(trimmed):
                watching.AutoSkipRecap = trimmed;
                return true;
            case PlayerConvenienceOptionIds.AutoSkipCommercials when IsMode(trimmed):
                watching.AutoSkipCommercials = trimmed;
                return true;
            case PlayerConvenienceOptionIds.SkipBackSeconds when TryChoice(trimmed, SkipBackChoices, out var back):
                watching.SkipBackSeconds = back;
                return true;
            case PlayerConvenienceOptionIds.SkipForwardSeconds when TryChoice(trimmed, SkipForwardChoices, out var forward):
                watching.SkipForwardSeconds = forward;
                return true;
            default:
                return false;
        }
    }

    private static bool IsMode(string value) => value is AutoSkipModes.Off or AutoSkipModes.Ask or AutoSkipModes.Auto;

    private static string Mode(string? value) => value?.Trim().ToLowerInvariant() is { } mode && IsMode(mode) ? mode : AutoSkipModes.Ask;

    private static bool TryChoice(string value, IReadOnlyList<int> allowed, out int seconds) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out seconds) && allowed.Contains(seconds);

    private static IReadOnlyList<VideoOptionChoiceDto> Seconds(IReadOnlyList<int> values) =>
        [.. values.Select(seconds => Choice(seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{seconds} seconds"))];

    private static VideoOptionChoiceDto Choice(string value, string label) => new() { Value = value, Label = label };

    private static VideoOptionDto Row(string id, string label, IReadOnlyList<VideoOptionChoiceDto> choices, string value, string defaultValue, string? help = null) => new()
    {
        Id = id,
        Label = label,
        Kind = VideoOptionKinds.Choice,
        Scope = VideoOptionScopes.Profile,
        Choices = choices,
        Value = value,
        DefaultValue = defaultValue,
        Help = help,
    };
}
