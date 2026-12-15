#requires -Version 7.2
<#
.SYNOPSIS
  Checks the synthetic catalogue exported by Run-IngestionBaseline. Never opens a library or makes a web request.
.DESCRIPTION
  The default expects the entire generated inventory. -Focused expects the 19-file regression subset described in
  engineering/reports/2026-12-12-ingestion-implementation.md. These checks complement the runner's exit status.
  -IssueCredits also verifies precise provider appearances and creator identity on builds exporting character IDs.
  -EpisodeYear checks the 2024 pilot. -ArtworkAndCredits expects the six-file TV, comics and YouTube subset.
  -SeriesOnly expects the five generated novels. Use one inventory option at a time.
  -CompareWikidataWith takes another baseline JSON and checks the path, media type, resolved job ID,
  catalogue Wikidata ID and work ID of every file. Unlinked files participate in the comparison.
  A replay with misses or a run over budget remains incomplete even if all the fixture assertions pass.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Record,
    [switch]$Focused,
    [switch]$IssueCredits,
    [switch]$EpisodeYear,
    [switch]$SeriesOnly,
    [switch]$ArtworkAndCredits,
    [string]$CompareWikidataWith
)

$ErrorActionPreference = 'Stop'
$run = Get-Content -LiteralPath $Record -Raw | ConvertFrom-Json -Depth 100
if ($null -eq $run.items -or $null -eq $run.timings.start_to_ready_seconds) { throw 'Expected a baseline JSON record.' }
$items = @($run.items)
$checks = [System.Collections.Generic.List[object]]::new()
function Write-CatalogueResult {
    $checks | Format-Table -AutoSize
    $failures = @($checks | Where-Object Result -eq 'FAIL').Count
    Write-Output "$($checks.Count - $failures) of $($checks.Count) catalogue checks passed."
    if ($failures) { exit 1 }
}
function Add-CatalogueCheck([string]$Scenario, [bool]$Passed) {
    $checks.Add([pscustomobject]@{ Result = if ($Passed) { 'PASS' } else { 'FAIL' }; Scenario = $Scenario })
}

if (([int]$ArtworkAndCredits.IsPresent + [int]$Focused.IsPresent + [int]$SeriesOnly.IsPresent) -gt 1) { throw 'Select only one sample inventory.' }
$expected = if ($SeriesOnly) {
    @{ Books=5 }
} elseif ($ArtworkAndCredits) {
    @{ Comics=2; TV=3; Videos=1 }
} elseif ($Focused) {
    @{ Books=5; Audiobooks=1; Comics=2; Movies=1; Music=6; Videos=4 }
} else {
    @{ Books=19; Audiobooks=8; Comics=9; Movies=8; Music=14; Videos=5; TV=11 }
}
foreach ($type in ($expected.Keys | Sort-Object)) {
    $group = @($items | Where-Object media_type -eq $type)
    Add-CatalogueCheck "$type registration" ($group.Count -eq $expected[$type])
    $unready = @($group | Where-Object { $null -eq $run.timings.start_to_ready_seconds.PSObject.Properties[$_.path] })
    Add-CatalogueCheck "$type Ready marks" ($group.Count -gt 0 -and $unready.Count -eq 0)
}

if ($CompareWikidataWith) {
    $reference = Get-Content -LiteralPath $CompareWikidataWith -Raw | ConvertFrom-Json -Depth 100
    if (!$reference.items) { throw 'Expected a non-empty comparison baseline.' }
    function Get-CatalogueIdentities($entries) {
        $byPath = [System.Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
        foreach ($entry in $entries) {
            if (!$entry.path -or !$entry.identity) { throw 'Missing path or identity in baseline.' }
            $byPath.Add($entry.path, [pscustomobject]@{
                Media = $entry.media_type
                Job = $entry.identity.resolved_qid
                Catalogue = $entry.identity.wikidata_qid
                Work = $entry.work.qid
            })
        }
        return $byPath
    }
    $before = Get-CatalogueIdentities $reference.items
    $after = Get-CatalogueIdentities $items
    $paths = [System.Collections.Generic.SortedSet[string]]::new($before.Keys, [StringComparer]::Ordinal)
    $paths.UnionWith($after.Keys)
    $differences = foreach ($path in $paths) {
        if (!$before.ContainsKey($path) -or !$after.ContainsKey($path)) {
            "$path differs in inventory"
            continue
        }
        foreach ($field in 'Media', 'Job', 'Catalogue', 'Work') {
            $old = $before[$path].$field
            $new = $after[$path].$field
            if ($old -cne $new) { "$path ($field) $($old ?? 'unlinked') -> $($new ?? 'unlinked')" }
        }
    }
    foreach ($difference in $differences) { Write-Warning $difference }
    Add-CatalogueCheck "Wikidata identities match across $($paths.Count) catalogue files" (!$differences)
}

if (!$ArtworkAndCredits) {
    $books = @($items | Where-Object path -Match '^books/(The Lightning Thief|The Sea of Monsters|The Titan.s Curse|The Last Olympian|Wrath of the Triple Goddess)\.epub$')
    $ordered = @($books | Sort-Object { $_.work.ordinal })
    $linked = @($books | Where-Object { @($_.groups | Where-Object { $_.type -eq 'ContentGroup' -and $_.qid -eq 'Q213167' }).Count -eq 1 })
    Add-CatalogueCheck 'Five books in one series with original positions' ($linked.Count -eq 5 -and ($ordered.work.ordinal -join ',') -eq '1,2,3,5,7')
    Add-CatalogueCheck 'Novel identities and covers' ($ordered.Count -eq 5 -and $ordered[1].identity.resolved_qid -eq 'Q901384' -and
        $ordered[4].identity.resolved_qid -eq 'Q124328485' -and @($books | Where-Object { $_.artwork.PSObject.Properties.Value.content_hash }).Count -eq 5)

}

if ($SeriesOnly) {
    Write-CatalogueResult
    return
}

$issues = @($items | Where-Object path -Match '^comics/Daredevil \(1964\) 1[56]\.cbz$')
$incorrect = @($issues | Where-Object { $_.identity.title -match 'Daredevil:\s*Yellow' -or $_.identity.resolved_qid -eq 'Q97380216' -or $_.groups.qid -contains 'Q97380216' })
Add-CatalogueCheck 'Issue placement and no unrelated limited series' ($issues.Count -eq 2 -and $incorrect.Count -eq 0 -and
    (($issues.work.ordinal | Sort-Object) -join ',') -eq '15,16')

if ($IssueCredits -or $ArtworkAndCredits) {
    $previous = @($issues | Where-Object { $_.work.ordinal -eq 15 })
    $guest = @($issues | Where-Object { $_.work.ordinal -eq 16 })
    Add-CatalogueCheck 'Spider-Man is credited only on the issue where he appears' ($previous.Count -eq 1 -and $guest.Count -eq 1 -and
        $previous[0].external_ids.comic_vine_id -contains '8489' -and $guest[0].external_ids.comic_vine_id -contains '8545' -and
        $previous[0].external_ids.comicvine_character_id -notcontains '1443' -and $guest[0].external_ids.comicvine_character_id -contains '1443')
    Add-CatalogueCheck 'Both issues link the writer and retain issue-level art credits' ($issues.Count -eq 2 -and
        @($issues | Where-Object { $_.people.name -contains 'Stan Lee' -and $_.values.asset.arrays.illustrator.Count -gt 0 }).Count -eq 2)
}

if ($ArtworkAndCredits -or $EpisodeYear) {
    $remake = @($items | Where-Object path -eq 'tv/Shogun S01E01.mp4')
    Add-CatalogueCheck 'Pilot year separates the remake from the original series' ($remake.Count -eq 1 -and
        ($remake[0].values.asset.scalars.air_date.value -like '2024-*' -or
         $remake[0].values.work.scalars.air_date.value -like '2024-*') -and $remake[0].external_ids.tmdb_tv_id -notcontains '13862')
}
if ($ArtworkAndCredits) {
    $episodes = @($items | Where-Object path -Like 'tv/Breaking Bad*')
    Add-CatalogueCheck 'Episodes retain distinct source identities' ($episodes.Count -eq 2 -and
        (($episodes.external_ids.tvdb_episode_id | Sort-Object -Unique) -join ',') -eq '349232,349233')
    Add-CatalogueCheck 'Episodes have a managed still each' (@($episodes | Where-Object {
        $_.artwork.'work/Primary'.content_hash
    }).Count -eq 2)
    $video = @($items | Where-Object path -Like 'youtube/*')
    Add-CatalogueCheck 'YouTube title and stored thumbnail' ($video.Count -eq 1 -and
        $video[0].identity.title -like 'Big Buck Bunny*' -and [bool]$video[0].artwork.PSObject.Properties.Value.content_hash)
} else {
    $tracks = @($items | Where-Object path -Match '^music/Eminem - 0[1-6] - .*\.flac$')
    $film = @($items | Where-Object path -eq 'movies/8 Mile (2002).mp4')
    Add-CatalogueCheck 'Six tracks share an album and keep their sequence' ($tracks.Count -eq 6 -and
        @($tracks | Where-Object { $_.parent_work.title -eq 'The Eminem Show' }).Count -eq 6 -and
        (($tracks.work.ordinal | Sort-Object) -join ',') -eq '1,2,3,4,5,6')
    $actor = @($film.people | Where-Object { $_.role -eq 'Actor' -and $_.qid -eq 'Q5608' })
    $artist = @($tracks.people | Where-Object { $_.role -eq 'Artist' -and $_.qid -eq 'Q5608' })
    Add-CatalogueCheck 'Music and movie credits share the right person' ($actor.Count -gt 0 -and $artist.Count -gt 0)
    Add-CatalogueCheck 'Subtitle and lyric sidecars attach to the right media' ($film.text_tracks.kind -contains 'Subtitles' -and
        ($tracks | Where-Object path -Match 'White America').text_tracks.kind -contains 'Lyrics' -and
        @($items | Where-Object path -Match '\.(srt|lrc|nfo)$').Count -eq 0)
    Add-CatalogueCheck 'No pending inspection errors' (@($items.review | Where-Object { $_.status -eq 'Pending' -and $_.trigger -eq 'MediaInspectionFailed' }).Count -eq 0)

    if (!$Focused) {
        Add-CatalogueCheck 'Personal files are counted separately' (@($run.view_items).Count -eq 14)
        $anime = @($items | Where-Object path -Match 'Cowboy Bebop \(1998\)')
        $remake = @($items | Where-Object path -Match 'Cowboy Bebop \(2021\)')
        Add-CatalogueCheck 'TV episodes distinguish the anime from its adaptation' ($anime.Count -eq 2 -and $remake.Count -eq 1 -and
            @($anime | Where-Object { $_.external_ids.tmdb_tv_id -contains '30991' }).Count -eq 2 -and
            $remake.external_ids.tmdb_tv_id -contains '84469' -and @($anime.external_ids.tvdb_episode_id | Sort-Object -Unique).Count -eq 2)
        $youtube = @($items | Where-Object path -Like 'youtube/*')
        Add-CatalogueCheck 'YouTube title and stored thumbnail' ($youtube.Count -eq 1 -and $youtube[0].identity.title -like 'Big Buck Bunny*' -and
            [bool]$youtube[0].artwork.PSObject.Properties.Value.content_hash)
    }
}
Write-CatalogueResult
