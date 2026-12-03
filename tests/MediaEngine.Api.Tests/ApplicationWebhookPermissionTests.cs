using System.Net;
using MediaEngine.Api.Services.Webhooks;
using MediaEngine.Application.Approvals;
using MediaEngine.Application.Events;
using MediaEngine.Application.Webhooks;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using Microsoft.AspNetCore.DataProtection;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Issue 1563: the New integration window's "Webhook" kind created its integration with the Read Only preset, then could not
/// save the webhook ("The key was issued, but the webhook could not be saved"). These use the real permission check (not the
/// allow-all stub the delivery tests use) over a real temp store, to pin what the Engine requires of an integration before a
/// webhook can be switched on.
/// </summary>
public sealed class ApplicationWebhookPermissionTests : IDisposable
{
    private const string Url = "https://receiver.example.invalid/events";
    private const string EventType = "ingestion.completed";

    private static readonly RequestAuthority Administrator = new(PrincipalKind.Human, true, Guid.NewGuid(), Guid.NewGuid());

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"webhook-permission-{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly ApplicationRepository _applications;
    private readonly ApprovalService _approvals;
    private readonly ApplicationWebhookService _service;

    public ApplicationWebhookPermissionTests()
    {
        DapperConfiguration.Configure();
        _database = new(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _applications = new(_database);
        var permissions = new PermissionRegistry();
        var registry = new ApplicationEventRegistry(permissions);
        _approvals = new(new ApprovalRecordRepository(_database), new ProfileRepository(_database), _applications, permissions, TimeProvider.System);
        _service = new(new ApplicationWebhookRepository(_database), _applications, new ApplicationEventRepository(_database),
            new ApplicationEventDeliveryAuthorizer(_applications, permissions, registry), registry,
            new WebhookDestinationPolicy(new PublicDns()), new EphemeralDataProtectionProvider(), TimeProvider.System, _approvals);
    }

    [Fact]
    public async Task AnAutomationIntegrationMadeWithTheReadOnlyPreset_CannotSaveAWebhook_BecauseItLacksEventsSubscribe()
    {
        var applicationId = await CreateAutomationAsync(
            ApplicationPermissionPresets.ReadOnly.ResolveAvailablePermissions(new PermissionRegistry(), ApplicationType.Automation));

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => SaveAsync(applicationId));

        Assert.Contains("events.subscribe", refused.Message, StringComparison.Ordinal);
        Assert.Empty(await new ApplicationWebhookRepository(_database).ListAsync(applicationId));
    }

    [Fact]
    public async Task AnAutomationIntegrationThatCanSubscribeAndReadTheEvent_SavesTheWebhookAndShowsItsSecretOnce()
    {
        var applicationId = await CreateAutomationAsync(
            new HashSet<ApplicationPermissionId> { ApplicationPermissionIds.EventsSubscribe, ApplicationPermissionIds.IngestionStatusRead });

        var saved = await SaveAsync(applicationId);

        Assert.False(string.IsNullOrWhiteSpace(saved.SigningSecret));
        var listed = Assert.Single(await _service.ListAsync(applicationId, default));
        Assert.Equal(saved.Webhook.Id, listed.Id);
        Assert.True(listed.IsEnabled);
    }

    [Fact]
    public async Task EveryEventTheEngineOffers_SavesAWebhook_ForAKeyGrantedExactlyTheAccessItAdvertises()
    {
        var offered = _service.Events;
        Assert.NotEmpty(offered);

        foreach (var offer in offered)
        {
            var applicationId = await CreateAutomationAsync(offer.RequiredPermissionIds.Select(id => new ApplicationPermissionId(id)).ToHashSet());
            var hash = _approvals.PreviewWebhook(new Uri(Url), [offer.EventType], false, "").StatementHash;

            var saved = await _service.SaveAsync(applicationId, null, new(Url, [offer.EventType], false, true, null, hash), Administrator, default);

            Assert.True(saved.Webhook.IsEnabled, offer.EventType);
            Assert.Contains("events.subscribe", offer.RequiredPermissionIds);
        }
    }

    [Fact]
    public async Task ALibraryEventAdvertisesLibraryRead_AndAKeyWithoutItIsRefused()
    {
        var offer = _service.Events.Single(value => value.EventType == "library.item_added");
        Assert.Contains("library.read", offer.RequiredPermissionIds);
        var applicationId = await CreateAutomationAsync(
            new HashSet<ApplicationPermissionId> { ApplicationPermissionIds.EventsSubscribe, ApplicationPermissionIds.LibraryChangesRead });
        var hash = _approvals.PreviewWebhook(new Uri(Url), [offer.EventType], false, "").StatementHash;

        await Assert.ThrowsAsync<ArgumentException>(
            () => _service.SaveAsync(applicationId, null, new(Url, [offer.EventType], false, true, null, hash), Administrator, default));
    }

    private async Task<Guid> CreateAutomationAsync(IReadOnlySet<ApplicationPermissionId> permissionIds)
    {
        var applicationId = Guid.NewGuid();
        await _applications.InsertApplicationAsync(new()
        {
            Id = applicationId,
            Name = "Webhook permission test",
            ApplicationType = ApplicationType.Automation,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        }, permissionIds.ToHashSet());
        return applicationId;
    }

    private Task<ApplicationWebhookSecretResponse> SaveAsync(Guid applicationId)
    {
        var hash = _approvals.PreviewWebhook(new Uri(Url), [EventType], false, "").StatementHash;
        return _service.SaveAsync(applicationId, null, new(Url, [EventType], false, true, null, hash), Administrator, default);
    }

    public void Dispose()
    {
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            try { File.Delete(file); }
            catch (IOException) { /* a temp file another handle still holds is left for the OS temp cleanup */ }
        }
    }

    private sealed class PublicDns : IWebhookDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") });
    }
}
