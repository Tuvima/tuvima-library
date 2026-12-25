using Dapper;
using MediaEngine.Application.Enrichment.WorldDrafts;

namespace MediaEngine.Api.Tests;

public sealed partial class WorldDraftJourneyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewRequiresCurrentEngineRun(bool legacy)
    {
        Seed();
        await Call(new("Configure", Enabled: true));
        var preview = await Call(new("Preview"));
        using var sql = _db.CreateConnection();
        Assert.Equal(1, sql.Execute("""
            UPDATE private_world_drafts
            SET state = CASE WHEN @legacy THEN json_remove(state, '$.PreviewRun')
                             ELSE json_set(state, '$.PreviewRun', @previous) END
            WHERE profile_id = @owner AND slot = @slot
            """, new { legacy, previous = Guid.NewGuid().ToString(), owner = _owner, slot = "asset/" + _asset }));

        Assert.Equal("Expired", (await Call(new("Read"))).Stage);
        Assert.Equal("Expired", (await Call(new("Send", preview.Version))).Stage);
        var fresh = await Call(new("Preview", preview.Version));
        Assert.Equal("Preview", fresh.Stage);
        Assert.NotEqual(preview.Version, fresh.Version);
        Assert.Equal("Stale", (await Call(new("Send", preview.Version))).Stage);
        Assert.Equal(0, _fake.Calls);
        Assert.Equal("Review", (await Call(new("Send", fresh.Version))).Stage);
        Assert.Equal(1, _fake.Calls);
    }

    [Theory]
    [InlineData("Unloaded", "Unsent")]
    [InlineData("Refused", "Rejected")]
    [InlineData("MissingChoices", "Invalid")]
    [InlineData("MissingContent", "Invalid")]
    public async Task KnownFailuresRemainSafeOnReopen(string failure, string reason)
    {
        Seed();
        _fake = new(new(_fixture with { LocalOnly = true, Default = "LM Studio", Failure = failure }));
        await Call(new("Configure", Enabled: true));
        var preview = await Call(new("Preview"));
        var result = await Call(new("Send", preview.Version));
        Assert.Equal("Failed", result.Stage);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(reason, (await Call(new("Read"))).Reason);
        Assert.Null(result.Error);
        Assert.Empty(result.Rows!);
        Assert.Equal(0, result.Ceiling);
        Assert.Equal("Stale", (await Call(new("Send", preview.Version))).Stage);
        Assert.Equal("Preview", (await Call(new("Preview", result.Version))).Stage);
        Assert.Equal(1, _fake.Calls);
        Assert.Empty((await Guide()).Links);
    }
}
