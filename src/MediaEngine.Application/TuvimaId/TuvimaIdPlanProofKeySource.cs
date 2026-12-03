using System.Text;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>Why the plan proof key list was not fetched.</summary>
public enum TuvimaIdPlanProofKeyFetchFailure
{
    None = 0,

    /// <summary>The list was fetched less than a minute ago, so it is not fetched again (contract 6: an unknown key id is refetched at most once a minute).</summary>
    TooSoon,

    /// <summary>Tuvima ID does not name a key list address, or could not be reached, or sent a list that holds no usable key.</summary>
    Unavailable,
}

public sealed record TuvimaIdPlanProofKeyFetch(TuvimaIdPlanProofKeys? Keys, TuvimaIdPlanProofKeyFetchFailure Failure);

/// <summary>
/// The plan proof key list (contract 6): the copy kept from the last fetch, and a fetch that never happens more than once a minute. The list is
/// kept in the data store beside the link so a stored proof can be checked again offline after a restart. Reading the kept copy sends nothing.
/// </summary>
public sealed class TuvimaIdPlanProofKeySource(
    IHttpClientFactory httpClients,
    ITuvimaIdDiscovery discovery,
    ITuvimaIdSyncRepository sync,
    TimeProvider clock,
    ILogger<TuvimaIdPlanProofKeySource> logger)
{
    /// <summary>The least time between two fetches of the key list.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(1);

    private DateTimeOffset? _lastFetchAt;

    /// <summary>The key list held from an earlier fetch, with when it was fetched, or null.</summary>
    public async Task<(TuvimaIdPlanProofKeys? Keys, DateTimeOffset? FetchedAt)> GetKeptAsync(CancellationToken ct = default)
    {
        var record = await sync.GetAsync(ct).ConfigureAwait(false);
        return (TuvimaIdPlanProofKeys.Parse(record.PlanProofKeys), record.PlanProofKeysFetchedAt);
    }

    /// <summary>Fetches the list (not more than once a minute) and keeps it. A list that fails to parse or holds no usable key is not kept.</summary>
    public async Task<TuvimaIdPlanProofKeyFetch> FetchAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        if (_lastFetchAt is { } last && now >= last && now - last < MinimumGap)
        {
            return new TuvimaIdPlanProofKeyFetch(null, TuvimaIdPlanProofKeyFetchFailure.TooSoon);
        }

        var found = await discovery.GetAsync(ct).ConfigureAwait(false);
        if (found.Endpoints?.PlanProofKeys is not { } address)
        {
            return new TuvimaIdPlanProofKeyFetch(null, TuvimaIdPlanProofKeyFetchFailure.Unavailable);
        }

        _lastFetchAt = now;
        try
        {
            var client = httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Tuvima ID's plan proof key list answered {Status}.", (int)response.StatusCode);
                return new TuvimaIdPlanProofKeyFetch(null, TuvimaIdPlanProofKeyFetchFailure.Unavailable);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var text = bytes.Length <= TuvimaIdPlanProofKeys.MaxJsonLength ? Encoding.UTF8.GetString(bytes) : null;
            var keys = TuvimaIdPlanProofKeys.Parse(text);
            if (keys is null)
            {
                logger.LogWarning("Tuvima ID's plan proof key list could not be used.");
                return new TuvimaIdPlanProofKeyFetch(null, TuvimaIdPlanProofKeyFetchFailure.Unavailable);
            }

            await sync.SavePlanProofKeysAsync(text!, now, ct).ConfigureAwait(false);
            return new TuvimaIdPlanProofKeyFetch(keys, TuvimaIdPlanProofKeyFetchFailure.None);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Tuvima ID's plan proof key list could not be fetched ({Reason}).", ex.HttpRequestError);
            return new TuvimaIdPlanProofKeyFetch(null, TuvimaIdPlanProofKeyFetchFailure.Unavailable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Fetching Tuvima ID's plan proof key list timed out.");
            return new TuvimaIdPlanProofKeyFetch(null, TuvimaIdPlanProofKeyFetchFailure.Unavailable);
        }
    }
}
