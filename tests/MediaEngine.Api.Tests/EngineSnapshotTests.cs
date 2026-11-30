using System.Reflection;
using MediaEngine.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Three snapshots of what the Engine exposes and wires together (health pass WP16, Gate B): the app's ingredient list,
/// every Engine action with its permission rule and rate limit, and the background services in start order. Each is
/// compared with a checked-in file under <c>Fixtures/</c>; any difference fails with the added and removed lines.
/// Moving code between modules changes the module part of a name and nothing else, so a move shows up here as a rename
/// the reviewer can read. Accept an intended change with <c>tools/Update-EngineSnapshots.ps1</c>.
/// </summary>
public sealed class EngineSnapshotTests
{
    private const string IngredientListFile = "engine-ingredient-list.approved.txt";
    private const string ActionListFile = "engine-actions.approved.txt";
    private const string BackgroundServiceFile = "engine-background-services.approved.txt";

    // Mapped in Program.cs after the endpoint modules, so the registration-only host never sees them
    // (EngineActionInventoryTests.ProgramStillMapsTheHealthChecks keeps the addresses honest).
    private static readonly string[] ProgramMappedActions =
    [
        $"ANY\t/health\tpolicy {AuthPolicies.Administrator}\t-",
        "ANY\t/health/live\tanonymous\t-",
        $"ANY\t/health/ready\tpolicy {AuthPolicies.Administrator}\t-",
    ];

    [Fact]
    public void TheAppsIngredientList_MatchesTheApprovedSnapshot()
    {
        var services = EngineCompositionValidationTests.BuildFullComposition();

        EngineSnapshotApproval.Verify(IngredientListFile, IngredientList(services));
    }

    [Fact]
    public async Task EveryEngineAction_KeepsItsVerbAddressPermissionRuleAndRateLimit()
    {
        EngineSnapshotApproval.Verify(ActionListFile, await ActionListAsync());
    }

    [Fact]
    public async Task TheActionSnapshot_ListsExactlyTheActionsInTheCallerInventory()
    {
        var snapshot = (await ActionListAsync()).Split('\n')
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => string.Join('\t', line.Split('\t').Take(2)))
            .ToHashSet(StringComparer.Ordinal);
        var inventory = File.ReadAllLines(Path.Combine(FindRepositoryRoot(), "tests", "MediaEngine.Api.Tests", "EngineActionInventory.tsv"))
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => string.Join('\t', line.Split('\t').Take(2)))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(inventory.Order(StringComparer.Ordinal), snapshot.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheBackgroundServices_StartInTheApprovedOrder()
    {
        var services = EngineCompositionValidationTests.BuildFullComposition();

        EngineSnapshotApproval.Verify(BackgroundServiceFile, await BackgroundServiceListAsync(services));
    }

    [Fact]
    public void TheIngredientListSnapshot_IsTheSameWhenBuiltTwice()
    {
        var first = IngredientList(EngineCompositionValidationTests.BuildFullComposition());
        var second = IngredientList(EngineCompositionValidationTests.BuildFullComposition());

        Assert.Equal(first, second);
        Assert.DoesNotContain(Path.GetTempPath(), first, StringComparison.Ordinal);
    }

    [Fact]
    public void ASnapshotDifference_IsDescribedAsAddedAndRemovedLines()
    {
        var described = EngineSnapshotApproval.Describe("a\nb\nc\nd\n", "a\nc\nb\nd\ne\n");

        Assert.Contains("added", described, StringComparison.Ordinal);
        Assert.Contains("- (line 2) b", described, StringComparison.Ordinal);
        Assert.Contains("+ (line 3) b", described, StringComparison.Ordinal);
        Assert.Contains("+ (line 5) e", described, StringComparison.Ordinal);
        Assert.DoesNotContain("(line 1)", described, StringComparison.Ordinal);
    }

    internal static string IngredientList(IServiceCollection services)
    {
        var lines = services
            .Where(descriptor => IsEngineOwned(descriptor))
            .Select((descriptor, index) => (Key: TypeText(descriptor.ServiceType), Index: index, Line: Describe(descriptor)))
            // Stable by registration order within one service type: that order decides which registration wins.
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Line)
            .ToList();

        return string.Join('\n',
        [
            "# The app's ingredient list: every Engine registration as lifetime, service, then what implements it.",
            "# Registrations of one service keep their registration order. Framework-only registrations are not listed.",
            "# Accept an intended change with tools/Update-EngineSnapshots.ps1 (see its header for the manual copy).",
            $"# {lines.Count} registrations",
            .. lines,
        ]);
    }

    internal static async Task<string> BackgroundServiceListAsync(IServiceCollection services)
    {
        await using var provider = services.BuildServiceProvider();
        var started = provider.GetServices<IHostedService>()
            .Select((service, index) => $"{index + 1:000}  {TypeText(service.GetType())}")
            .ToList();

        return string.Join('\n',
        [
            "# The background services in the order the host starts them (registration order).",
            "# Accept an intended change with tools/Update-EngineSnapshots.ps1 (see its header for the manual copy).",
            $"# {started.Count} background services",
            .. started,
        ]);
    }

    internal static async Task<string> ActionListAsync()
    {
        await using var app = MappedEndpointInventoryTests.BuildEndpointOnlyApplication();
        var rows = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint =>
            {
                var permission = PermissionRule(endpoint);
                var rateLimit = RateLimit(endpoint);
                return (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                    .Select(method => (Verb: method, Address: endpoint.RoutePattern.RawText ?? string.Empty, Permission: permission, RateLimit: rateLimit));
            })
            .Select(row => $"{row.Verb}\t{row.Address}\t{row.Permission}\t{row.RateLimit}")
            .Concat(ProgramMappedActions)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        return string.Join('\n',
        [
            "# Every Engine action: verb, address as mapped, permission rule, rate limit (tab separated).",
            "# Permission rule: anonymous, or policy <name>, or a requirement with its settings; 'none' means no rule at all.",
            "# Rate limit: the named limiter, 'disabled', or '-' for the global limiter only.",
            "# Accept an intended change with tools/Update-EngineSnapshots.ps1 (see its header for the manual copy).",
            $"# {rows.Count} actions",
            .. rows,
        ]);
    }

    private static string PermissionRule(RouteEndpoint endpoint)
    {
        var parts = new List<string>();
        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            parts.Add("anonymous");
        }

        foreach (var data in endpoint.Metadata.OfType<IAuthorizeData>())
        {
            if (!string.IsNullOrWhiteSpace(data.Policy))
            {
                parts.Add($"policy {data.Policy}");
            }

            if (!string.IsNullOrWhiteSpace(data.Roles))
            {
                parts.Add($"roles {data.Roles}");
            }

            if (!string.IsNullOrWhiteSpace(data.AuthenticationSchemes))
            {
                parts.Add($"schemes {data.AuthenticationSchemes}");
            }
        }

        foreach (var policy in endpoint.Metadata.OfType<AuthorizationPolicy>())
        {
            foreach (var requirement in policy.Requirements)
            {
                parts.Add(RequirementText(requirement));
            }
        }

        return parts.Count == 0 ? "none" : string.Join(" + ", parts);
    }

    private static string RequirementText(IAuthorizationRequirement requirement)
    {
        var type = requirement.GetType();
        var name = type.Name.EndsWith("Requirement", StringComparison.Ordinal) ? type.Name[..^"Requirement".Length] : type.Name;
        var settings = type
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.GetIndexParameters().Length == 0)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => $"{property.Name}={property.GetValue(requirement)}")
            .ToList();
        return settings.Count == 0 ? name : $"{name}({string.Join(", ", settings)})";
    }

    private static string RateLimit(RouteEndpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
        {
            return "disabled";
        }

        var named = endpoint.Metadata.OfType<EnableRateLimitingAttribute>()
            .Select(attribute => attribute.PolicyName ?? "(unnamed)")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        return named.Count == 0 ? "-" : string.Join(",", named);
    }

    private static bool IsEngineOwned(ServiceDescriptor descriptor) =>
        IsEngineType(descriptor.ServiceType)
        || OwnerOf(descriptor) is { } owner && IsEngineAssembly(owner);

    private static bool IsEngineType(Type type) =>
        IsEngineAssembly(type.Assembly)
        || (type.IsGenericType && type.GetGenericArguments().Any(IsEngineType));

    // Registrations made by the test project itself (its own lifetime stand-in, the composition-root lambdas) are not Engine code.
    private static bool IsEngineAssembly(Assembly assembly) =>
        assembly != typeof(EngineSnapshotTests).Assembly
        && assembly.GetName().Name?.StartsWith("MediaEngine.", StringComparison.Ordinal) == true;

    private static Assembly? OwnerOf(ServiceDescriptor descriptor)
    {
        if (descriptor.IsKeyedService)
        {
            return descriptor.KeyedImplementationType?.Assembly
                ?? descriptor.KeyedImplementationInstance?.GetType().Assembly
                ?? descriptor.KeyedImplementationFactory?.Method.DeclaringType?.Assembly;
        }

        return descriptor.ImplementationType?.Assembly
            ?? descriptor.ImplementationInstance?.GetType().Assembly
            ?? descriptor.ImplementationFactory?.Method.DeclaringType?.Assembly;
    }

    private static string Describe(ServiceDescriptor descriptor)
    {
        var key = descriptor.IsKeyedService ? $" [key {descriptor.ServiceKey}]" : string.Empty;
        string implementation;
        if (descriptor.IsKeyedService
            ? descriptor.KeyedImplementationType is not null
            : descriptor.ImplementationType is not null)
        {
            implementation = TypeText((descriptor.IsKeyedService ? descriptor.KeyedImplementationType : descriptor.ImplementationType)!);
        }
        else if ((descriptor.IsKeyedService ? descriptor.KeyedImplementationInstance : descriptor.ImplementationInstance) is { } instance)
        {
            implementation = $"instance of {TypeText(instance.GetType())}";
        }
        else
        {
            var factory = descriptor.IsKeyedService ? descriptor.KeyedImplementationFactory?.Method : descriptor.ImplementationFactory?.Method;
            implementation = $"factory in {FactoryOwner(factory)}";
        }

        return $"{descriptor.Lifetime,-9} {TypeText(descriptor.ServiceType)}{key} -> {implementation}";
    }

    // A lambda lives in a compiler-generated nested class; the readable owner is the class that holds the registration.
    private static string FactoryOwner(MethodInfo? method)
    {
        var owner = method?.DeclaringType;
        while (owner is { DeclaringType: not null } && owner.Name.Contains('<', StringComparison.Ordinal))
        {
            owner = owner.DeclaringType;
        }

        return owner is null || owner.Assembly == typeof(EngineSnapshotTests).Assembly
            ? "the composition root"
            : TypeText(owner);
    }

    internal static string TypeText(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.FullName ?? type.Name;
        }

        var definition = type.GetGenericTypeDefinition().FullName ?? type.Name;
        var name = definition[..definition.IndexOf('`', StringComparison.Ordinal)];
        var arguments = type.IsGenericTypeDefinition
            ? new string(',', type.GetGenericArguments().Length - 1)
            : string.Join(", ", type.GetGenericArguments().Select(TypeText));
        return $"{name}<{arguments}>";
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
