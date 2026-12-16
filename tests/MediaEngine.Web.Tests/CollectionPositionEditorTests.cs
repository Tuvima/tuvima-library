using Bunit;
using MediaEngine.Domain.Services;
using MediaEngine.Web.Components.Collections;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class CollectionPositionEditorTests : AsyncBunitContext
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectionGroupingDragKeyboardAndSeparationUseTheSamePositions(bool dynamic)
    {
        Services.AddLogging();
        Services.AddLocalization();
        JSInterop.Mode = JSRuntimeMode.Loose;
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        Guid[][]? saved = null;
        CollectionPositionEditor.Member[] members =
        [
            new(a, "Dune", "Book", null), new(b, "Dune Messiah", "Book", null), new(c, "Dune", "Audiobook", null)
        ];
        var cut = Render<CollectionPositionEditor>(p => p.Add(x => x.Members, members)
            .Add(x => x.Dynamic, dynamic)
            .Add(x => x.PositionsChanged, rows => { saved = rows; }));
        Assert.Empty(cut.FindAll("[aria-label='Group selected items']"));
        cut.FindAll("input")[0].Change(true);
        cut.FindAll("input")[2].Change(true);
        cut.Find("[aria-label='Group selected items']").Click();
        Assert.Equal([a, c], saved![0]);
        Assert.Single(cut.FindAll("[data-playback-tooltip='Split group']"));
        await cut.InvokeAsync(() => cut.Instance.OnDropAsync(0, 0, 0, 2));
        Assert.Equal([a, c], saved![1]);
        cut.FindAll("[data-vo-handle]")[1].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal([a, c], saved![0]);
        cut.Find("[aria-label='Split group 1']").Click();
        Assert.Equal(3, saved!.Length);
        Assert.Equal([a, c, b], saved.SelectMany(row => row));
        cut.Render(p => p.Add(x => x.Positions, new Guid[][] { new[] { a, c }, new[] { b } }));
        cut.Find("[aria-label='Separate Dune (Book) from group']").Click();
        Assert.Equal([c, a, b], saved!.SelectMany(row => row));
        cut.Find("[aria-label='More actions for position 1']").Click();
        cut.Find("select").Change("2");
        Assert.Equal([a, b, c], saved!.SelectMany(row => row));
    }

    [Fact]
    public void ANewFormatJoinsAnArrangedBookUntilSplitButAmbiguousFormatsStaySeparate()
    {
        var book = Guid.NewGuid();
        var audio = Guid.NewGuid();
        var film = Guid.NewGuid();
        (Guid, string?, string)[] members = [(book, "Q123", "Books"), (film, "Q123", "Movies"), (audio, "Q123", "Audiobooks")];
        var rows = CollectionPositions.ArrangeFormats(members, [[film], [book]]);
        Assert.Equal([film], rows[0]);
        Assert.Equal([book, audio], rows[1]);
        Assert.Equal(3, CollectionPositions.ArrangeFormats(members, [[film], [audio], [book]]).Count);
        Assert.Equal(4, CollectionPositions.ArrangeFormats([.. members, (Guid.NewGuid(), "Q123", "Books")], null).Count);
        Assert.Equal(2, CollectionPositions.ArrangeFormats([(book, null, "Books"), (audio, null, "Audiobooks")], null).Count);
    }

    [Fact]
    public void NewAndReturningMatchesKeepTheirRuleSlotsWithoutResurrectingAbsentTitles()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var added = Guid.NewGuid();
        Guid[][] saved = [[c, a], [b]];
        var rows = CollectionPositions.Arrange([a, added, b, c], saved);
        Assert.Equal([c, a], rows[0]);
        Assert.Equal(added, Assert.Single(rows[1]));
        Assert.Equal([a, added, b], CollectionPositions.Arrange([a, added, b], saved).SelectMany(row => row));
    }
}
