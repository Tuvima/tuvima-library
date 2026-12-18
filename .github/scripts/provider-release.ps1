# Only called in the reviewed release environment. Never print credentials.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('windows','docker')][string]$Target,
    [string]$Policy = "$PSScriptRoot/../provider-release.json"
)
$ErrorActionPreference = 'Stop'
# Actions expressions compare strings case-insensitively. Require the exact tag here.
if ($env:GITHUB_REF_TYPE -cne 'tag' -or $env:GITHUB_REF_NAME -cne $env:APPROVED_TAG -or
    $env:APPROVED_TAG -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.+-]+)?$') {
    throw 'This ref is not the approved release tag.'
}
$rules = Get-Content -Raw -LiteralPath $Policy | ConvertFrom-Json -AsHashtable
if ($rules.Count -ne 2 -or $rules.windows -isnot [array] -or $rules.docker -isnot [array]) {
    throw 'Invalid provider release policy.'
}
$keys = @{}
foreach ($name in $rules[$Target]) {
    if ($name -isnot [string] -or $name -cnotin 'tmdb','tvdb','fanart_tv' -or $keys.ContainsKey($name)) {
        throw 'Invalid or duplicate provider approval.'
    }
    $key = [Environment]::GetEnvironmentVariable("RELEASE_$($name.ToUpperInvariant())_API_KEY")
    if ($key -cnotmatch '\A[A-Za-z0-9._+/=-]{1,4096}\z') {
        throw "Missing or invalid release key for $name."
    }
    $keys.Add($name, $key)
}
if ($keys.Count -eq 0) {
    Write-Host "No approved providers for $Target. Building without project keys."
    return
}
$file = Join-Path $env:RUNNER_TEMP 'tuvima-provider-release.json'
$keys | ConvertTo-Json -Compress | Set-Content -LiteralPath $file -Encoding utf8NoBOM -NoNewline
"file=$file" >> $env:GITHUB_OUTPUT
