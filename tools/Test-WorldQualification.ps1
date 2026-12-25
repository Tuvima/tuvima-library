# Runs only the in-memory C2 exercise. No endpoint, model, account or Library arguments.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$run = Join-Path $root ('.tmp/world-qualification/' + [guid]::NewGuid().ToString('N'))
$previous = $env:TUVIMA_C2_REPORT
$reuse = $env:MSBUILDDISABLENODEREUSE
Push-Location $root
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:TUVIMA_C2_REPORT = '1'
    dotnet test tests/MediaEngine.Api.Tests --no-restore -m:1 --filter 'FullyQualifiedName~WorldQualificationTests' `
        --logger 'trx;LogFileName=exercise.trx' --results-directory $run
    if ($LASTEXITCODE) { throw 'C2 rehearsal failed. No valid scorecard.' }

    [xml]$trx = Get-Content -LiteralPath (Join-Path $run 'exercise.trx') -Raw
    $exercise = @($trx.TestRun.Results.UnitTestResult | Where-Object testName -like '*.RehearseThreePassesWithoutAnyModel')
    if ($exercise.Count -ne 1 -or $exercise[0].outcome -ne 'Passed') { throw 'Missing rehearsal.' }
    $lines = @($exercise[0].Output.StdOut -split '\r?\n' | Where-Object { $_.TrimStart().StartsWith('{"mode":') })
    if ($lines.Count -ne 1) { throw 'No unique scorecard found.' }
    $report = $lines[0] | ConvertFrom-Json
    if ($report.mode -ne 'offline-all-candidates' -or $report.qualified -ne $false -or
        $report.passes.Count -ne 3 -or $report.modelCalls -ne 0) { throw 'Unexpected scorecard.' }
    $report | Add-Member -NotePropertyName revision -NotePropertyValue (git rev-parse HEAD)
    $path = Join-Path $run 'scorecard.json'
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $path -Encoding utf8
    $report.passes | ForEach-Object { $_.totals } | Format-Table cases, sends, denied, shape, correct, proposed, incorrect, abstained
    Write-Host "Offline control only. No model qualified. Scorecard at $path"
}
finally {
    $env:TUVIMA_C2_REPORT = $previous
    $env:MSBUILDDISABLENODEREUSE = $reuse
    Pop-Location
}
