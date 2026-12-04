namespace MediaEngine.Application.Notifications;

/// <summary>What a channel is asked to send.</summary>
internal sealed record OutgoingNotification(string EventId, string Title, string Body);

/// <summary>The result of one send. <see cref="Error"/> is plain words, never a secret or a server address.</summary>
internal sealed record ChannelSendResult(bool Success, string? Error)
{
    public static readonly ChannelSendResult Sent = new(true, null);
}

/// <summary>
/// A way a message can leave the Library: email today, channel plugins later (Developer tools spec WP24). The Dashboard inbox is
/// not a channel; the service writes it directly.
/// </summary>
internal interface INotificationChannel
{
    /// <summary>The id the routing table and the channel's health row use.</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>False until the person has set the channel up. A channel that is not configured is skipped, not counted as failing.</summary>
    bool IsConfigured { get; }

    /// <summary>Sends one message to the channel's own destination (the mail server's address, a Discord channel, a phone topic). People's accounts hold no email, so no channel is addressed to a person.</summary>
    Task<ChannelSendResult> SendAsync(OutgoingNotification message, CancellationToken ct);
}

/// <summary>Offers the channels people added, built fresh from the store so adding or removing one needs no restart.</summary>
internal interface IAsyncNotificationChannelSource
{
    Task<IReadOnlyList<INotificationChannel>> GetChannelsAsync(CancellationToken ct);
}
