using System.Text.RegularExpressions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The sign-in limiter has no off switch for outside traffic (spec sign-in-without-email D4): every anonymous Dashboard sign-in route
/// counts the visitor's attempt through <c>RejectIfTooManyAttempts</c> before it does anything else, that call goes to the limiter's
/// per-address count, and nothing in the limiter or its registration can be turned off by a setting.
/// </summary>
public sealed partial class OutsideSignInGuardrailTests
{
    private static readonly string RepoRoot =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static readonly string WebRoot = Path.Combine(RepoRoot, "src", "MediaEngine.Web");

    /// <summary>
    /// Anonymous routes under /auth that take no guess, with the reason each is not counted. Nothing may be added here for a route
    /// that checks a password, a code, a passkey, an invitation or a ticket.
    /// </summary>
    private static readonly Dictionary<string, string> NotCounted = new(StringComparer.Ordinal)
    {
        ["GET /auth/login"] = "Draws the form. Signing in without a password is only attempted for this computer or the home network, and the Engine decides.",
        ["GET /auth/recover"] = "Draws the recovery form; the guess is the POST, which is counted.",
        ["GET /auth/change-password"] = "Draws the form for a person already signed in with a temporary password; the POST is counted.",
        ["GET /auth/external/{providerId}"] = "Hands the visitor to the linked provider's own page; the provider checks them and the Engine decides on return.",
    };

    [Fact]
    public void EveryAnonymousSignInRoute_CountsTheVisitorsAttempt_OrIsListedWithItsReason()
    {
        var uncounted = new List<string>();
        var seen = 0;
        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            var routes = RouteStart().Matches(text);
            for (var index = 0; index < routes.Count; index++)
            {
                var route = routes[index];
                var end = index + 1 < routes.Count ? routes[index + 1].Index : text.Length;
                var block = text[route.Index..end];
                var path = route.Groups["path"].Value.Trim('"');
                var isAuth = path.StartsWith("/auth", StringComparison.Ordinal) || path.Contains("CallbackPath", StringComparison.Ordinal);
                if (!isAuth || !block.Contains(".AllowAnonymous()", StringComparison.Ordinal))
                {
                    continue;
                }

                seen++;
                var name = $"{route.Groups["verb"].Value.ToUpperInvariant()} {path}";
                if (!block.Contains("RejectIfTooManyAttempts(", StringComparison.Ordinal) && !NotCounted.ContainsKey(name))
                {
                    uncounted.Add($"{name} ({Path.GetFileName(file)})");
                }
            }
        }

        Assert.True(seen >= 12, $"Expected to find the Dashboard's anonymous sign-in routes, found {seen}.");
        Assert.True(uncounted.Count == 0,
            "Anonymous sign-in routes that skip the per-address limiter (outside visitors could guess without being slowed): "
            + string.Join(", ", uncounted));
    }

    [Fact]
    public void TheNotCountedList_OnlyNamesRoutesThatStillExist()
    {
        var everything = string.Join('\n', SourceFiles().Select(File.ReadAllText));

        foreach (var name in NotCounted.Keys)
        {
            var parts = name.Split(' ', 2);
            var verb = parts[0] == "GET" ? "MapGet" : "MapPost";
            Assert.Contains($"{verb}(\"{parts[1]}\"", everything, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RejectIfTooManyAttempts_AlwaysAsksTheLimiter_WithNoSettingInTheWay()
    {
        var text = File.ReadAllText(Path.Combine(WebRoot, "Services", "Integration", "DashboardAuthenticationEndpoints.cs"));
        var start = text.IndexOf("public static IResult? RejectIfTooManyAttempts(", StringComparison.Ordinal);
        Assert.True(start >= 0, "RejectIfTooManyAttempts is gone.");
        var end = text.IndexOf("private const string InvalidInvitationMessage", start, StringComparison.Ordinal);
        var body = text[start..end];

        Assert.Contains("GetRequiredService<SignInAttemptLimiter>()", body, StringComparison.Ordinal);
        Assert.Contains("limiter.Acquire(context", body, StringComparison.Ordinal);
        Assert.Contains("SignInAttemptResult.TooManyAttempts", body, StringComparison.Ordinal);
        foreach (var switchLike in new[] { "Configuration", "Enabled", "Disabled", "IsDevelopment", "Environment", "GetService<" })
        {
            Assert.DoesNotContain(switchLike, body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheLimiterAndItsRegistration_HaveNoSwitch()
    {
        var limiter = File.ReadAllText(Path.Combine(WebRoot, "Services", "Integration", "SignInAttemptLimiter.cs"));
        foreach (var switchLike in new[] { "Enabled", "Disabled", "IConfiguration", "DashboardConfigurationReader", "IsDevelopment", "Environment.", "bool enabled" })
        {
            Assert.DoesNotContain(switchLike, limiter, StringComparison.Ordinal);
        }

        // The remote count must be real work, not a stub that answers "allowed" (that is how the limiter was once left off).
        Assert.Contains("TryAcquireCore(key, RemotePerMinute, RemoteTotalKey", limiter, StringComparison.Ordinal);

        var registration = File.ReadAllText(Path.Combine(WebRoot, "Startup", "DashboardEngineClientExtensions.cs"));
        Assert.Single(Regex.Matches(registration, @"AddSingleton<SignInAttemptLimiter>\(\)"));
        Assert.DoesNotMatch(@"if\s*\([^)]*\)\s*\{?\s*collection\.AddSingleton<SignInAttemptLimiter>", registration);
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(WebRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex(@"\.Map(?<verb>Get|Post)\(\s*(?<path>""[^""]*""|[A-Za-z]+\.CallbackPath)", RegexOptions.CultureInvariant)]
    private static partial Regex RouteStart();
}
