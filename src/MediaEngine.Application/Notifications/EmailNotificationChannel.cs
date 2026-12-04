using System.Text.Json;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Notifications;

/// <summary>
/// Sends notifications through the mail server set up under Settings (General, Notifications). Accounts hold no email address, so
/// the one message goes to the mail server's own address (the address it sends from). The mail server password is read from the
/// config folder's key file each time, so a changed setting applies without a restart.
/// </summary>
internal sealed class EmailNotificationChannel(
    IConfigurationLoader configuration,
    ILogger<EmailNotificationChannel> logger) : INotificationChannel
{
    public string Id => NotificationChannelIds.Email;

    public string Name => "Email";

    public bool IsConfigured => SmtpMailSender.IsConfigured(Load());

    public async Task<ChannelSendResult> SendAsync(OutgoingNotification message, CancellationToken ct)
    {
        var settings = Load();
        if (!SmtpMailSender.IsConfigured(settings))
        {
            return new ChannelSendResult(false, "Email is not set up.");
        }

        var result = await SmtpMailSender.SendAsync(settings, settings.FromAddress, message.Title, message.Body, ct).ConfigureAwait(false);
        return result.Success ? ChannelSendResult.Sent : new ChannelSendResult(false, result.Error ?? "The message could not be sent.");
    }

    private PasswordResetDeliverySettings Load()
    {
        var settings = configuration.LoadCore().Auth.PasswordReset;
        settings.Password = ReadMailPassword();
        return settings;
    }

    private string ReadMailPassword()
    {
        var path = Path.Combine(Path.GetFullPath(configuration.ConfigDirectoryPath), ".secrets", "email.json");
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("smtp_password", out var value) ? value.GetString() ?? string.Empty : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            logger.LogWarning(ex, "The mail server password file could not be read.");
            return string.Empty;
        }
    }
}
