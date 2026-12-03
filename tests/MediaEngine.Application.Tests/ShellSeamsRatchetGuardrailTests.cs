using System.Text.RegularExpressions;

namespace MediaEngine.Application.Tests;

/// <summary>
/// A service file may move into the Application module only when it no longer names the shell's security module, its request
/// and connection types, or web hosting (those stay in the shell; the Application module owns an interface for each seam and the
/// shell implements it). This records how many service files in the shell still lean on each of the three today and fails when
/// a number goes up. A file that gets its own interface lowers the number; the new, lower value is appended to the chain.
/// </summary>
public sealed class ShellSeamsRatchetGuardrailTests
{
    // Each ceiling is a chain of the values it has had, oldest first; the last is in force. A chain only ever goes down.

    // Service files that name the shell's security module (MediaEngine.Api.Security: who is asking, what they may see).
    private static readonly int[] FilesNamingTheSecurityModuleChain = [39, 38, 35, 31, 29, 27];

    // Service files that name the shell's request modules (MediaEngine.Api.Http, .Realtime and .Models).
    private static readonly int[] FilesNamingTheRequestModulesChain = [50, 46, 40, 24, 9, 7];

    // Service files that use web hosting types (ASP.NET namespaces, the request in flight, live-connection hubs).
    private static readonly int[] FilesUsingWebHostingChain = [29, 28];

    private static readonly Regex SecurityModule = new(@"\bMediaEngine\.Api\.Security\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RequestModules = new(@"\bMediaEngine\.Api\.(Http|Realtime|Models)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WebHostingTypes = new(
        @"\bMicrosoft\.AspNetCore\b|\bHttpContext\b|\bIHttpContextAccessor\b|\bIWebHostEnvironment\b|\bIFormFile\b|\bHubCallerContext\b|\bIHubContext\b|\bIResult\b|\bWebApplication\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void NoMoreServiceFiles_NameTheSecurityModule_ThanRecordedToday()
    {
        var files = Naming(SecurityModule);

        Assert.True(
            files.Count <= FilesNamingTheSecurityModuleChain[^1],
            $"{files.Count} shell service files name the security module (MediaEngine.Api.Security); the ratchet records {FilesNamingTheSecurityModuleChain[^1]}. Reach it through an interface the Application module owns: " + string.Join(", ", files));
        Assert.True(
            files.Count == FilesNamingTheSecurityModuleChain[^1],
            $"{files.Count} shell service files name the security module but the ratchet records {FilesNamingTheSecurityModuleChain[^1]}: append the lower number to {nameof(FilesNamingTheSecurityModuleChain)}.");
    }

    [Fact]
    public void NoMoreServiceFiles_NameTheRequestModules_ThanRecordedToday()
    {
        var files = Naming(RequestModules);

        Assert.True(
            files.Count <= FilesNamingTheRequestModulesChain[^1],
            $"{files.Count} shell service files name the request modules (MediaEngine.Api.Http, .Realtime, .Models); the ratchet records {FilesNamingTheRequestModulesChain[^1]}: " + string.Join(", ", files));
        Assert.True(
            files.Count == FilesNamingTheRequestModulesChain[^1],
            $"{files.Count} shell service files name the request modules but the ratchet records {FilesNamingTheRequestModulesChain[^1]}: append the lower number to {nameof(FilesNamingTheRequestModulesChain)}.");
    }

    [Fact]
    public void NoMoreServiceFiles_UseWebHostingTypes_ThanRecordedToday()
    {
        var files = Naming(WebHostingTypes);

        Assert.True(
            files.Count <= FilesUsingWebHostingChain[^1],
            $"{files.Count} shell service files use web hosting types; the ratchet records {FilesUsingWebHostingChain[^1]}: " + string.Join(", ", files));
        Assert.True(
            files.Count == FilesUsingWebHostingChain[^1],
            $"{files.Count} shell service files use web hosting types but the ratchet records {FilesUsingWebHostingChain[^1]}: append the lower number to {nameof(FilesUsingWebHostingChain)}.");
    }

    [Fact]
    public void TheChains_OnlyGoDown()
    {
        var chains = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            [nameof(FilesNamingTheSecurityModuleChain)] = FilesNamingTheSecurityModuleChain,
            [nameof(FilesNamingTheRequestModulesChain)] = FilesNamingTheRequestModulesChain,
            [nameof(FilesUsingWebHostingChain)] = FilesUsingWebHostingChain,
        };

        var rising = chains
            .Where(item => item.Value.Length == 0 || item.Value.Zip(item.Value.Skip(1), (older, newer) => newer > older).Any(rose => rose))
            .Select(item => item.Key + ": " + string.Join(" -> ", item.Value))
            .ToList();

        Assert.True(rising.Count == 0, "A ceiling was raised (or its chain is empty); a chain only ever goes down: " + string.Join("; ", rising));
    }

    // The folder exceptions of the shrink list (code other threads built concurrently, not yet moved) are not counted, so merging them
    // never raises a ceiling; the files on the LiveTv list are counted like any other shell file.
    private static List<string> Naming(Regex pattern) => SourceTree.CsFiles(SourceTree.ShellServices)
        .Where(file => !ShellServiceLists.ExceptionFolders().Any(folder => file.Relative.StartsWith(folder, StringComparison.Ordinal)))
        .Where(file => pattern.IsMatch(SourceTree.WithoutCommentsAndQuotedText(File.ReadAllText(file.FullPath))))
        .Select(file => file.Relative)
        .ToList();
}
