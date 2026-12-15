#requires -Version 7.2
<#
.SYNOPSIS
  Compare the full generated catalogue with an accepted live reference. Reads only the two exported reports.
.DESCRIPTION
  Fails on changed reference links, unreviewed new identities, wrong scope, unexpected matches, missing
  files or lost artwork and credit coverage. Missing optional IDs are reported separately from false positives.
  Use Test-IngestionCatalogue.ps1 for the end-to-end sequence, appearance, media and Ready assertions.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After,
    [switch]$RequireExpandedCoverage
)
$ErrorActionPreference = 'Stop'
# These identities are test expectations only. No production matcher reads this file.
$expected = @{
    'books/1Q84.epub' = 'Q208971'
    "books/Alice's Adventures in Wonderland.pdf" = 'Q92640'
    'books/Dune.epub' = 'Q190192'
    'books/Good Omens.epub' = 'Q1052459'
    'books/Le Petit Prince.epub' = 'Q25338'
    'books/The Hobbit.epub' = 'Q74287'
    'books/The Lightning Thief.epub' = 'Q501514'
    "books/The Titan's Curse.epub" = 'Q1140036'
    'comics/Daredevil (1964) 15.cbz' = 'Q128797955'
    'comics/Daredevil (1964) 16.cbz' = 'Q128797955'
    'music/Eminem - Lose Yourself.flac' = 'Q274911'
    'music/Eminem - Stan.flac' = 'Q153607'
    'audiobooks/Andy Weir/Project Hail Mary/002 - Part 02.mp3' = 'Q106852836'
    'audiobooks/Andy Weir/Project Hail Mary/003 - Part 03.mp3' = 'Q106852836'
}
function Read-CoverageRecord([string]$file) {
    $record = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json -Depth 100
    $byPath = [System.Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($item in $record.items) { $byPath.Add($item.path, $item) }
    if ($byPath.Count -ne 74 -or $record.view_items.Count -ne 14) { throw 'Expected the full 74-file catalogue and 14 View files.' }
    return $byPath
}
function Get-CatalogueQid($item) {
    return $item.identity.wikidata_qid ?? $item.identity.resolved_qid ?? $item.work.qid
}
function Test-ExternalMetadata($item) {
    $id = $item.external_ids
    switch ($item.media_type) {
        'Books' { return [bool]($id.apple_books_id -or $id.open_library_id) }
        'Audiobooks' { return [bool]($id.apple_books_id -or $id.musicbrainz_release_id) }
        'Comics' { return [bool]$id.comic_vine_id }
        'Music' { return [bool]($id.musicbrainz_recording_id -or $id.apple_music_collection_id) }
        'Movies' { return [bool]($id.tmdb_movie_id -or $id.tmdb_id) }
        'TV' { return [bool]($id.tvdb_episode_id -or $id.tmdb_tv_id) }
        'Videos' { return [bool]$item.values.asset.scalars.video_lookup_source.value }
        default { throw 'Unexpected media type' }
    }
}
function Get-PictureHashes($item) {
    foreach ($picture in $item.artwork.PSObject.Properties) {
        if ($picture.Value.content_hash) { "$($picture.Name)=$($picture.Value.content_hash)" }
    }
}
function Get-CoverageTotals($rows) {
    $all = @($rows)
    [pscustomobject]@{
        Files = $all.Count
        Metadata = @($all | Where-Object { Test-ExternalMetadata $_ }).Count
        QID = @($all | Where-Object { Get-CatalogueQid $_ }).Count
        Art = @($all | Where-Object { Get-PictureHashes $_ }).Count
        Credits = @($all | Where-Object { $_.people.Count }).Count
        LinkedPeople = @($all | Where-Object { @($_.people | Where-Object { $_.qid }).Count -gt 0 }).Count
    }
}
$old = Read-CoverageRecord $Before
$new = Read-CoverageRecord $After
$errors = [System.Collections.Generic.List[string]]::new()
$changedArt = 0
$controls = 0
foreach ($path in $old.Keys) {
    if (!$new.ContainsKey($path)) { $errors.Add("Missing $path"); continue }
    $a = $old[$path]
    $b = $new[$path]
    $was = Get-CatalogueQid $a
    $now = Get-CatalogueQid $b
    $target = $was ?? $expected[$path]
    if ($a.media_type -ne $b.media_type) { $errors.Add("Changed media type for $path") }
    if ($was -and !$now) { $errors.Add("Lost $was for $path") }
    foreach ($id in @($b.identity.resolved_qid, $b.identity.wikidata_qid, $b.work.qid, $b.identity.recording_qid)) {
        if ($id -and $id -cne $target) { $errors.Add("Unexpected $id for $path (expected $target)") }
    }
    if ($now -and !$was) { Write-Output "Added $now  $path" }
    if (!$now -and $expected[$path]) {
        Write-Output "Unlinked  $path"
        if ($RequireExpandedCoverage) { $errors.Add("Missing expected $target for $path") }
    }
    if ($a.identity.job_state -eq 'RetailNoMatch') {
        $controls++
        if ($b.identity.job_state -ne 'RetailNoMatch' -or $now -or $b.people.Count -or (Test-ExternalMetadata $b)) { $errors.Add("False match on $path") }
    }
    if ($b.identity.recording_qid -and ($b.identity.job_state -or $b.media_type -ne 'Audiobooks')) { $errors.Add("Wrong recording scope on $path") }
    if ($b.media_type -in 'Music','TV' -and $b.work.qid -and !$a.work.qid) { $errors.Add("Parent ID on child $path") }
    if ($b.media_type -eq 'Comics' -and ($a.values.asset.scalars.wikidata_qid_scope.value -eq 'series' -or $now -eq 'Q128797955') -and $b.values.asset.scalars.wikidata_qid_scope.value -ne 'series') { $errors.Add("Lost series scope on $path") }
    if ($b.media_type -eq 'Videos' -and ($b.identity.job_state -or $b.people.Count -or ($path -like 'videos/*' -and (Test-ExternalMetadata $b)))) { $errors.Add("Unexpected lookup or creator for $path") }
    foreach ($key in 'tvdb_episode_id','tmdb_tv_id','tmdb_movie_id','comic_vine_id','comic_vine_volume_id','musicbrainz_release_group_id') {
        if ($a.external_ids.$key -and (@($a.external_ids.$key | Sort-Object) -join ',') -ne (@($b.external_ids.$key | Sort-Object) -join ',')) { $errors.Add("Changed $key for $path") }
    }
    if ($path -eq 'books/The Fellowship of the Ring.epub' -and $b.external_ids.apple_books_id -notcontains '1602695831') {
        $errors.Add("Changed book byline or edition on $path")
    }
    if ($a.external_ids.musicbrainz_recording_id -and $b.external_ids.musicbrainz_recording_id -and
        (@($a.external_ids.musicbrainz_recording_id) -join ',') -ne (@($b.external_ids.musicbrainz_recording_id) -join ',')) {
        $errors.Add("Changed MusicBrainz recording for $path")
    }
    if ($a.identity.title -and $a.identity.title -ne $b.identity.title) { $errors.Add("Changed title for $path") }
    if ($a.values.work.scalars.episode_still.value -and !$b.values.work.scalars.episode_still.value) {
        $errors.Add("Lost episode still on $path")
    }
    if ((Test-ExternalMetadata $a) -and !(Test-ExternalMetadata $b)) { $errors.Add("Lost provider metadata on $path") }
    $beforeHashes = @(Get-PictureHashes $a | Sort-Object)
    $afterHashes = @(Get-PictureHashes $b | Sort-Object)
    if (($beforeHashes -join ',') -ne ($afterHashes -join ',')) { $changedArt++ }
    foreach ($picture in $a.artwork.PSObject.Properties) {
        if ($picture.Value.content_hash -and !$b.artwork.($picture.Name).content_hash) { $errors.Add("Lost $($picture.Name) for $path") }
    }
    if ($a.people.Count -and !$b.people.Count) { $errors.Add("Lost all credits for $path") }
    $linkedRoles = @($b.people | Where-Object qid | ForEach-Object { "$($_.role)/$($_.qid)" })
    foreach ($person in $a.people) {
        if ($person.qid -and $linkedRoles -notcontains "$($person.role)/$($person.qid)") {
            $errors.Add("Lost $($person.role) $($person.qid) on $path")
        }
    }
    if ($b.media_type -eq 'TV' -and $b.external_ids.tvdb_episode_id -and $b.people.role -notcontains 'Actor') { $errors.Add("No TV cast for $path") }
    if ($b.media_type -eq 'Movies' -and (Test-ExternalMetadata $b) -and ($b.people.role -notcontains 'Actor' -or $b.people.role -notcontains 'Director')) { $errors.Add("Missing cast or director for $path") }
}
if ($RequireExpandedCoverage) {
    $requiredCredits = @{
        'books/Good Omens.epub' = @{ Role = 'Author'; People = @('Q46248','Q210059') }
        'music/Eminem - Stan.flac' = @{ Role = 'Artist'; People = @('Q5608','Q202550') }
        'music/Eminem - Lose Yourself.flac' = @{ Role = 'Artist'; People = @('Q5608') }
    }
    foreach ($path in $requiredCredits.Keys) {
        $required = $requiredCredits[$path]
        $credits = @($new[$path].people | Where-Object { $_.role -eq $required.Role })
        if ($credits.Count -ne $required.People.Count -or
            (@($credits.qid | Sort-Object) -join ',') -ne (@($required.People | Sort-Object) -join ',')) {
            $errors.Add("Incorrect primary contributors for $path")
        }
    }
    $stan = $new['music/Eminem - Stan.flac']
    if (($stan.values.parent.arrays.album_artist -join ',') -ne 'Eminem') { $errors.Add('Incorrect album artist for Stan') }
    if (($new['music/Eminem - Lose Yourself.flac'].values.parent.arrays.album_artist -join ',') -ne 'Various Artists') {
        $errors.Add('Incorrect soundtrack album attribution')
    }
    $comicAuthors = @{
        'Q91486' = 'Q378710'
        'Q2633138' = 'Q207676'
        'Q128797955' = 'Q181900'
        'Q3790673' = 'Q849628'
        'Q827099' = 'Q210059'
    }
    foreach ($item in $new.Values) {
        if ($item.media_type -eq 'Music' -and ($item.people.qid -contains 'Q3108914' -or $item.people.name -contains 'Various Artists')) {
            $errors.Add("Compilation placeholder credited as a person on $($item.path)")
        }
        if ($item.path -like 'youtube/*' -and $item.values.asset.scalars.video_channel.value -ne 'Blender') {
            $errors.Add('Incorrect YouTube channel')
        }
        if ($item.media_type -eq 'Comics' -and (Test-ExternalMetadata $item)) {
            $series = Get-CatalogueQid $item
            if (!$series -or @($item.people | Where-Object role -eq 'Author').qid -notcontains $comicAuthors[$series]) {
                $errors.Add("Unconfirmed comic author on $($item.path)")
            }
        }
        if ($item.path -like 'audiobooks/Andy Weir/*' -and $item.path -notlike '*/001*' -and
            $item.identity.recording_qid -ne 'Q106852836') { $errors.Add("Unverified recording link on $($item.path)") }
        if ($item.path -like 'comics/Daredevil*' -and ($item.external_ids.comic_vine_volume_id -notcontains '2190' -or
            $item.people.qid -notcontains 'Q181900')) { $errors.Add("Unverified volume or writer on $($item.path)") }
    }
}
if ($controls -ne 6) { throw 'Expected six no-match controls in the reference.' }
foreach ($name in 'Audiobooks','Books','Comics','Movies','Music','TV','Videos','All') {
    $left = Get-CoverageTotals ($old.Values | Where-Object { $name -eq 'All' -or $_.media_type -eq $name })
    $right = Get-CoverageTotals ($new.Values | Where-Object { $name -eq 'All' -or $_.media_type -eq $name })
    $fields = foreach ($key in 'Metadata','QID','Art','Credits','LinkedPeople') { "$key $($left.$key) -> $($right.$key)" }
    Write-Output "$name ($($left.Files))  $($fields -join '  ')"
}
Write-Output "$changedArt files with changed artwork hashes. $controls negative controls tested."
foreach ($message in $errors) { Write-Warning $message }
if ($errors.Count) { exit 1 }
Write-Output 'No identity or coverage regressions detected by these checks.'
