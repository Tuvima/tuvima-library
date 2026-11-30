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
    public void ReviewTrigger_HasExactlyTwentyConstants()
    {
        // Twenty on purpose: BatchEditFailed joined the nineteen so batch failures never merge into a pipeline conflict row.
        Assert.Equal(20, AllTriggers().Length);
    }
}
