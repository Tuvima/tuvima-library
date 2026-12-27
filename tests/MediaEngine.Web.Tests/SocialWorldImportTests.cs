using Bunit;
using MediaEngine.Contracts.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class SocialWorldImportTests : AsyncBunitContext
{
    [Fact]
    public void PreviewNeedsExplicitEditionConfirmationAndCancelDiscardsIt()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        var source = new WorldSource(Guid.NewGuid(), "Leviathan Wakes · EPUB", true);
        var preview = new WorldReview("expanse", "fixture", 3, "digest",
            [new("one", "Leviathan Wakes", "novels", "en", "edition")],
            ["Captain"], ["Holden · Executive officer · Canterbury", "Check the crew list here · reader"],
            ["Local correction"], "proof", false);
        var writes = 0;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.ReadWorldAsync), _ => Task.FromResult(new PrivateWorld("local", null, [])));
            stub.SetHandler(nameof(IEngineApiClient.TransferWorldAsync), args =>
            {
                Assert.Equal(source.Asset, args![0]);
                var request = Assert.IsType<WorldTransfer>(args[1]);
                Assert.Equal("local", request.Version);
                Assert.Equal(new byte[] { 1, 2, 3 }, request.Package!.File);
                if (request.Package.Confirm != null)
                {
                    Assert.Equal("proof", request.Package.Confirm);
                    writes++;
                }
                return Task.FromResult(new PrivateWorld("local", null, [], Review: preview with { Unchanged = writes > 0 }));
            });
        }));
        var cut = Render<SocialWorldImport>(p => p.Add(x => x.Source, source));
        AngleSharp.Dom.IElement Button(string text) =>
            cut.FindAll("button").Single(b => b.TextContent.Trim() == text);
        void Review()
        {
            cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromBinary([1, 2, 3], "World.json"));
            Button("Check file and compare").Click();
            Assert.Contains("Executive officer", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Check the crew list here", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Local correction", cut.Markup, StringComparison.Ordinal);
            Assert.True(Button("Import for me").HasAttribute("disabled"));
        }
        Review();
        Button("Cancel").Click();
        Assert.DoesNotContain("Executive officer", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(0, writes);
        Review();
        cut.Find("input[type=checkbox]").Change(true);
        Button("Import for me").Click();
        Assert.Equal(1, writes);
    }
}
