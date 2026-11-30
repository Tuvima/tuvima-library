#Requires -Version 5.1
<#
.SYNOPSIS
Accepts an intended change to the Engine snapshots: runs the snapshot tests, copies every Fixtures/engine-*.received.txt over its .approved.txt, then re-runs the tests to confirm they pass.
.DESCRIPTION
The Engine snapshots (health pass WP16) are the app's ingredient list (engine-ingredient-list), every Engine action with its permission rule and rate limit (engine-actions) and the background services in start order (engine-background-services); StoredNamesTests adds the log area of every blueprint-named logger (engine-log-areas) and the plugin contract's public type names (engine-plugin-contract). On a difference the tests write the actual output to <name>.received.txt next to the approved file. This script only copies those files into place; it sets no environment variables. Review the resulting diff of the *.approved.txt files before committing, and state it in the proposed change (Gate B).

Manual refresh without PowerShell: run `dotnet test tests/MediaEngine.Api.Tests --filter "FullyQualifiedName~EngineSnapshotTests|FullyQualifiedName~StoredNamesTests"`, then for each tests/MediaEngine.Api.Tests/Fixtures/engine-*.received.txt copy it over the file of the same name ending .approved.txt (for example `cp engine-actions.received.txt engine-actions.approved.txt`), delete the .received.txt files and run the same tests again.
.EXAMPLE
pwsh -File tools/Update-EngineSnapshots.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $repo 'tests/MediaEngine.Api.Tests'
$fixtures = Join-Path $project 'Fixtures'
$filter = 'FullyQualifiedName~EngineSnapshotTests|FullyQualifiedName~StoredNamesTests'

# The only tests whose failure means "a snapshot differs". Any other failing test is a real failure, and nothing is accepted then.
$snapshotTests = @(
    'TheAppsIngredientList_MatchesTheApprovedSnapshot',
    'EveryEngineAction_KeepsItsVerbAddressPermissionRuleAndRateLimit',
    'TheBackgroundServices_StartInTheApprovedOrder',
    'EveryLoggerCategoryTheEngineNamesAfterABlueprint_KeepsItsLogArea',
    'ThePluginContractAssembly_KeepsItsNameAndPublicTypeNames'
)
$results = Join-Path ([IO.Path]::GetTempPath()) ("engine-snapshots-" + [Guid]::NewGuid().ToString('N'))

# First run: a mismatch is expected and writes the .received.txt files, so its exit code is not an error.
dotnet test $project --filter $filter --logger "trx;LogFileName=first.trx" --results-directory $results
$firstExit = $LASTEXITCODE

$trx = Join-Path $results 'first.trx'
if (Test-Path -LiteralPath $trx) {
    [xml]$report = Get-Content -LiteralPath $trx -Raw
    $ns = New-Object System.Xml.XmlNamespaceManager($report.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $others = @($report.SelectNodes("//t:UnitTestResult[@outcome='Failed']", $ns) |
        ForEach-Object { $_.testName } |
        Where-Object { $name = $_; -not ($snapshotTests | Where-Object { $name -like "*$_" }) })
    if ($others.Count -gt 0) {
        throw ("These tests failed for a reason other than a snapshot difference, so no snapshot was accepted. Fix them first:`n" + ($others -join "`n"))
    }
}
elseif ($firstExit -ne 0) {
    throw "Snapshot tests failed (exit $firstExit) and left no test report, so no snapshot was accepted."
}

$received = @(Get-ChildItem -Path $fixtures -Filter 'engine-*.received.txt' -ErrorAction SilentlyContinue)
foreach ($file in $received) {
    $approved = $file.FullName -replace '\.received\.txt$', '.approved.txt'
    Copy-Item -LiteralPath $file.FullName -Destination $approved -Force
    Remove-Item -LiteralPath $file.FullName -Force
    Write-Host ("Accepted " + (Split-Path $approved -Leaf))
}

if ($received.Count -eq 0 -and $firstExit -ne 0) {
    throw "Snapshot tests failed (exit $firstExit) but wrote no .received.txt files, so this is not a snapshot difference. Fix the failing tests first."
}
if ($received.Count -eq 0) {
    Write-Host 'No snapshot changes were needed.'
}

dotnet test $project --filter $filter
if ($LASTEXITCODE -ne 0) { throw "Snapshot tests still fail after accepting the snapshots (exit $LASTEXITCODE)." }
if ($received.Count -eq 0) {
    Write-Host 'Snapshot tests pass. No snapshot changes.'
}
else {
    Write-Host 'Snapshot tests pass. Review and commit the changed Fixtures/engine-*.approved.txt files.'
}
