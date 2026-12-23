using MediaEngine.Application.Enrichment.WorldDrafts;

namespace MediaEngine.Api.Tests;

public sealed class WorldFoundationPolicyTests
{
    [Fact]
    public void TwoIndependentPermittedRootsMustSupportTheSameExistingEntry()
    {
        var f = new WorldFixture(true);
        var packet = f.Packet;
        var s = packet.Scope;
        var policy = new LibraryDraftPolicy(s.Library, s.Profile, s.PolicyRevision, DraftMode.Verified);
        var batch = new DraftAutomation(policy);
        var key = Guid.NewGuid();
        var a = packet.Evidence["source1"] with { AuthorityRoot = key, AutomaticField = true, Value = "object" };
        var b = a with { Id = Guid.NewGuid(), AuthorityRoot = Guid.NewGuid() };
        packet.Items["item1"] = packet.Items["item1"] with { Kind = "object", Authority = "verified" };
        packet.Evidence["source1"] = a;
        var row = f.Changes.Rows[0] with { Evidence = [a.Id, b.Id], Kind = "object" };
        bool Allowed(WorldSource second, bool empty = true, bool locked = false)
        {
            packet.Evidence["source5"] = second;
            return batch.MayFill(row, packet, empty, locked, WorldFixture.Now);
        }
        Assert.True(Allowed(b));
        Assert.False(Allowed(b with { AuthorityRoot = key, Statement = "Second model repeats it" }));
        Assert.False(Allowed(b with { AutomaticField = false }));
        Assert.False(Allowed(b with { AuthorityRoot = null }));
        Assert.False(Allowed(b with { Subject = f.Holden }));
        Assert.False(Allowed(b with { Work = Guid.NewGuid() }));
        Assert.False(Allowed(b with { Expires = WorldFixture.Now }));
        Assert.False(Allowed(b with { Display = false }));
        Assert.False(Allowed(b with { Retain = false }));
        Assert.False(Allowed(b with { Target = "Another object" }));
        Assert.False(Allowed(b with { Value = "ship" }));
        Assert.False(Allowed(b, empty: false));
        Assert.False(Allowed(b, locked: true));
        Assert.False(new DraftAutomation(policy with { Mode = DraftMode.Off }).MayFill(row, packet, true, false, WorldFixture.Now));
        Assert.False(batch.MayFill(row with { Field = DraftField.Role }, packet, true, false, WorldFixture.Now));
        Assert.False(batch.MayFill(row with { Evidence = [a.Id, a.Id] }, packet, true, false, WorldFixture.Now));
        batch.Stop();
        Assert.False(Allowed(b));
    }

    [Fact]
    public void AuthorityMetadataNeverGoesToTheProvider()
    {
        var f = new WorldFixture();
        var key = Guid.NewGuid();
        var world = f.World with { Sources = f.World.Sources.Select(x => x with { AuthorityRoot = key, AutomaticField = true }).ToArray() };
        var output = DraftContract.Project(world, Destination.Hosted, WorldFixture.Now, 12288)!;
        Assert.DoesNotContain(key.ToString(), output.Input.GetRawText());
        Assert.DoesNotContain("automaticField", output.Input.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(f.Packet.Input.GetRawText(), output.Input.GetRawText());
    }
}
