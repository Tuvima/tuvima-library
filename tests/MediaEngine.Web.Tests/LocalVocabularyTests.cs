using MediaEngine.Contracts.Reading;
using MediaEngine.Web.Services.Playback;

namespace MediaEngine.Web.Tests;

public sealed class LocalVocabularyTests
{
    [Fact]
    public async Task OnlySelectedTermsSurviveTheTemporaryDictionaryLookup()
    {
        using var input = new StringReader("one\tfirst\nTwo\tsecond\nthree\tthird\nONE\tduplicate\nempty\t");
        var words = await LocalVocabulary.LookupAsync(input, ["ONE", "two", "empty"], default);
        Assert.Equal(2, words.Count);
        Assert.Equal("first", words["one"]);
        Assert.Equal("second", words["Two"]);
        Assert.NotNull(LocalVocabulary.Definition("Prologue", "en", []));
        Assert.Null(LocalVocabulary.Definition("Prologue", "fr", []));
    }

    [Fact]
    public void WordMeaningAndSourceArePrivateAndLanguageScoped()
    {
        var key = Guid.NewGuid();
        var at = new NotebookPosition(Seconds: 30, EndSeconds: 32);
        var save = LocalVocabulary.Save(" arc ", " story development ", "en", "Vocabulary", "v1", at, key);
        Assert.Equal(at, save.Position);
        Assert.Equal("v1", save.ContentHash);
        Assert.Equal(key.ToString("D"), save.ExternalId);
        Assert.Equal("Vocabulary", Assert.Single(save.Details!.Collections!));
        var item = new NotebookItem(Guid.NewGuid(), "annotation", Guid.NewGuid(), "Example", "Movie", Guid.NewGuid(),
            "v1", "today", save, save.Details!, null, "revision", []);
        Assert.Equal("story development", LocalVocabulary.Definition("ARC", "en", [item]));
        Assert.Null(LocalVocabulary.Definition("ARC", "fr", [item]));
        Assert.Null(LocalVocabulary.Definition("ARC", "en", []));
    }
}
