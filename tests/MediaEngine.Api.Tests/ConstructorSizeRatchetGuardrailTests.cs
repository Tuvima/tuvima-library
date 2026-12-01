using System.Reflection;
using System.Runtime.CompilerServices;
using MediaEngine.Ingestion;
using MediaEngine.Providers.Workers;
using MediaEngine.Providers.Workers.Retail;
using MediaEngine.Providers.Workers.WikidataBridge;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The biggest blueprints in the Engine take their helpers in one constructor; a constructor that keeps growing is a part doing too much
/// (health pass WP20, decision D10). This records the largest constructor today and fails when any blueprint's constructor grows past it,
/// so a part that needs one more helper has to be split instead. Lower a ceiling when a blueprint shrinks; never raise one.
/// </summary>
public sealed class ConstructorSizeRatchetGuardrailTests
{
    // The most helpers any one Engine blueprint takes.
    private const int LargestConstructorInTheEngine = 21;

    // The three biggest pipeline parts (WP20): at most 15 helpers each once split; every part of the ingestion engine, of the retail matcher and of the Wikidata matcher is held to the same 15.
    private const int HelperLimitAfterTheSplit = 15;

    private static readonly string[] EngineAssemblies =
    [
        "MediaEngine.Api",
        "MediaEngine.Ingestion",
        "MediaEngine.Providers",
        "MediaEngine.Storage",
        "MediaEngine.Intelligence",
        "MediaEngine.Processors",
        "MediaEngine.Application",
    ];

    public static TheoryData<Type, int> ThePipelineParts => new()
    {
        { typeof(IngestionEngine), 14 },
        { typeof(RetailMatchWorker), 10 },
        { typeof(WikidataBridgeWorker), 5 },
    };

    [Theory]
    [MemberData(nameof(ThePipelineParts))]
    public void ABigPipelinePart_TakesNoMoreHelpersThanItsCeiling(Type part, int ceiling)
    {
        var largest = LargestConstructor(part);

        Assert.True(largest <= ceiling, $"{part.Name} takes {largest} helpers; its ceiling is {ceiling}. Split the part instead of adding a helper.");
    }

    public static TheoryData<Type> ThePartsOfTheIngestionEngine => new(
        typeof(IngestionEngine).Assembly.GetTypes()
            .Where(type => type.Namespace == "MediaEngine.Ingestion.Pipeline"
                && !type.IsNested
                && !(type.IsAbstract && type.IsSealed)
                && !type.IsInterface
                && !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .OrderBy(type => type.Name, StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(ThePartsOfTheIngestionEngine))]
    public void AnIngestionPart_TakesNoMoreThanFifteenHelpers(Type part)
    {
        var largest = LargestConstructor(part);

        Assert.True(largest <= HelperLimitAfterTheSplit, $"{part.Name} takes {largest} helpers; a part takes at most {HelperLimitAfterTheSplit}. Split it instead of adding a helper.");
    }

    public static TheoryData<Type> ThePartsOfTheRetailMatcher => new(
        typeof(RetailMatchWorker).Assembly.GetTypes()
            .Where(type => type.Namespace == "MediaEngine.Providers.Workers.Retail"
                && !type.IsNested
                && !(type.IsAbstract && type.IsSealed)
                && !type.IsInterface
                && !IsRecord(type)
                && !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .OrderBy(type => type.Name, StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(ThePartsOfTheRetailMatcher))]
    public void ARetailMatcherPart_TakesNoMoreThanFifteenHelpers(Type part)
    {
        var largest = LargestConstructor(part);

        Assert.True(largest <= HelperLimitAfterTheSplit, $"{part.Name} takes {largest} helpers; a part takes at most {HelperLimitAfterTheSplit}. Split it instead of adding a helper.");
    }

    public static TheoryData<Type> ThePartsOfTheWikidataMatcher => new(
        typeof(WikidataBridgeWorker).Assembly.GetTypes()
            .Where(type => type.Namespace == "MediaEngine.Providers.Workers.WikidataBridge"
                && !type.IsNested
                && !(type.IsAbstract && type.IsSealed)
                && !type.IsInterface
                && !IsRecord(type)
                && !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .OrderBy(type => type.Name, StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(ThePartsOfTheWikidataMatcher))]
    public void AWikidataMatcherPart_TakesNoMoreThanFifteenHelpers(Type part)
    {
        var largest = LargestConstructor(part);

        Assert.True(largest <= HelperLimitAfterTheSplit, $"{part.Name} takes {largest} helpers; a part takes at most {HelperLimitAfterTheSplit}. Split it instead of adding a helper.");
    }

    [Fact]
    public void NoEngineBlueprint_TakesMoreHelpersThanTheLargestOneToday()
    {
        var offenders = EngineTypes()
            .Select(type => (Type: type, Count: LargestConstructor(type)))
            .Where(item => item.Count > LargestConstructorInTheEngine)
            .OrderByDescending(item => item.Count)
            .Select(item => $"{item.Type.FullName}: {item.Count}")
            .ToList();

        Assert.True(offenders.Count == 0, "These blueprints take more helpers than the largest constructor recorded today (" + LargestConstructorInTheEngine + "): " + string.Join("; ", offenders));
    }

    [Fact]
    public void TheRecordedLargestConstructor_IsStillTheLargestInTheEngine()
    {
        // When the largest blueprint shrinks, lower the recorded number so the ratchet follows it down.
        var largest = EngineTypes().Max(LargestConstructor);

        Assert.True(
            largest == LargestConstructorInTheEngine,
            $"The largest Engine constructor takes {largest} helpers but the ratchet records {LargestConstructorInTheEngine}: lower {nameof(LargestConstructorInTheEngine)}.");
    }

    private static IEnumerable<Type> EngineTypes() => EngineAssemblies
        .Select(name => Assembly.Load(name))
        .SelectMany(assembly => assembly.GetTypes())
        .Where(type => type.IsClass
            && !type.IsAbstract
            && !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
            && !IsRecord(type));

    // A record's constructor is a data shape, not a part that does work.
    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null;

    private static int LargestConstructor(Type type) => type
        .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .Select(constructor => constructor.GetParameters().Length)
        .DefaultIfEmpty(0)
        .Max();
}
