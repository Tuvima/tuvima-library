using System.Reflection;
using System.Runtime.CompilerServices;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Matching;
using MediaEngine.Application.Pipeline;
using MediaEngine.Ingestion;
using MediaEngine.Providers.Workers;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Health pass WP5 (D8, D12). A service helper that a blueprint accepts as optional makes the blueprint quietly do less when the helper
/// is missing, so a wiring mistake shows up as missing behaviour in use instead of an error at start-up. This suite counts every optional
/// service helper in the Engine projects and fails when the number rises; the blueprints named by WP5 must have none (bar the one
/// helper listed in <c>OptionalByDesign</c>, with its reason).
///
/// What counts as an optional service helper: a constructor parameter (public or internal; primary constructors included) that
/// <list type="bullet">
/// <item>is declared nullable (<c>IFoo? foo</c>) or defaults to <c>null</c>, and</item>
/// <item>has a class or interface type declared in a <c>MediaEngine.*</c> namespace.</item>
/// </list>
/// Left out on purpose: loggers, options, delegates, <c>CancellationToken</c>, <c>TimeProvider</c>, strings, collections, primitives and
/// any other type from <c>System</c> or <c>Microsoft</c> (none of those is a service of ours); records (plain data, not a service); and
/// blueprints that are themselves records, exceptions, attributes, delegates or compiler-generated.
///
/// The recorded offenders live in <c>OptionalServiceHelperGuardrailBaseline.txt</c>. Fix the code, not the guardrail: make the helper
/// required and remove its line. The baseline only ever shrinks.
/// </summary>
public sealed class OptionalServiceHelperGuardrailTests
{
    /// <summary>Optional service helpers across the Engine projects when WP5 was built (416 before the named blueprints were fixed, less the by-design one).</summary>
    private const int RecordedOptionalHelperCount = 341;

    private const string BaselineFileName = "OptionalServiceHelperGuardrailBaseline.txt";

    // The blueprints WP5 made strict: no optional service helper may come back on any of them.
    private static readonly Type[] StrictBlueprints =
    [
        typeof(SignalREventPublisher),
        typeof(IngestionEngine),
        typeof(RetailMatchWorker),
        typeof(WikidataBridgeWorker),
        typeof(RetailMatchWriter),
        typeof(AutoOrganizeService),
        typeof(LibraryReconciliationService),
    ];

    // Optional by design, each with the reason. A helper listed here is not counted in the baseline; the list may only shrink.
    private static readonly Dictionary<string, string> OptionalByDesign = new(StringComparer.Ordinal)
    {
        ["MediaEngine.Ingestion.AutoOrganizeService(filingQueue)"] =
            "A mode, not a missing wire: with a filing queue a move waits for the next run (batched filing); without one the move happens at once "
            + "(folder conversion, merge and Import-folder callers rely on that). The Engine always registers the queue (BatchedFilingCompositionTests).",
    };

    [Fact]
    public void NamedPipelineBlueprints_TakeNoOptionalServiceHelpers_ExceptThoseOptionalByDesign()
    {
        var offenders = FindOptionalHelpers()
            .Where(offender => StrictBlueprints.Contains(offender.Blueprint) && !OptionalByDesign.ContainsKey(offender.Key))
            .Select(offender => offender.Key)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "These blueprints must take every service helper as required, so a wiring mistake fails at start-up instead of the work "
            + "quietly being skipped:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void OptionalServiceHelpers_NeverRiseAboveTheRecordedBaseline()
    {
        var baseline = ReadBaseline();
        var all = FindOptionalHelpers().Select(offender => offender.Key).ToHashSet(StringComparer.Ordinal);
        var offenders = all.Where(key => !OptionalByDesign.ContainsKey(key)).ToHashSet(StringComparer.Ordinal);

        var staleDesignEntries = OptionalByDesign.Keys.Where(key => !all.Contains(key)).ToList();
        Assert.True(
            staleDesignEntries.Count == 0,
            "These helpers are no longer optional; remove them from OptionalByDesign:" + Environment.NewLine + string.Join(Environment.NewLine, staleDesignEntries));

        var added = offenders.Except(baseline).OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.True(
            added.Count == 0,
            $"{added.Count} new optional service helper(s). A blueprint that accepts a service as optional quietly does less when it is "
            + "missing. Make the parameter required (no '?', no default) and register the service; do not add it to the baseline."
            + Environment.NewLine + string.Join(Environment.NewLine, added));

        var fixedAlready = baseline.Except(offenders).OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.True(
            fixedAlready.Count == 0,
            "These helpers are no longer optional (or no longer exist). Remove their lines from " + BaselineFileName
            + " so the count only ever goes down:" + Environment.NewLine + string.Join(Environment.NewLine, fixedAlready));

        Assert.True(
            offenders.Count <= RecordedOptionalHelperCount,
            $"Optional service helpers rose to {offenders.Count}; the recorded ceiling is {RecordedOptionalHelperCount}.");
        Assert.True(
            baseline.Count == RecordedOptionalHelperCount,
            $"{BaselineFileName} lists {baseline.Count} helper(s) but the recorded count is {RecordedOptionalHelperCount}; keep the two in step.");
    }

    private sealed record OptionalHelper(Type Blueprint, string Key);

    private static List<OptionalHelper> FindOptionalHelpers()
    {
        // Every Engine project (Contracts holds wire types only and is left out). They are all referenced by the Api project, so they load by name.
        var assemblies = new[]
        {
            "MediaEngine.Api", "MediaEngine.Application", "MediaEngine.Domain", "MediaEngine.Identity", "MediaEngine.Ingestion",
            "MediaEngine.Intelligence", "MediaEngine.Processors", "MediaEngine.Providers", "MediaEngine.Storage", "MediaEngine.AI",
            "MediaEngine.Plugins",
        }.Select(Assembly.Load).ToList();

        var nullability = new NullabilityInfoContext();
        var found = new List<OptionalHelper>();

        foreach (var assembly in assemblies)
        {
            foreach (var type in SafeGetTypes(assembly))
            {
                if (!IsBlueprintWeCount(type))
                {
                    continue;
                }

                foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    foreach (var parameter in constructor.GetParameters())
                    {
                        if (IsServiceType(parameter.ParameterType) && IsOptional(parameter, nullability))
                        {
                            found.Add(new OptionalHelper(type, $"{type.FullName}({parameter.Name})"));
                        }
                    }
                }
            }
        }

        return found
            .GroupBy(helper => helper.Key, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(helper => helper.Key, StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(type => type is not null).Cast<Type>();
        }
    }

    private static bool IsBlueprintWeCount(Type type)
    {
        if (type.IsAbstract
            || type.IsInterface
            || type.IsEnum
            || type.IsValueType
            || type.IsGenericTypeDefinition
            || type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
            || typeof(Delegate).IsAssignableFrom(type)
            || typeof(Exception).IsAssignableFrom(type)
            || typeof(Attribute).IsAssignableFrom(type))
        {
            return false;
        }

        return !IsRecord(type);
    }

    private static bool IsRecord(Type type) =>
        type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is not null;

    private static bool IsServiceType(Type type)
    {
        if (type.IsByRef)
        {
            type = type.GetElementType()!;
        }

        if (!(type.IsClass || type.IsInterface)
            || type == typeof(string)
            || type.IsArray
            || typeof(Delegate).IsAssignableFrom(type)
            || IsRecord(type))
        {
            return false;
        }

        var ns = type.Namespace ?? string.Empty;
        return ns == "MediaEngine" || ns.StartsWith("MediaEngine.", StringComparison.Ordinal);
    }

    private static bool IsOptional(ParameterInfo parameter, NullabilityInfoContext nullability)
    {
        if (parameter.HasDefaultValue && parameter.DefaultValue is null)
        {
            return true;
        }

        return nullability.Create(parameter).WriteState == NullabilityState.Nullable;
    }

    private static HashSet<string> ReadBaseline()
    {
        var path = Path.Combine(FindRepoRoot(), "tests", "MediaEngine.Api.Tests", BaselineFileName);
        Assert.True(File.Exists(path), "Missing optional service helper baseline " + BaselineFileName + ".");

        return File.ReadAllLines(path)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }
}
