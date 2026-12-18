# Run only in a separate pwsh process or CI step. Use dummy credentials and isolated runner paths.
$ErrorActionPreference = 'Stop'
$temp = [IO.Directory]::CreateTempSubdirectory('provider-test-').FullName
$env:RUNNER_TEMP = $temp
$env:GITHUB_OUTPUT = Join-Path $temp 'outputs'
$policy = Join-Path $temp 'policy.json'
$file = Join-Path $temp 'tuvima-provider-release.json'
$script = Join-Path $PSScriptRoot 'provider-release.ps1'
function Expect-Rejection([string]$Json) {
    Set-Content -LiteralPath $policy -Value $Json
    $rejected = $false
    try { & $script windows $policy } catch { $rejected = $true }
    if (!$rejected -or (Test-Path $file)) { throw 'Unsafe provider policy was accepted.' }
}
try {
    $env:RELEASE_TMDB_API_KEY = 'synthetic-movie'
    $env:APPROVED_TAG = 'v1.2.3-rc1'
    $env:GITHUB_REF_TYPE = 'tag'
    $env:GITHUB_REF_NAME = 'v1.2.3-RC1'
    Expect-Rejection '{"windows":["tmdb"],"docker":[]}'
    $env:GITHUB_REF_NAME = $env:APPROVED_TAG
    $env:GITHUB_REF_TYPE = 'branch'
    Expect-Rejection '{"windows":["tmdb"],"docker":[]}'
    $env:GITHUB_REF_TYPE = 'tag'
    $env:RELEASE_TVDB_API_KEY = 'synthetic-series'
    $env:RELEASE_FANART_TV_API_KEY = 'synthetic-art'
    '{"windows":[],"docker":[]}' | Set-Content $policy
    foreach ($target in 'windows','docker') {
        & $script $target $policy
        if ((Test-Path $file) -or (Test-Path $env:GITHUB_OUTPUT)) { throw 'Empty approval leaked a key.' }
    }
    '{"windows":["tmdb"],"docker":["tvdb","fanart_tv"]}' | Set-Content $policy
    foreach ($target in 'windows','docker') {
        & $script $target $policy
        $result = Get-Content $file -Raw | ConvertFrom-Json -AsHashtable
        if ($target -eq 'windows' -and ($result.Count -ne 1 -or $result.tmdb -ne 'synthetic-movie')) {
            throw 'Windows key selection failed.'
        }
        if ($target -eq 'docker' -and ($result.Count -ne 2 -or $result.tvdb -ne 'synthetic-series' -or $result.fanart_tv -ne 'synthetic-art')) {
            throw 'Docker key selection failed.'
        }
        if ((Get-Content $env:GITHUB_OUTPUT -Raw).Contains('synthetic-')) { throw 'Credential in workflow output.' }
        Remove-Item -LiteralPath $file
    }
    Expect-Rejection '{"windows":["other"],"docker":[]}'
    Expect-Rejection '{"windows":["tmdb","tmdb"],"docker":[]}'
    $env:RELEASE_TMDB_API_KEY = 'invalid key'
    Expect-Rejection '{"windows":["tmdb"],"docker":[]}'
    $env:RELEASE_TMDB_API_KEY = $null
    Expect-Rejection '{"windows":["tmdb"],"docker":[]}'
    Write-Host 'Provider release safeguards passed.'
} finally {
    foreach ($path in $file,$policy,$env:GITHUB_OUTPUT) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    [IO.Directory]::Delete($temp)
}
