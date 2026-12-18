# Use only the failing test's message. Provider logs, URLs and credentials must
# never become workflow commands or appear in the job summary.
param(
    [Parameter(Mandatory)] [string] $Path,
    [Parameter(Mandatory)] [ValidateSet('success', 'failure')] [string] $Outcome
)
$ErrorActionPreference = 'Stop'

function Get-ProviderDiagnosis([string] $Message) {
    switch -Regex ($Message) {
        '^TUVIMA_TEST_TMDB_API_KEY must be injected by the live-provider workflow\.$' {
            return 'Configuration: missing TMDB credential'
        }
        '^Live lookup: HTTP (401|403)$' { return "Access: HTTP $($Matches[1]). Check credentials and permissions." }
        '^Live lookup: HTTP (420|429)$' { return "Provider rate limit: HTTP $($Matches[1])" }
        '^Live lookup: HTTP (5\d\d)$' { return "Provider error: HTTP $($Matches[1])" }
        '^Live lookup: (Transport|HTTP 408)$' { return 'Transport: check the runner, network and provider.' }
        '^Live lookup: HTTP (\d{3})$' { return "Possible regression: check the request (HTTP $($Matches[1]))." }
        default { return 'Possible regression: inspect the assertion or unexpected failure.' }
    }
}

try {
    $xml = [System.Xml.XmlDocument]::new()
    $xml.XmlResolver = $null
    $xml.Load((Resolve-Path -LiteralPath $Path).Path)
    $results = @($xml.TestRun.Results.UnitTestResult | Where-Object { $_ })
    $counts = $xml.TestRun.ResultSummary.Counters
    $passed = @($results | Where-Object outcome -eq 'Passed').Count
    $failed = @($results | Where-Object outcome -eq 'Failed')
    if (!$results.Count -or $results.Count -ne $counts.total -or
        $passed -ne $counts.passed -or $failed.Count -ne $counts.failed -or
        $passed + $failed.Count -ne $results.Count -or
        ($Outcome -eq 'success') -ne ($failed.Count -eq 0)) {
        throw 'Unexpected test counts or runner status.'
    }
} catch {
    '## Live provider checks: incomplete run' >> $env:GITHUB_STEP_SUMMARY
    'Check the runner log. No provider diagnosis is safe.' >> $env:GITHUB_STEP_SUMMARY
    throw 'Missing, skipped or inconsistent provider test results.'
}

$rows = foreach ($test in $failed) {
    $name = ($test.testName -split '\(')[0] -replace '[^A-Za-z0-9_.]', '_'
    $diagnosis = Get-ProviderDiagnosis ([string]$test.Output.ErrorInfo.Message).Trim()
    "- $name — $diagnosis"
}
@(
    '## Live provider checks'
    "$passed passed, $($failed.Count) failed out of $($results.Count)."
    ''
    $rows
    if ($failed.Count) { 'A failed lookup leaves the returned data unverified. See the test log for details.' }
) >> $env:GITHUB_STEP_SUMMARY
foreach ($row in $rows) {
    if ($row -match ' — Provider | — Transport:') { Write-Host "::warning::$row" }
    else { Write-Host "::error::$row" }
}
