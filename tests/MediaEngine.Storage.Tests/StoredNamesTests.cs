using MediaEngine.Storage.Schema.Upgrades;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// Stored-names audit (health pass WP16): a data store code upgrade step records a fingerprint that includes its
/// blueprint's full name (module name and all), so moving one would make an applied step look renamed at the next start.
/// No code step exists yet; the first one needs a fixed stored name decided on before it is added.
/// </summary>
public sealed class StoredNamesTests
{
    [Fact]
    public void NoCodeUpgradeStepShipsYet_BecauseItsStoredFingerprintIncludesTheBlueprintsFullName()
    {
        var shipped = typeof(DatabaseConnection).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsClass: true } && type.IsSubclassOf(typeof(DataStoreCodeUpgradeStep)))
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(shipped.Count == 0,
            "A data store code upgrade step now ships: " + string.Join(", ", shipped)
            + ". Its stored fingerprint and source are built from the blueprint's full name, so a move between modules would break "
            + "every data store that already applied it. Give code steps a fixed stored name first "
            + "(engineering/validation/baselines/health-pass-WP16-stored-names-audit.md), then update this test.");
    }
}
