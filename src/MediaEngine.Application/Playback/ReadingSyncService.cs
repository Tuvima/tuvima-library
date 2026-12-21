using System.Text.Json;
using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed class ReadingSyncService(ReadingSyncRepository store, AiSettings settings, ModelInventory inventory)
{
    internal bool Ready => settings.ReadingSyncSpeechEnabled && settings.AudioPackEnabled &&
        inventory.GetState(AiModelRole.Audio) is AiModelState.Ready or AiModelState.Loaded;

    public IEnumerable<ReadingSyncMatchDto> Matches(Guid asset, IReadOnlyDictionary<Guid, Guid> visible)
    {
        foreach (var pair in store.PairsFor(asset))
        {
            if (!visible.ContainsKey(pair.BookId) || !visible.TryGetValue(pair.AudioId, out var work))
            {
                continue;
            }

            foreach (var hit in Read(pair.BookId, pair.AudioId))
            {
                yield return new(pair.BookId, pair.AudioId, work, hit);
            }
        }
    }

    public ReadingSyncAnchorDto[] Read(Guid book, Guid audio) =>
        store.Results(book, audio).SelectMany(json => JsonSerializer.Deserialize<ReadingSyncAnchorDto[]>(json) ?? []).ToArray();

    public async Task<bool> RequestAsync(Guid book, Guid audio, long position, CancellationToken ct)
    {
        if (!Ready || position < 0)
        {
            return false;
        }

        return await store.RequestAsync(book, audio, position, ct).ConfigureAwait(false);
    }
}
