using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MediaEngine.Contracts.TuvimaId;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// The rules for the return addresses a linked server registers with Tuvima ID (contract 3.2; spec tuvima-id-sign-in A6): up to five, each ending
/// in the fixed callback path, no query, fragment or user info, at most 300 characters, https, except that plain http is allowed for home-network
/// addresses (<c>localhost</c>, loopback, private IP ranges, <c>.local</c>, <c>.lan</c>, <c>.home.arpa</c>).
/// </summary>
public static class TuvimaIdReturnAddressRules
{
    /// <summary>Tuvima ID accepts at most this many extra return addresses.</summary>
    public const int MaxAddresses = 5;

    public const int MaxLength = 300;

    private static readonly string[] HomeSuffixes = [".local", ".lan", ".home.arpa"];

    /// <summary>The canonical form of <paramref name="candidate"/> when it follows every rule, otherwise null.</summary>
    public static string? Normalize(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > MaxLength || candidate.Any(char.IsControl) || candidate.Contains(' '))
        {
            return null;
        }

        if (!Uri.TryCreate(candidate.Trim(), UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || candidate.Contains('?')
            || candidate.Contains('#')
            || !string.Equals(uri.AbsolutePath, TuvimaIdSignInRoutes.CallbackPath, StringComparison.Ordinal)
            || uri.Host.Length == 0)
        {
            return null;
        }

        var allowed = uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IsHomeNetworkHost(uri.Host));
        if (!allowed)
        {
            return null;
        }

        var text = $"{uri.Scheme}://{uri.Authority}{TuvimaIdSignInRoutes.CallbackPath}";
        return text.Length <= MaxLength ? text : null;
    }

    /// <summary>The return address for a browser that reached this server at <paramref name="origin"/> (scheme, host and port), or null when it cannot be one.</summary>
    public static string? FromOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)
            || !Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || (uri.AbsolutePath != "/" && uri.AbsolutePath.Length != 0)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        return Normalize($"{uri.Scheme}://{uri.Authority}{TuvimaIdSignInRoutes.CallbackPath}");
    }

    /// <summary>The addresses to register: every valid one, each once, in the order given, at most <see cref="MaxAddresses"/>.</summary>
    public static IReadOnlyList<string> Choose(IEnumerable<string> origins)
    {
        var chosen = new List<string>();
        foreach (var origin in origins)
        {
            if (FromOrigin(origin) is { } address && !chosen.Contains(address, StringComparer.Ordinal))
            {
                chosen.Add(address);
                if (chosen.Count == MaxAddresses)
                {
                    break;
                }
            }
        }

        return chosen;
    }

    /// <summary>True for <c>localhost</c>, a loopback or private IP address, or a name ending in <c>.local</c>, <c>.lan</c> or <c>.home.arpa</c>.</summary>
    public static bool IsHomeNetworkHost(string host)
    {
        var name = host.Trim('[', ']').TrimEnd('.');
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(name, out var address))
        {
            return IPAddress.IsLoopback(address) || IsPrivate(address);
        }

        return HomeSuffixes.Any(suffix => name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168);
        }

        // Unique local addresses (fc00::/7) are the private range of IPv6.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
    }
}

public sealed class TuvimaIdReturnAddressService(
    ITuvimaIdReturnAddressSource source,
    ITuvimaIdServerClient serverClient,
    TuvimaIdLocalLink store,
    ILogger<TuvimaIdReturnAddressService> logger) : ITuvimaIdReturnAddressService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // What Tuvima ID is known to hold for the link named by _registeredFor. Kept in memory: after a restart it is read again once.
    private IReadOnlyList<string>? _registered;
    private string? _registeredFor;

    public IReadOnlyList<string> AddressesForRegistration() => TuvimaIdReturnAddressRules.Choose(source.GetOrigins());

    public async Task<TuvimaIdReturnAddressResult> SyncAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SyncCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TuvimaIdReturnAddressChoice> ChooseAsync(string? origin, CancellationToken ct = default)
    {
        if (TuvimaIdReturnAddressRules.FromOrigin(origin) is not { } wanted)
        {
            return new TuvimaIdReturnAddressChoice(null, null, NotRegistered: true);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var synced = await SyncCoreAsync(ct).ConfigureAwait(false);
            if (!synced.Succeeded)
            {
                return new TuvimaIdReturnAddressChoice(null, synced.Outcome, NotRegistered: false);
            }

            return synced.Registered.Contains(wanted, StringComparer.Ordinal)
                ? TuvimaIdReturnAddressChoice.Chosen(wanted)
                : new TuvimaIdReturnAddressChoice(null, null, NotRegistered: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TuvimaIdReturnAddressResult> SyncCoreAsync(CancellationToken ct)
    {
        var desired = TuvimaIdReturnAddressRules.Choose(source.GetOrigins());
        string? clientId;
        string? hostname;
        using (var local = await store.ReadAsync(ct).ConfigureAwait(false))
        {
            clientId = local.Record is { IsLinked: true } ? local.Record.ClientId : null;
            hostname = local.Record?.Hostname;
        }

        if (clientId is not null && _registeredFor == clientId && _registered is { } known && SameSet(known, desired))
        {
            return new TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome.Unchanged, known);
        }

        // Anything remembered belongs to the link it was read for.
        if (_registeredFor != clientId)
        {
            _registered = null;
            _registeredFor = null;
        }

        var current = await serverClient.GetAsync("me", ct).ConfigureAwait(false);
        if (Failed(current) is { } failure)
        {
            return new TuvimaIdReturnAddressResult(failure, []);
        }

        if (!current.Succeeded)
        {
            logger.LogWarning("Tuvima ID did not return this server's record ({Status}).", current.StatusCode);
            return new TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome.Unreachable, []);
        }

        var held = ReadRedirectUris(current.Body);
        if (InSync(held, desired, hostname))
        {
            Remember(clientId, desired);
            return new TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome.Unchanged, desired);
        }

        var patched = await serverClient.PatchAsync("me", new { redirectUris = desired }, ct).ConfigureAwait(false);
        if (Failed(patched) is { } patchFailure)
        {
            return new TuvimaIdReturnAddressResult(patchFailure, []);
        }

        if (patched.Succeeded)
        {
            Remember(clientId, desired);
            logger.LogInformation("Tuvima ID was given this server's current return addresses ({Count}).", desired.Count);
            return new TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome.Updated, desired);
        }

        if (patched.StatusCode == 400)
        {
            logger.LogWarning("Tuvima ID refused this server's return addresses ({Code}).", patched.ErrorCode);
            return new TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome.Rejected, []);
        }

        logger.LogWarning("Tuvima ID answered the return address update with an unexpected status ({Status}).", patched.StatusCode);
        return new TuvimaIdReturnAddressResult(TuvimaIdReturnAddressOutcome.Unreachable, []);
    }

    private void Remember(string? clientId, IReadOnlyList<string> addresses)
    {
        _registered = addresses;
        _registeredFor = clientId;
    }

    /// <summary>Tuvima ID may list the fixed <c>https://&lt;hidden name&gt;/...</c> address beside the extra ones; that one is not ours to change and is ignored.</summary>
    private static bool InSync(IReadOnlyList<string> held, IReadOnlyList<string> desired, string? hiddenHostname)
    {
        var extras = held.Where(address => !IsFixedAddress(address, hiddenHostname)).ToList();
        return SameSet(extras, desired);
    }

    private static bool IsFixedAddress(string address, string? hiddenHostname) =>
        hiddenHostname is { Length: > 0 }
        && Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals(hiddenHostname, StringComparison.OrdinalIgnoreCase);

    private static bool SameSet(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count && left.All(item => right.Contains(item, StringComparer.Ordinal));

    private static List<string> ReadRedirectUris(string? body)
    {
        var list = new List<string>();
        if (TuvimaIdJson.Property(body, "redirectUris", out var element) && element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                {
                    list.Add(text);
                }
            }
        }

        return list;
    }

    private static TuvimaIdReturnAddressOutcome? Failed(TuvimaIdCallResult call) => call.Outcome switch
    {
        TuvimaIdCallOutcome.Completed => null,
        TuvimaIdCallOutcome.ComingSoon => TuvimaIdReturnAddressOutcome.ComingSoon,
        TuvimaIdCallOutcome.NotLinked => TuvimaIdReturnAddressOutcome.NotLinked,
        TuvimaIdCallOutcome.NeedsLinkAgain => TuvimaIdReturnAddressOutcome.NeedsLinkAgain,
        TuvimaIdCallOutcome.UnlinkedByTuvimaId => TuvimaIdReturnAddressOutcome.UnlinkedByTuvimaId,
        TuvimaIdCallOutcome.ClockOff => TuvimaIdReturnAddressOutcome.ClockOff,
        _ => TuvimaIdReturnAddressOutcome.Unreachable,
    };
}
