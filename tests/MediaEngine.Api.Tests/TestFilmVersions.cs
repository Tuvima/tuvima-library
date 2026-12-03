using MediaEngine.Application.Playback;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>Builds the film-version step of playback over a test data store, for tests that make a <c>PlaybackCapabilitiesService</c>.</summary>
internal static class TestFilmVersions
{
    public static FilmVersionPlayback Create(
        IDatabaseConnection db,
        IOriginalKeyframeAlignment? keyframes = null,
        PlaybackActivityRegistry? activity = null) => new(
            new MediaVersionRepository(db),
            new UserPlaybackSettingsService(db, new ProfileRepository(db)),
            keyframes ?? new UnknownOriginalKeyframeAlignment(),
            activity ?? new PlaybackActivityRegistry(TimeProvider.System),
            TimeProvider.System,
            NullLogger<FilmVersionPlayback>.Instance);
}
