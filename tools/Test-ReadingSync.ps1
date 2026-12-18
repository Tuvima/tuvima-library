#Requires -Version 7.0
<#
.SYNOPSIS
Inspect a local pair using the caller's existing authenticated Engine request headers.
Pass -PositionMs to request a missing audio window and check the cache again.
No reader or player progress is written.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][Guid]$BookId,
    [Parameter(Mandatory)][Guid]$AudioId,
    [Parameter(Mandatory)][hashtable]$Headers,
    [ValidateRange(1,65535)][int]$EnginePort = 61495,
    [ValidateRange(0,9223372036854775807)][long]$PositionMs,
    [ValidateRange(1,300)][int]$WaitSeconds = 30
)

$ErrorActionPreference = 'Stop'
$uri = "http://127.0.0.1:$EnginePort/api/v1/player/reading-sync/$BookId/$AudioId"
$request = @{ Headers = $Headers; MaximumRedirection = 0; TimeoutSec = 10 }
if (-not $PSBoundParameters.ContainsKey('PositionMs')) {
    Invoke-RestMethod @request -Method Get -Uri $uri
    return
}

$hits = Invoke-RestMethod @request -Method Post -Uri "$uri`?positionMs=$PositionMs" -StatusCodeVariable status
if ($status -eq 200) { $hits; return }
if ($status -ne 202) { Write-Warning 'No verified match or queued check for this position.'; return }
$until = [DateTimeOffset]::UtcNow.AddSeconds($WaitSeconds)
do {
    Start-Sleep -Seconds 2
    $map = Invoke-RestMethod @request -Method Get -Uri $uri
    $hits = $map | Where-Object { $_.startMs -le $PositionMs -and $PositionMs -lt $_.endMs }
    if ($hits) { $hits; return }
} while ([DateTimeOffset]::UtcNow -lt $until)
Write-Warning 'No verified match yet. Check again after background processing resumes.'
