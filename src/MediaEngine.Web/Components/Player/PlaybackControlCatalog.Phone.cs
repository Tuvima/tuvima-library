using MediaEngine.Web.Services.Formatting;
using MediaEngine.Web.Services.Playback;

namespace MediaEngine.Web.Components.Player;

public static partial class PlaybackControlCatalog
{
    /// <summary>The most tools the phone's one tool row holds (unified player v2 D26).</summary>
    public const int PhoneToolRowLimit = 4;

    /// <summary>
    /// The buttons of the phone's collapsed bar (unified player v2 D26): Play and Next for music, Play and forward 30 s for an audiobook, Play alone for video.
    /// Everything else waits in the expanded player, which a tap on the bar opens.
    /// </summary>
    public static IReadOnlyList<PlaybackControlDefinition> BuildCollapsedTransport(PlaybackBarMedia media, PlaybackBarState state)
    {
        var keep = media switch
        {
            PlaybackBarMedia.Music => new[] { PlaybackControlKey.PlayPause, PlaybackControlKey.NextItem },
            PlaybackBarMedia.Audiobook => new[] { PlaybackControlKey.PlayPause, PlaybackControlKey.SkipForward },
            _ => new[] { PlaybackControlKey.PlayPause },
        };
        return BuildBarTransport(media, state).Where(control => keep.Contains(control.Key)).ToList();
    }

    /// <summary>Expanded playback keeps the complete transport directly below the scrubber.</summary>
    public static IReadOnlyList<PlaybackControlDefinition> BuildPhoneTransport(PlaybackBarMedia media, PlaybackBarState state) =>
        BuildBarTransport(media, state);

    public static IReadOnlyList<PlaybackControlDefinition> BuildPhoneTools(PlaybackBarMedia media, PlaybackBarState state)
    {
        var tools = new List<PlaybackControlDefinition>();
        switch (media)
        {
            case PlaybackBarMedia.Music:
                tools.Add(BarTool(PlaybackControlKey.Lyrics, "Lyrics", "lyrics", state));
                if (state.HasQueue)
                {
                    tools.Add(BarTool(PlaybackControlKey.Queue, "Queue", "queue", state));
                }
                tools.Add(BarTool(PlaybackControlKey.History, "History", "history", state));
                break;
            case PlaybackBarMedia.Audiobook:
                // A book with no chapters has no Chapters slot, and History does not stand in for it (unified player v2 D26, screen 15).
                if (state.HasChapters)
                {
                    tools.Add(BarTool(PlaybackControlKey.Chapters, "Chapters", "chapters", state));
                }

                tools.Add(BarTool(PlaybackControlKey.Speed, "Playback speed", "speed", state,
                    valueText: DisplayFormat.FormatSpeedControl(state.PlaybackRate),
                    isActive: Math.Abs(state.PlaybackRate - 1d) > 0.001));
                tools.Add(BarTool(PlaybackControlKey.SleepTimer, "Sleep timer", "sleep-timer", state, isActive: state.IsSleepTimerActive));
                if (state.CanBookmark)
                {
                    tools.Add(BarTool(PlaybackControlKey.Bookmarks, "Bookmarks", "bookmarks", state));
                }
                break;
            default:
                tools.Add(BarTool(PlaybackControlKey.AudioSubtitles, "Audio & subtitles", "audio-subtitles", state));
                if (state.HasEpisodes)
                {
                    tools.Add(BarTool(PlaybackControlKey.Episodes, state.IsFolderVideo ? "Lessons" : "Episodes", "episodes", state));
                }
                if (state.CanBookmark)
                {
                    tools.Add(BarTool(PlaybackControlKey.Bookmarks, "Bookmarks", "bookmarks", state));
                }
                if (state.CanFullscreen)
                {
                    var label = state.IsFullscreen ? "Exit fullscreen" : "Fullscreen";
                    tools.Add(new(PlaybackControlKey.Fullscreen, label, label, PlaybackUtilityGlyphKind.Fullscreen, PlaybackControlPlacement.Utility, "fullscreen", IsActive: state.IsFullscreen));
                }
                break;
        }

        return tools.Take(PhoneToolRowLimit).ToList();
    }
}
