#requires -Version 7.2
<#
.SYNOPSIS
  Copies the focused metadata regression set from an existing generated baseline to a new sample directory.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Samples,
    [Parameter(Mandatory)][string]$Destination,
    [switch]$SeriesOnly,
    [switch]$ArtworkAndCredits
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $Samples).Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Select a new output directory.' }

$manifest = Get-Content -LiteralPath (Join-Path $source 'sample-manifest.json') -Raw | ConvertFrom-Json
if ($SeriesOnly -and $ArtworkAndCredits) { throw 'Select only one sample inventory.' }
if ($SeriesOnly) {
    $files = @($manifest | Where-Object {
        $_.Path -match "^books/(The Lightning Thief|The Sea of Monsters|The Titan's Curse|The Last Olympian|Wrath of the Triple Goddess)\.epub$"
    })
    if ($files.Count -ne 5) { throw 'Expected the five generated novels.' }
} elseif ($ArtworkAndCredits) {
    $files = @($manifest | Where-Object {
        $_.Path -match '^comics/Daredevil \(1964\) 1[56]\.cbz$' -or
        $_.Path -match '^tv/Shogun S01E01\.mp4$' -or
        $_.Path -match '^tv/Breaking Bad S01E0[12]\.mp4$' -or
        $_.Path -match '^youtube/Big Buck Bunny \[aqz-KE-bpKQ\]\.mp4$'
    })
    if ($files.Count -ne 6) { throw 'Expected three episodes, two comics and one YouTube file.' }
} else {
    $files = @($manifest | Where-Object {
        $_.Path -match '^audiobooks/Neuromancer - Robertson Dean\.mp3$' -or
        $_.Path -match "^books/(The Lightning Thief|The Sea of Monsters|The Titan's Curse|The Last Olympian|Wrath of the Triple Goddess)\.epub$" -or
        $_.Path -match '^comics/Daredevil \(1964\) 1[56]\.cbz$' -or
        $_.Path -match '^movies/8 Mile \(2002\)\.(mp4|en\.srt|nfo)$' -or
        $_.Path -match '^music/Eminem - 0[1-6] - [^/:\\]+\.(flac|lrc)$' -or
        $_.Path -match '^videos/(Sample Course/)?(02 - Basics/)?[^/:\\]+\.mp4$'
    })
    if ($files.Count -ne 22) { throw 'Expected 19 media files and three sidecars from the generated catalogue.' }
}

foreach ($file in $files) {
    $path = Join-Path $source $file.Path
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ne $file.Sha256) {
        throw 'One of the generated fixtures has changed. Use a fresh generated catalogue.'
    }
}
New-Item -ItemType Directory -Path $target | Out-Null
foreach ($file in $files) {
    $path = Join-Path $target $file.Path
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::Copy((Join-Path $source $file.Path), $path, $false)
}
Write-Output $target
