using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.SmallExtras;

/// <summary>
/// Household messages (spec small-extras D1): an administrator sends a short message to everyone or to chosen profiles, and each person
/// sees it on Home until they close it or it expires. Every read and close takes the profile from the caller's own authority, never
/// from the request, so one profile can neither read nor close another's messages.
/// </summary>
public sealed class HouseholdMessageService(
    IHouseholdMessageRepository messages,
    SmallExtrasConfigurationProvider configuration,
    TimeProvider clock)
{
    /// <summary>Stores a message. Returns null on success, otherwise the plain-words reason it was refused.</summary>
    public async Task<string?> SendAsync(SendHouseholdMessageRequest? request, Guid? senderProfileId, CancellationToken ct)
    {
        var settings = configuration.Current.HouseholdMessage;
        var body = request?.Body?.Trim();
        if (string.IsNullOrWhiteSpace(body))
        {
            return "Write a message to send.";
        }

        if (body.Length > settings.MaxLength)
        {
            return $"A message can be at most {settings.MaxLength} characters.";
        }

        var recipients = request!.Everyone ? null : request.ProfileIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (recipients is { Count: 0 })
        {
            return "Choose who should get the message, or send it to everyone.";
        }

        var now = clock.GetUtcNow();
        try
        {
            await messages.AddAsync(body, recipients, senderProfileId, now, TimeSpan.FromDays(settings.RetentionDays), ct).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }

        await messages.DeleteExpiredAsync(now, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>The messages this profile has not closed, newest first.</summary>
    public async Task<HouseholdMessageListResponse> ListAsync(Guid profileId, CancellationToken ct) =>
        new()
        {
            Messages = (await messages.ListForProfileAsync(profileId, clock.GetUtcNow(), ct).ConfigureAwait(false))
                .Select(message => new HouseholdMessageDto { Id = message.Id, Body = message.Body, SentAt = message.CreatedAt })
                .ToList(),
        };

    /// <summary>Closes a message for this profile. False when it is not one this profile may see.</summary>
    public Task<bool> DismissAsync(Guid messageId, Guid profileId, CancellationToken ct) =>
        messages.DismissAsync(messageId, profileId, clock.GetUtcNow(), ct);
}
