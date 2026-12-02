using MediaEngine.Contracts.Editing;

namespace MediaEngine.Application.Tests;

/// <summary>Pins which edit-session changes can change what a file holds (pinned before the EditSession area moved, health pass WP25).</summary>
public sealed class EditSessionFileWriteRulesTests
{
    [Theory]
    [InlineData(EditSessionChangeKinds.Details, true)]
    [InlineData(EditSessionChangeKinds.Identity, true)]
    [InlineData(EditSessionChangeKinds.Artwork, true)]
    [InlineData(EditSessionChangeKinds.Relationship, false)]
    [InlineData(EditSessionChangeKinds.FileMove, false)]
    [InlineData(EditSessionChangeKinds.ExtraMove, false)]
    [InlineData(EditSessionChangeKinds.SiblingMatch, false)]
    [InlineData(EditSessionChangeKinds.ChildRematch, false)]
    [InlineData(EditSessionChangeKinds.VideoSeries, false)]
    [InlineData(EditSessionChangeKinds.VideoOrder, false)]
    [InlineData(EditSessionChangeKinds.VideoRename, false)]
    [InlineData(EditSessionChangeKinds.ThingAdd, false)]
    [InlineData(EditSessionChangeKinds.SupportingFiles, false)]
    public void OnlyDetailsIdentityAndArtworkChangesChangeAFilesContent(string kind, bool changesContent)
    {
        var change = new EditSessionChange { Id = "c1", Kind = kind };

        Assert.Equal(changesContent, EditSession.EditSessionFileWriteRules.ChangesFileContent(change));
    }

    [Fact]
    public void TheWriteListTrigger_IsTheManualOverrideName()
    {
        Assert.Equal("manual_override", EditSession.EditSessionFileWrites.Trigger);
    }
}
