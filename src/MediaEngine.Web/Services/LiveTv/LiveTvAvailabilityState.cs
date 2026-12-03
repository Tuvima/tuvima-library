using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>
/// Whether Live TV shows in Watch at all (spec live-tv-and-dvr D1): only once a tuner or an IPTV source has been added. Asks the Engine's
/// <c>GET /livetv/status</c> once per circuit; a source added or removed in Settings calls <see cref="RefreshAsync"/>. An Engine that cannot be
/// reached means nothing appears, which is what a person who never uses Live TV sees too.
/// </summary>
public sealed class LiveTvAvailabilityState(IEngineApiClient api)
{
    private Task? _first;

    public bool HasSources { get; private set; }

    public bool Loaded { get; private set; }

    /// <summary>Raised when the answer changed, so the Watch menu can add or drop its Live TV entries.</summary>
    public event Action? Changed;

    /// <summary>Reads the Engine's answer the first time and is a no-op after, however many pages ask.</summary>
    public Task EnsureLoadedAsync(CancellationToken ct = default) => _first ??= RefreshAsync(ct);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var outcome = await api.GetLiveTvStatusAsync(ct);
        var has = outcome.IsOk && outcome.Value?.HasSources == true;
        var changed = !Loaded || has != HasSources;
        HasSources = has;
        Loaded = true;
        if (changed)
        {
            Changed?.Invoke();
        }
    }
}
