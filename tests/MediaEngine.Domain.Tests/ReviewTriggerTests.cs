using System.Reflection;
using MediaEngine.Domain.Constants;

namespace MediaEngine.Domain.Tests;

public sealed class ReviewTriggerTests
{
    private static string[] AllTriggers() =>
        typeof(ReviewTrigger)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

    [Fact]
    public void ReviewTrigger_HasExactlyTwentyOneConstants()
    {
        // Twenty-one on purpose: BatchEditFailed joined the nineteen so batch failures never merge into a pipeline conflict row, and
        // KeptFixTargetGone joined them so a restored fix that could not be put back is never closed as superseded by a later match.
        Assert.Equal(21, AllTriggers().Length);
    }
}
