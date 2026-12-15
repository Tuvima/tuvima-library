[CmdletBinding()]
param(
    [ValidateSet('Menu', 'Normal', 'Reingest', 'Test', 'Fresh')][string]$Mode = 'Menu',
    [ValidateSet('all','books','comics','movies','tv','music','audiobooks','videos','youtube','personal_photos','personal_videos')]
    [string]$Media,
    [switch]$NoBrowser
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
if ($Mode -eq 'Menu') {
    Write-Host @'

  Tuvima Library

  1  Launch my current library
  2  Re-ingest my existing media (clears the catalogue)
  3  Launch an isolated library with generated test media
  4  Start with a new database (keep configuration and API keys)
  Q  Quit
'@
    $Mode = switch (Read-Host 'Choose an option [1]') {
        ''  { 'Normal' }
        '1' { 'Normal' }
        '2' { 'Reingest' }
        '3' { 'Test' }
        '4' { 'Fresh' }
        'q' { exit 0 }
        default { throw 'Choose 1, 2, 3, 4 or Q.' }
    }
}
if ($Media -and $Mode -ne 'Test') { throw 'A media type is only valid with Test.' }
if ($Mode -eq 'Test' -and !$Media) {
    $types = 'all','books','comics','movies','tv','music','audiobooks','videos','youtube','personal_photos','personal_videos'
    $labels = 'All media','Books','Comics','Movies','TV shows','Music','Audiobooks','Other videos','YouTube','Personal photos','Personal videos'
    for ($i = 0; $i -lt $types.Count; $i++) { Write-Host ('  {0,2}  {1}' -f ($i + 1), $labels[$i]) }
    $selection = Read-Host 'Test media [1], or Q to quit'
    if ($selection -eq 'q') { exit 0 }
    if (!$selection) { $selection = '1' }
    if ($selection -notmatch '^(?:[1-9]|10|11)$') { throw 'Unknown media selection.' }
    $Media = $types[[int]$selection - 1]
}
if ($Mode -in 'Reingest','Fresh') {
    $root = (Get-Content -LiteralPath 'config\core.json' -Raw -Encoding UTF8 | ConvertFrom-Json).library_root
    if (!$root) { throw 'Configure a library root before resetting.' }
    $data = if ($env:TUVIMA_DATA_DIR) { $env:TUVIMA_DATA_DIR } else { Join-Path $env:LOCALAPPDATA 'Tuvima\data' }
    Write-Host "Library root: $($root.Replace('{TuvimaData}', $data))"
}
if ($Mode -eq 'Reingest') {
    Write-Host 'The current database will be backed up first. This clears catalogue records, edits, collections, playlists and progress.'
    Write-Host 'Accounts, setup, provider settings and source files stay in place. Normal folder rules apply when scanning again.'
    if ((Read-Host 'Type REINGEST to continue') -cne 'REINGEST') { Write-Host 'Cancelled.'; exit 0 }
} elseif ($Mode -eq 'Fresh') {
    Write-Host 'The current database will be moved aside. The new database starts without accounts, profiles, history or media records.'
    Write-Host 'You will go through setup again. Configuration files, saved provider keys and media files stay in place.'
    if ((Read-Host 'Type NEW DATABASE to continue') -cne 'NEW DATABASE') { Write-Host 'Cancelled.'; exit 0 }
}
dotnet restore MediaEngine.slnx --verbosity quiet
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$options = @{ NoBrowser = $NoBrowser; NoStop = $true }
if ($Mode -eq 'Test') { $options.TestMedia = $Media.ToLowerInvariant() }
if ($Mode -in 'Reingest','Fresh') { $options.ConfirmedReset = $Mode }
& "$PSScriptRoot\Start-TuvimaApp.ps1" @options
exit $LASTEXITCODE
