#requires -Version 7.2
<#
.SYNOPSIS
  Build the focused edition sample from an unchanged --generate-baseline-samples directory.
  Labels stay outside the watched folders. Use -PublishedEditions instead of -Samples
  for metadata-only EPUBs based on public ebook identifiers.
.EXAMPLE
  From the repository root with a Debug build, use a fresh directory for each sample generation.
  dotnet src/MediaEngine.Api/bin/Debug/net10.0/MediaEngine.Api.dll --generate-baseline-samples .tmp/quality-control
  ./tools/New-EditionQualitySample.ps1 -Samples .tmp/quality-control -Destination .tmp/quality-sample
  ./tools/Run-IngestionBaseline.ps1 -SampleRoot .tmp/quality-sample -NoBuild -Label edition-record
  ./tools/Run-IngestionBaseline.ps1 -SampleRoot .tmp/quality-sample -NoBuild -Label edition-before -ReplayFrom edition-record
  After rebuilding the candidate, repeat the previous command with -Label edition-after.
  node tools/edition-quality.mjs <before-run-directory> <after-run-directory>
  Inspect each private ingestion-report.md for per-format timings, request counts and provider claims.
  Require the same recording, no replay misses and no unexpected changes in --compare-baseline.
  Review unverified covers, lengths and description quality by hand. Presence is not accuracy.
  Run the existing full generated catalogue checks separately. Their 74-file inventory stays unchanged.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory,ParameterSetName='Generated')][string]$Samples,
    [Parameter(Mandatory,ParameterSetName='Published')][switch]$PublishedEditions,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference = 'Stop'
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Choose a new output directory.' }
function Write-QualityBook([string]$Title, [string]$Page, [string]$Language = 'en',
    [string]$Author = 'Mira Lake', [string]$Identifier = "urn:example:$($Title.Replace(' ', '-'))",
    [string]$Notice = 'Copyright 2024 Mira Lake') {
    $path = Join-Path $target "books/$Title.epub"
    $Title = [Security.SecurityElement]::Escape($Title)
    $Author = [Security.SecurityElement]::Escape($Author)
    $Identifier = [Security.SecurityElement]::Escape($Identifier)
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    $parts = [ordered]@{
        'mimetype' = 'application/epub+zip'
        'META-INF/container.xml' = '<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'
        'content.opf' = @"
<package version="3.0" unique-identifier="uid" xmlns="http://www.idpf.org/2007/opf">
<metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
<dc:title>$Title</dc:title><dc:creator>$Author</dc:creator><dc:language>$Language</dc:language>
<dc:identifier id="uid">$Identifier</dc:identifier>
<meta property="dcterms:modified">2024-01-01T12:00:00Z</meta>
</metadata><manifest>
<item id="copyright" href="copyright.xhtml" media-type="application/xhtml+xml"/>
<item id="nav" properties="nav" href="nav.xhtml" media-type="application/xhtml+xml"/>
</manifest><spine><itemref idref="copyright"/></spine></package>
"@
        'copyright.xhtml' = "<html xmlns='http://www.w3.org/1999/xhtml'><head><title>Copyright</title></head><body><h1>$Title</h1><p>$Notice</p>$Page</body></html>"
        'nav.xhtml' = "<html xmlns='http://www.w3.org/1999/xhtml' xmlns:epub='http://www.idpf.org/2007/ops'><head><title>Contents</title></head><body><nav epub:type='toc'><ol><li><a href='copyright.xhtml'>$Title</a></li></ol></nav></body></html>"
    }
    try {
        foreach ($part in $parts.GetEnumerator()) {
            $entry = $archive.CreateEntry($part.Key, [IO.Compression.CompressionLevel]::NoCompression)
            $entry.LastWriteTime = [DateTimeOffset]'2024-01-01T12:00:00Z'
            $stream = $entry.Open()
            # A checkout with autocrlf must generate the same EPUB as an LF checkout.
            try { $stream.Write([Text.Encoding]::UTF8.GetBytes($part.Value.ReplaceLineEndings("`n"))) } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
    [IO.File]::SetLastWriteTimeUtc($path, [DateTime]::Parse('2024-01-01T12:00:00Z').ToUniversalTime())
}
if ($PublishedEditions) {
    foreach ($folder in 'books','movies','comics','audiobooks','tv','music') {
        [void][IO.Directory]::CreateDirectory((Join-Path $target $folder))
    }
    foreach ($book in Get-Content (Join-Path $PSScriptRoot 'published-editions.json') -Raw | ConvertFrom-Json) {
        if ($book.title -match '[/\\:]') { throw 'Invalid fixture title.' }
        $params = @{ Title = $book.title; Author = $book.author; Notice = 'Copyright page (metadata test fixture)' }
        if ($book.print) {
            Write-QualityBook @params -Page "<p>Print ISBN $($book.print)</p><p>eBook ISBN $($book.isbn)</p>"
        } else {
            Write-QualityBook @params -Page '' -Identifier "urn:isbn:$($book.isbn)"
        }
    }
    # On Windows a directory listing can retain the pre-close timestamp of the last
    # child until the next refresh. Finalize this new folder before taking inventory.
    [IO.Directory]::SetLastWriteTimeUtc((Join-Path $target 'books'), [datetime]::UnixEpoch)
    Write-Output $target
    return
}
$source = (Resolve-Path -LiteralPath $Samples).Path
$manifest = Get-Content -LiteralPath (Join-Path $source 'sample-manifest.json') -Raw | ConvertFrom-Json
$files = @{
    'books/Dune.epub' = 'books/Dune.epub'
    'books/The Lightning Thief.epub' = 'books/The Lightning Thief.epub'
    'books/The Sea of Monsters.epub' = 'books/The Sea of Monsters.epub'
    "books/Alice's Adventures in Wonderland.pdf" = "books/Alice's Adventures in Wonderland.pdf"
    'books/Pride and Prejudice.pdf' = 'books/Pride and Prejudice.pdf'
    'comics/Daredevil (1964) 15.cbz' = 'comics/Daredevil (1964) 15.cbz'
    'audiobooks/Neuromancer - Robertson Dean.mp3' = 'audiobooks/Neuromancer - Robertson Dean (Abridged).mp3'
    'movies/8 Mile (2002).mp4' = 'movies/8 Mile (2002) {edition-Extended Cut}.mp4'
}
foreach ($name in $files.Keys) {
    $entry = @($manifest | Where-Object { $_.Path -ceq $name })
    if ($entry.Count -ne 1 -or (Get-FileHash -LiteralPath (Join-Path $source $name)).Hash -ne $entry[0].Sha256) {
        throw 'Generated sample changed or missing. Generate a new baseline sample library.'
    }
}
foreach ($folder in 'books','movies','comics','audiobooks','tv','music') {
    [void][IO.Directory]::CreateDirectory((Join-Path $target $folder))
}
foreach ($name in $files.Keys) {
    [IO.File]::Copy((Join-Path $source $name), (Join-Path $target $files[$name]), $false)
}

Write-QualityBook 'Glass Orchards' '<p>Print ISBN 978-0-00-000001-9</p><p>eBook ISBN 978-0-00-000002-6</p><p>First digital edition</p><p>Maple Lamp Press</p>'
Write-QualityBook 'Les Lanternes' '<p>Original title: Lanterns</p><p>Translated by Sam North</p><p>ISBN 978-0-00-000003-3</p>' 'fr'
Write-QualityBook 'River Cities Omnibus' '<p>Contains both volumes.</p><p>Volume 1 ISBN 9780000000019</p><p>Volume 2 ISBN 9780000000026</p>'
Write-QualityBook 'Paper Footsteps' '<p>eBook ISBN 9780000000033</p><p>eBook ISBN 9780000000040</p>'
Write-QualityBook 'The Uncharted Bell' '<p>Also available: Glass Orchards, ISBN 9780000000026.</p>'
Write-Output $target
