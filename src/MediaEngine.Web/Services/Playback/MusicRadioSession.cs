using MediaEngine.Contracts.Music;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Services.Playback;

/// <summary>
/// The radio this person is listening to (spec music-similar-songs-and-radio D4). The Engine picks the songs; this keeps the next ten ready in
/// the player's queue, so it never runs dry, and lets go of the radio the moment the person plays something else. The queue's source label
/// ("Radio: from Dune Theme") is what says a radio is playing, so anything that replaces the queue ends the radio without a second signal.
/// </summary>
public sealed class MusicRadioSession : IDisposable
{
    /// <summary>How many songs are kept ready after the one playing (spec D4).</summary>
    public const int ReadyAhead = 10;

    private readonly IEngineApiClient _api;
    private readonly PlaybackSessionController _playback;
    private readonly ILogger<MusicRadioSession> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<Guid> _songs = [];
    private Guid? _sessionId;
    private string? _sourceLabel;

    public MusicRadioSession(IEngineApiClient api, PlaybackSessionController playback, ILogger<MusicRadioSession> logger)
    {
        _api = api;
        _playback = playback;
        _logger = logger;
        _playback.Changed += OnPlaybackChanged;
    }

    /// <summary>Raised when the radio starts, ends or its settings or progress line change.</summary>
    public event Action? Changed;

    public bool IsActive => _sessionId is not null;

    /// <summary>"Radio: from <seed>", the label the player's queue carries while this radio plays.</summary>
    public string? SourceLabel => _sourceLabel;

    public string? SeedLabel { get; private set; }

    public string Variety { get; private set; } = RadioVarieties.Mixed;

    /// <summary>How far the background analysis has got, for the quiet "Analysing your music" note; null before the first answer.</summary>
    public MusicAnalysisProgressDto? Analysis { get; private set; }

    /// <summary>The songs this radio has put in the queue so far, in order (what "Save as playlist" keeps).</summary>
    public IReadOnlyList<Guid> Songs => _songs;

    /// <summary>Starts a radio and plays it. False when there is nothing to start from (the Engine found no songs there).</summary>
    public async Task<bool> StartAsync(string kind, Guid? id, string? text, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EndCoreAsync(ct);
            var batch = await _api.StartMusicRadioAsync(new StartRadioRequest { Kind = kind, Id = id, Text = text }, ct);
            if (batch is null || batch.Items.Count == 0)
            {
                return false;
            }

            _sessionId = batch.SessionId;
            SeedLabel = batch.SeedLabel;
            Variety = batch.Variety;
            Analysis = batch.Analysis;
            _sourceLabel = $"Radio: from {batch.SeedLabel}";
            _songs.Clear();
            _songs.AddRange(batch.Items.Select(song => song.WorkId));
            await _playback.ReplaceQueueItemsAsync(batch.Items.Select(ToQueueItem), 0, _sourceLabel, shuffle: false, ct);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Saves this radio's songs as a hand-made playlist of the person's own.</summary>
    public Task<PlaylistAddResult?> SaveAsPlaylistAsync(Guid? profileId, CancellationToken ct = default) =>
        !IsActive || _songs.Count == 0
            ? Task.FromResult<PlaylistAddResult?>(null)
            : SaveCoreAsync(profileId, ct);

    private async Task<PlaylistAddResult?> SaveCoreAsync(Guid? profileId, CancellationToken ct) =>
        await PlaylistMembership.CreateAsync(_api, $"Radio: {SeedLabel}", [.. _songs], profileId, ct);

    /// <summary>Loads the person's saved choice and the analysis line, once the radio panel opens.</summary>
    public async Task RefreshSettingsAsync(CancellationToken ct = default)
    {
        var settings = await _api.GetMusicRadioSettingsAsync(ct);
        if (settings is not null && !IsActive)
        {
            Variety = settings.Variety;
        }

        Changed?.Invoke();
    }

    /// <summary>Saves the Familiar / Mixed / Adventurous choice; it shapes the next songs, not the ones already queued.</summary>
    public async Task SetVarietyAsync(string variety, CancellationToken ct = default)
    {
        var saved = await _api.SaveMusicRadioSettingsAsync(variety, ct);
        if (saved is not null)
        {
            Variety = saved.Variety;
            Changed?.Invoke();
        }
    }

    public async Task EndAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await EndCoreAsync(ct);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    private async Task EndCoreAsync(CancellationToken ct)
    {
        if (_sessionId is not { } id)
        {
            return;
        }

        _sessionId = null;
        _sourceLabel = null;
        SeedLabel = null;
        _songs.Clear();
        await _api.EndMusicRadioAsync(id, ct);
    }

    private void OnPlaybackChanged(PlaybackChangeKind kind)
    {
        if (!IsActive || kind is not (PlaybackChangeKind.Queue or PlaybackChangeKind.State))
        {
            return;
        }

        _ = KeepReadyAsync();
    }

    private async Task KeepReadyAsync()
    {
        if (!await _gate.WaitAsync(0))
        {
            return;
        }

        var changed = false;
        try
        {
            if (_sessionId is not { } id)
            {
                return;
            }

            // Anything that replaced the queue (the person played an album, say) is the end of the radio.
            if (!string.Equals(_playback.SourceLabel, _sourceLabel, StringComparison.Ordinal) || !_playback.HasQueue)
            {
                await EndCoreAsync(CancellationToken.None);
                changed = true;
                return;
            }

            var wanted = ReadyAhead - _playback.UpcomingQueue.Count;
            if (wanted <= 0)
            {
                return;
            }

            var batch = await _api.GetNextMusicRadioSongsAsync(id, wanted);
            if (batch is null)
            {
                // The Engine let go of the radio (it restarted, or it ended elsewhere): the songs already queued play on.
                _sessionId = null;
                _sourceLabel = null;
                changed = true;
                return;
            }

            Analysis = batch.Analysis;
            Variety = batch.Variety;
            foreach (var song in batch.Items)
            {
                _songs.Add(song.WorkId);
                await _playback.AddQueueItemAsync(ToQueueItem(song));
            }

            changed = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Keeping the radio queue ready failed");
        }
        finally
        {
            _gate.Release();
            if (changed)
            {
                Changed?.Invoke();
            }
        }
    }

    internal static ListenQueueItem ToQueueItem(MusicSongDto song) => new()
    {
        WorkId = song.WorkId,
        AlbumWorkId = song.AlbumId,
        MediaType = "Music",
        Title = song.Title,
        Subtitle = string.IsNullOrWhiteSpace(song.Artist) ? null : song.Artist,
        Album = song.Album,
        CoverUrl = song.CoverUrl,
        AssetId = song.AssetId,
        StreamUrl = song.AssetId is { } asset ? $"/media/assets/{asset:D}/stream" : null,
    };

    public void Dispose()
    {
        _playback.Changed -= OnPlaybackChanged;
        _gate.Dispose();
    }
}

/// <summary>The three radio choices the Engine accepts, from staying with what you play most to reaching further.</summary>
public static class RadioVarieties
{
    public const string Familiar = "Familiar";
    public const string Mixed = "Mixed";
    public const string Adventurous = "Adventurous";

    public static IReadOnlyList<string> All { get; } = [Familiar, Mixed, Adventurous];
}

/// <summary>What a radio can start from (the Engine's <c>kind</c> names).</summary>
public static class MusicRadioSeeds
{
    public const string Song = "song";
    public const string Album = "album";
    public const string Artist = "artist";
    public const string Playlist = "playlist";
    public const string Genre = "genre";
    public const string Mood = "mood";
}
