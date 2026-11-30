using System.Buffers;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;

namespace MediaEngine.Web.Tests;

/// <summary>
/// A manual metadata save reaches the Dashboard under the same "MetadataHarvested" message as an automatic one. The
/// Dashboard registers one handler for that name, typed <see cref="MetadataHarvestedEvent"/>, so the manual save must
/// read the same way: through the real SignalR JSON protocol, the way the Engine writes it and the browser reads it.
/// </summary>
public sealed class ManualMetadataEditRealtimeTests
{
    [Fact]
    public void AManualSave_ReachesTheMetadataHarvestedHandler_WithTheItemIdAndTheChangedFields()
    {
        var itemId = Guid.NewGuid();

        var received = SendThroughSignalR(ManualSavePayload(itemId, ["title", "description"]));

        Assert.Equal(itemId, received.EntityId);
        Assert.Equal("user_manual", received.ProviderName);
        Assert.Equal(["title", "description"], received.UpdatedFields);
    }

    [Fact]
    public void AManualSave_ShowsItsChangedFieldsInTheDashboardActivityLog()
    {
        var state = new UniverseStateContainer();

        state.PushMetadataHarvested(SendThroughSignalR(ManualSavePayload(Guid.NewGuid(), ["title", "description"])));

        var entry = Assert.Single(state.ActivityLog);
        Assert.Contains("user_manual", entry.Summary);
        Assert.Contains("title, description", entry.Detail);
    }

    /// <summary>What the Engine's manual save publishes (item preferences and the metadata save).</summary>
    private static object ManualSavePayload(Guid itemId, string[] fields) =>
        new MetadataHarvestedEvent(itemId, "user_manual", fields);

    private static MetadataHarvestedEvent SendThroughSignalR(object payload)
    {
        var protocol = new JsonHubProtocol();
        var written = protocol.GetMessageBytes(new InvocationMessage(SignalREvents.MetadataHarvested, [payload]));

        var buffer = new ReadOnlySequence<byte>(written);
        Assert.True(protocol.TryParseMessage(ref buffer, new HandlerBinder(), out var message));
        var invocation = Assert.IsType<InvocationMessage>(message);
        return Assert.IsType<MetadataHarvestedEvent>(Assert.Single(invocation.Arguments));
    }

    /// <summary>Tells the protocol the one type the Dashboard's handler for "MetadataHarvested" asks for.</summary>
    private sealed class HandlerBinder : IInvocationBinder
    {
        public IReadOnlyList<Type> GetParameterTypes(string methodName) =>
            methodName == SignalREvents.MetadataHarvested ? [typeof(MetadataHarvestedEvent)] : [];

        public Type GetReturnType(string invocationId) => typeof(object);

        public Type GetStreamItemType(string streamId) => typeof(object);
    }
}
