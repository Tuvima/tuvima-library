using MediaEngine.Application.Canonical;
using MediaEngine.Application.ReadModels;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Application.Tests;

/// <summary>Pins the small rules behind the retail match and its parent-move preview (pinned before the ItemCanonical area moved, health pass WP25).</summary>
public sealed class RetailMatchRulesTests
{
    private static readonly CanonicalTargetPolicy Policy = new(
        "TV", "item", "show_episode",
        RequiredFieldKeys: ["show_name", "season_number"],
        SuggestedFieldKeys: ["episode_title"],
        BridgeIdKeys: ["tvdb_id"],
        QidFieldKeys: [],
        QueryFieldKeys: [],
        SearchRetail: true,
        SearchUniverse: false,
        AllowsTextOnly: false);

    [Fact]
    public void TheSelectedFields_AreTheAllowedKeysWithAValue_CaseInsensitively()
    {
        var required = new Dictionary<string, string> { ["SHOW_NAME"] = "Dark", ["season_number"] = "  ", ["other"] = "x" };
        var suggested = new Dictionary<string, string> { ["episode_title"] = "Secrets" };

        var selected = ItemCanonical.RetailMatchRules.GetSelectedRetailFields(Policy, required, suggested);

        Assert.Equal(2, selected.Count);
        Assert.Equal("Dark", selected["show_name"]);
        Assert.Equal("Secrets", selected["episode_title"]);
    }

    [Fact]
    public void TheSelectedBridgeIds_AreTheAllowedKeysWithAValue()
    {
        var ids = new Dictionary<string, string> { ["TVDB_ID"] = "123", ["imdb_id"] = "tt1", ["tvdb_episode_id"] = "" };

        var selected = ItemCanonical.RetailMatchRules.GetSelectedRetailBridgeIds(Policy, ids);

        Assert.Equal(["TVDB_ID"], selected.Keys.ToArray());
        Assert.Equal("123", selected["tvdb_id"]);
    }

    [Theory]
    [InlineData(null, "rev-2", false)]
    [InlineData("", "rev-2", false)]
    [InlineData("  ", "rev-2", false)]
    [InlineData("rev-2", "rev-2", false)]
    [InlineData("REV-2", "rev-2", true)]
    [InlineData("rev-1", "rev-2", true)]
    public void AnExpectedRevision_IsStaleOnlyWhenItIsGivenAndDiffers(string? expected, string current, bool stale)
    {
        Assert.Equal(stale, ItemCanonical.RetailMatchRules.HasStaleExpectedRevision(expected, current));
    }

    [Theory]
    [InlineData("move_child", true, true)]
    [InlineData("MOVE_CHILD", true, true)]
    [InlineData("move_child", false, false)]
    [InlineData("keep", true, false)]
    public void ARevisionIsRequired_OnlyForAMoveThatCanBeApplied(string action, bool canApply, bool required)
    {
        Assert.Equal(required, ItemCanonical.RetailMatchRules.RequiresExpectedRevision(Envelope(action, canApply)));
    }

    [Fact]
    public void TheMovePreview_CarriesTheLineageAndTheHierarchyAnswer()
    {
        var entity = Guid.NewGuid();
        var target = Guid.NewGuid();
        var currentParent = Guid.NewGuid();
        var targetParent = Guid.NewGuid();
        var targetRoot = Guid.NewGuid();
        var lineage = new WorkLineage(Guid.NewGuid(), Guid.NewGuid(), entity, currentParent, Guid.NewGuid(), WorkKind.Child, MediaType.TV);
        var hierarchy = new MembershipPreviewEnvelope(
            "move_child", "Old Show / S1", "New Show / S1", false, true, false, entity, targetRoot, targetParent, "Moves it.", null,
            SourceParentWillBeEmpty: true);

        var preview = ItemCanonical.RetailMatchRules.ToRetailMatchMovePreview(entity, target, "rev-2", "rev-1", lineage, hierarchy);

        Assert.Equal(entity, preview.EntityId);
        Assert.Equal(target, preview.IdentityTargetId);
        Assert.Equal("rev-2", preview.CurrentIdentityRevision);
        Assert.Equal("rev-1", preview.ExpectedIdentityRevision);
        Assert.Equal("move_child", preview.Action);
        Assert.True(preview.RequiresParentMoveConfirmation);
        Assert.True(preview.CanApply);
        Assert.Equal(currentParent, preview.CurrentParentEntityId);
        Assert.Equal(targetParent, preview.TargetParentEntityId);
        Assert.Equal(targetRoot, preview.TargetRootEntityId);
        Assert.Equal("Old Show / S1", preview.CurrentPath);
        Assert.Equal("New Show / S1", preview.TargetPath);
        Assert.True(preview.SourceParentWillBeEmpty);
        Assert.Equal("Moves it.", preview.Message);
        Assert.Null(preview.ConflictMessage);
    }

    private static MembershipPreviewEnvelope Envelope(string action, bool canApply) =>
        new(action, "a", "b", false, canApply, false, Guid.NewGuid(), Guid.NewGuid(), null, "m", null);
}
