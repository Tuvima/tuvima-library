using MediaEngine.Api.Realtime;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.Events;
using MediaEngine.Api.Services.Matching;
using MediaEngine.Application.EditSession;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion;
using MediaEngine.Ingestion.Services;
using MediaEngine.Providers.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Health pass WP5: a wiring mistake in a pipeline blueprint's helpers fails when the Engine starts, naming the blueprint and the
/// missing service, instead of the blueprint quietly doing less when it is used.
/// </summary>
public sealed class RequiredHelperStartupTests
{
    [Theory]
    [InlineData(typeof(IngestionEngine), typeof(IFileMoveInProgress))]
    [InlineData(typeof(RetailMatchWorker), typeof(IPinnedMatchGuard))]
    [InlineData(typeof(MediaEngine.Providers.Workers.WikidataBridge.BridgeQidFollowUp), typeof(IWorkIdentityReconciliationService))]
    [InlineData(typeof(RetailMatchWriter), typeof(EditorProviderNames))]
    [InlineData(typeof(MediaEngine.Ingestion.AutoOrganizeService), typeof(IFilingHold))]
    [InlineData(typeof(LibraryReconciliationService), typeof(ImportFilingJournal))]
    [InlineData(typeof(SignalREventPublisher), typeof(IActivityRunRecorder))]
    public void MissingRegistrationOfARequiredHelper_FailsEngineStartUpNamingBothServices(Type blueprint, Type missingHelper)
    {
        var services = EngineCompositionValidationTests.BuildFullComposition();
        services.RemoveAll(missingHelper);

        var failure = Assert.ThrowsAny<Exception>(() => services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }).Dispose());

        Assert.Contains(missingHelper.Name, failure.ToString(), StringComparison.Ordinal);
        Assert.Contains(blueprint.Name, failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingOptionsMonitor_FailsEngineStartUpNamingTheIngestionEngine()
    {
        var services = EngineCompositionValidationTests.BuildFullComposition();
        services.RemoveAll(typeof(Microsoft.Extensions.Options.IOptionsMonitor<>));

        var failure = Assert.ThrowsAny<Exception>(() => services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }).Dispose());

        Assert.Contains("IOptionsMonitor", failure.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(IngestionEngine), failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SignalREventPublisher_WithoutAnActivityRunRecorder_RefusesToBeBuiltInsteadOfSkippingTheRuns()
    {
        await using var sender = NewIdleSender();
        var projection = new ApplicationEventProjectionPublisher(
            new NoOpProducer(), new NoResolver(), NullLogger<ApplicationEventProjectionPublisher>.Instance, new NoVaultPaths());

        Assert.Throws<ArgumentNullException>(() =>
            new SignalREventPublisher(sender, projection, NullLogger<SignalREventPublisher>.Instance, null!));
    }

    [Fact]
    public async Task SignalREventPublisher_WithAnActivityRunRecorder_RecordsAQuietCloseWhenTheQueueGoesIdle()
    {
        await using var sender = NewIdleSender();
        var projection = new ApplicationEventProjectionPublisher(
            new NoOpProducer(), new NoResolver(), NullLogger<ApplicationEventProjectionPublisher>.Instance, new NoVaultPaths());
        var runs = new RecordingActivityRunRecorder();
        var publisher = new SignalREventPublisher(sender, projection, NullLogger<SignalREventPublisher>.Instance, runs);

        await publisher.PublishAsync("IngestionQueueProgress", new MediaEngine.Contracts.Ingestion.IngestionQueueProgressDto { State = "idle" });

        Assert.Equal(1, runs.QuietCloses);
    }

    // No connection is registered, so nothing is ever sent and the hub is never asked for its clients.
    private static LiveUpdateSender NewIdleSender() => new(
        new IdleHub(),
        new IntercomAudienceRegistry(),
        new NeverAskedAuthorizer(),
        NullLogger<LiveUpdateSender>.Instance,
        new LiveUpdateSenderOptions());

    private sealed class IdleHub : Microsoft.AspNetCore.SignalR.IHubContext<Intercom>
    {
        public Microsoft.AspNetCore.SignalR.IHubClients Clients => throw new NotSupportedException();

        public Microsoft.AspNetCore.SignalR.IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class NeverAskedAuthorizer : IIntercomAudienceAuthorizer
    {
        public ValueTask<bool> CanReceiveAsync<T>(
            IntercomAudienceConnection connection, string eventName, T payload, CancellationToken ct = default)
            where T : notnull => throw new NotSupportedException();
    }

    private sealed class NoOpProducer : MediaEngine.Domain.Events.IApplicationEventProducer
    {
        public Task PublishAsync(MediaEngine.Domain.Events.ApplicationEventDraft value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoResolver : MediaEngine.Domain.Events.IApplicationEventResourceResolver
    {
        public Task<MediaEngine.Domain.Events.ApplicationEventResourceProvenance?> ResolveAsync(Guid assetId, CancellationToken ct = default) =>
            Task.FromResult<MediaEngine.Domain.Events.ApplicationEventResourceProvenance?>(null);
    }
}
