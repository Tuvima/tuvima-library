#requires -Version 7.0
<#
.SYNOPSIS
Compare a movie or episode with an EPUB, or review one candidate in a previous result.
.DESCRIPTION
Supply your authenticated administrator session headers in memory. Use the same active
profile for both calls. Speech is opt-in and can take several minutes. Read the comparison
again after a review to get its new version. No bookmark is published.
#>
[CmdletBinding(DefaultParameterSetName='Compare')]
param(
    [Parameter(Mandatory)][uri]$Engine,
    [Parameter(Mandatory)][hashtable]$Headers,
    [Parameter(Mandatory)][guid]$ProfileId,
    [Parameter(Mandatory)][guid]$ScreenAssetId,
    [Parameter(Mandatory)][guid]$BookAssetId,
    [Parameter(ParameterSetName='Compare')][guid]$SubtitleTrackId,
    [Parameter(ParameterSetName='Compare')][switch]$UseSpeech,
    [Parameter(ParameterSetName='Review', Mandatory)][string]$Revision,
    [Parameter(ParameterSetName='Review', Mandatory)][ValidateRange(0,59)][int]$Index,
    [Parameter(ParameterSetName='Review', Mandatory)][ValidateRange(0,[long]::MaxValue)][long]$ExpectedVersion,
    [Parameter(ParameterSetName='Review', Mandatory)][ValidateSet('Pending','Keep','RelatedOnly','Reject')][string]$Decision
)
$ErrorActionPreference = 'Stop'
if (!$Engine.IsAbsoluteUri -or ($Engine.Scheme -ne 'https' -and !($Engine.Scheme -eq 'http' -and $Engine.IsLoopback))) {
    throw 'Use an HTTPS Engine or a local loopback address.'
}
$uri = [uri]::new($Engine, "/api/v1/player/adaptations/$ScreenAssetId")
$payload = @{ profileId = $ProfileId; bookAssetId = $BookAssetId }
$method = 'Post'
if ($PSCmdlet.ParameterSetName -eq 'Review') {
    $method = 'Put'
    $uri = [uri]::new("$uri/review")
    $payload.revision = $Revision
    $payload.index = $Index
    $payload.expectedVersion = $ExpectedVersion
    $payload.decision = @{ Pending = 0; Keep = 1; RelatedOnly = 2; Reject = 3 }[$Decision]
} else {
    $payload.useSpeech = $UseSpeech.IsPresent
    if ($PSBoundParameters.ContainsKey('SubtitleTrackId')) { $payload.subtitleTrackId = $SubtitleTrackId }
}
Invoke-RestMethod -Uri $uri -Method $method -Headers $Headers -MaximumRedirection 0 -ContentType 'application/json' -Body ($payload | ConvertTo-Json)
