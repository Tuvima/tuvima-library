# Offline checks for the built-in provider credits. No external calls or credentials.
param([string]$Web = "$PSScriptRoot/../../src/MediaEngine.Web")
$ErrorActionPreference = 'Stop'
function Require-Text([string]$File, [string[]]$Text) {
    $content = Get-Content -LiteralPath (Join-Path $Web $File) -Raw
    foreach ($fragment in $Text) {
        if (!$content.Contains($fragment)) { throw "Missing provider credit in $File ($fragment)." }
    }
}
Require-Text 'Components/Pages/ProviderCredits.razor' @(
    '@page "/about/credits"', 'href="https://www.themoviedb.org/"', 'src="/images/providers/tmdb.svg"',
    '@L["Credits_TMDBNotice"]', '<MetadataNotices Television="true"', 'href="https://fanart.tv/"',
    '@L["Credits_Fanarttv"]', '@L["Credits_FanarttvNotice"]'
)
Require-Text 'wwwroot/images/providers/tmdb.svg' @('<svg', '<path')
Require-Text 'Components/Shared/MetadataNotices.razor' @('href="https://thetvdb.com/"', '@L["Credits_MetadataprovidedbyTheTVDB"]')
foreach ($menu in 'TopNavAccountMenu','PhoneNavigationMenu') {
    Require-Text "Components/Navigation/$menu.razor" @('href="/about/credits"')
}
$required = @{
    Credits_TMDBNotice = 'This product uses the TMDB API but is not endorsed or certified by TMDB.'
    Credits_MetadataprovidedbyTheTVDB = 'Metadata provided by TheTVDB'
    Credits_Fanarttv = 'Fanart.tv'
    Credits_FanarttvNotice = 'Library uses Fanart.tv for selected backgrounds and logos. Images belong to their respective rights holders.'
}
$resources = [xml](Get-Content -LiteralPath "$Web/Resources/SharedStrings.resx" -Raw)
foreach ($name in $required.Keys) {
    $nodes = $resources.SelectNodes("/root/data[@name='$name']/value")
    if ($nodes.Count -ne 1 -or $nodes[0].InnerText -cne $required[$name]) {
        throw "Review the provider attribution for $name."
    }
}
Write-Host 'Provider credit links, notices and TMDB artwork are present.'
