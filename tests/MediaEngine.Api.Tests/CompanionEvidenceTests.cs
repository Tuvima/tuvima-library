using System.Text.Json;
using MediaEngine.Application.Enrichment;

namespace MediaEngine.Api.Tests;

public sealed class CompanionEvidenceTests
{
    [Theory]
    [InlineData(1427, false, false)]
    [InlineData(1428, true, false)]
    [InlineData(1430, true, true)]
    [InlineData(1092, false, false)]
    public async Task CompletedCueAndReviewedRelationshipHaveIndependentRevealTimes(long second, bool mention, bool relationship)
    {
        var scope = new CompanionBoundary(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "cut", "world", 1, 1, 1, false, "en", 0);
        var facts = new CompanionFact[]
        {
            new("mention", true, true, 1427, "en", 1428, 0),
            new("relationship", true, true, 1430)
        };
        foreach (var fact in facts)
        {
            var turn = new CompanionTurn(scope, "Question marker", [fact], second, true, false);
            var expected = fact.Statement == "mention" ? mention : relationship;
            var sent = false;
            var answer = await turn.RunAsync(false, () => (scope, second), (_, _) =>
            {
                sent = true;
                return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { reference = "f0" }));
            }, default);
            Assert.Equal(expected, sent);
            Assert.Equal(expected ? fact.Statement : null, answer);
        }
    }

    [Fact]
    public async Task CancellationDiscardsAPendingAnswerAndNeverRetries()
    {
        var scope = new CompanionBoundary(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "cut", "world", 1, 1, 1, false, "en", 0);
        var turn = new CompanionTurn(scope, "Question marker", [new("Allowed", true, true, 0)], 1, false, false);
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var pending = turn.RunAsync(false, () => (scope, 1), (_, _) =>
        {
            calls++;
            return completion.Task;
        }, cancellation.Token);
        await cancellation.CancelAsync();
        Assert.Null(await pending);
        completion.SetResult(JsonSerializer.SerializeToElement(new { reference = "f0" }));
        Assert.Equal(1, calls);
    }
}
