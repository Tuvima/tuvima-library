using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.WatchTogether;

/// <summary>Every sentence on the first-use card, in one place. "Library" is the app; "Tuvima" is only the company that runs chat.</summary>
public static class WatchTogetherChatCardWording
{
    public const string Title = "Before you chat";

    public const string Accept = "Chat";

    public const string Decline = "Not now";

    public static readonly IReadOnlyList<string> Points =
    [
        "Chat goes through Tuvima, not through this Library.",
        "It is not end-to-end encrypted.",
        "Tuvima can read it while it is kept.",
        "Messages are kept only while the session lasts and are deleted when it ends.",
        "Only the server owner moderates chat. Tuvima staff never review it. Tell the owner if you need help.",
        "The film and your Library's details are never sent.",
    ];
}

public sealed class WatchTogetherChatCardService(IWatchTogetherSettingsRepository settings) : IWatchTogetherChatCardService
{
    public async Task<WatchTogetherCall<WatchTogetherChatCardDto>> GetAsync(RequestAuthority caller, CancellationToken ct)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return WatchTogetherCall<WatchTogetherChatCardDto>.Fail(NotSignedIn());
        }

        return WatchTogetherCall<WatchTogetherChatCardDto>.Ok(Card(await settings.GetChatCardAgreedAsync(profileId, ct).ConfigureAwait(false)));
    }

    public async Task<WatchTogetherCall<WatchTogetherChatCardDto>> SetAgreedAsync(RequestAuthority caller, bool agreed, CancellationToken ct)
    {
        if (ActiveProfile(caller) is not { } profileId)
        {
            return WatchTogetherCall<WatchTogetherChatCardDto>.Fail(NotSignedIn());
        }

        await settings.SetChatCardAgreedAsync(profileId, agreed, ct).ConfigureAwait(false);
        return WatchTogetherCall<WatchTogetherChatCardDto>.Ok(Card(agreed));
    }

    private static WatchTogetherChatCardDto Card(bool agreed) => new()
    {
        Title = WatchTogetherChatCardWording.Title,
        Points = WatchTogetherChatCardWording.Points,
        Accept = WatchTogetherChatCardWording.Accept,
        Decline = WatchTogetherChatCardWording.Decline,
        Agreed = agreed,
    };

    private static Guid? ActiveProfile(RequestAuthority caller) =>
        caller.IsAuthenticated
        && caller.PrincipalKind is PrincipalKind.Human or PrincipalKind.DelegatedUserClient
        && caller.HasHumanContext
        && caller.AccountEnabled
        && caller.ActiveProfileInUserHousehold
            ? caller.ActiveProfileId
            : null;

    private static WatchTogetherFailure NotSignedIn() =>
        new(WatchTogetherRefusals.NotSignedIn, "Sign in as a person with a profile to watch together.", 403);
}
