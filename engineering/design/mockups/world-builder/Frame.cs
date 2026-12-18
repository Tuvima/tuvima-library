using System.Collections.Generic;
using System.IO;
using MediaEngine.Web.Components.Editor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Icon = MediaEngine.Web.Components.Shared.AppMaterialIcons.Outlined;

// Render the real Dashboard frame. The mock supplies only the projected slots and offline actions.
var services = new ServiceCollection();
services.AddLogging().AddLocalization().AddSingleton<NavigationManager, PreviewNavigation>();
await using var provider = services.BuildServiceProvider();
await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
static RenderFragment Slot(string id) => b => b.AddMarkupContent(0, $"<div id=\"{id}\"></div>");
EditorWindowChrome.Tab[] tabs = [
    new("Overview", "Overview", Icon.Dashboard),
    new("Media", "Media", Icon.LibraryBooks),
    new("World", "World", Icon.Public),
    new("Stories", "Stories", Icon.AutoStories),
    new("Sources", "Sources", Icon.Link),
    new("History", "History", Icon.History)
];
await renderer.Dispatcher.InvokeAsync(async () =>
{
    var args = ParameterView.FromDictionary(new Dictionary<string, object?> {
        ["Framed"] = true, ["Tabs"] = tabs, ["ActiveKey"] = "World",
        ["ItemHeader"] = Slot("identity"), ["Where"] = Slot("audience"), ["Body"] = Slot("workspace")
    });
    var frame = await renderer.RenderComponentAsync<EditorWindowChrome>(args);
    Directory.CreateDirectory(".tmp/world-render");
    await File.WriteAllTextAsync(".tmp/world-render/frame.html", frame.ToHtmlString());
});
sealed class PreviewNavigation : NavigationManager
{
    public PreviewNavigation() => Initialize("https://preview.invalid/", "https://preview.invalid/");
}
