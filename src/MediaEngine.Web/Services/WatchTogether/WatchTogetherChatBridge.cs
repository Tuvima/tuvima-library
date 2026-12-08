using Microsoft.JSInterop;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// The only members the browser's chat client (<c>wwwroot/js/watch-together-chat.js</c>) may call. None of them carries chat text: a seat ticket request,
/// "something happened" events (joined, someone came or left, a refusal, the room closing) and the id, seat and name of the message whose options were
/// opened. The room's messages are drawn by the browser itself.
/// </summary>
public sealed class WatchTogetherChatBridge(WatchTogetherChatState chat)
{
    [JSInvokable]
    public Task<WatchTogetherChatSeatReply> RequestSeatAsync() => chat.RequestSeatAsync();

    [JSInvokable]
    public Task OnChatEventAsync(string kind, string? value, int count)
    {
        chat.ApplyClientEvent(kind, value, count);
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnMessageMenuAsync(string messageId, string seat, string name)
    {
        chat.OpenMenu(messageId, seat, name);
        return Task.CompletedTask;
    }
}
