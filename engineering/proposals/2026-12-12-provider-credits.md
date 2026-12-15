# Provider credits and release checks

**Proposed for Tuvima Library · 12 December 2026 · [Ingestion plan, WP15](../proposals/2026-12-12-metadata-provider-access.md#provider-credits)**

## What people see

1. **Find the sources** (WP15). Anyone who can view the media can read the relevant credits without opening administration tools. About → Credits lists applicable public services, acknowledgements, notices and links. Source-specific notices stay visible where the terms require them. No provider controls appear here.
2. **Know which picture came from where** (WP8, WP15). A movie can have a poster from TMDB and a background from Fanart.tv. Its artwork information identifies each picture separately. A person replacing the background with their own photo sees the correct source after the change. Existing images keep required credits while offline.
3. **Connect an optional account** (WP3, WP14–15). The server administrator can add a personal Fanart.tv key under Connections. The project key stays in use. Nobody else needs an account. Existing privacy settings, local files and user choices remain in force.

**Acceptance.** On phone and desktop, a viewer can find the correct sources and follow the required links. Mixed sources and cached pictures keep the right credits. No hidden library, private account, credential or provider control appears. This is a release specification. No service is activated by this document.

## Fanart.tv

Use the project terms supplied by the owner together with the [API documentation](https://api.fanart.tv/) and [image terms](https://fanart.tv/terms-and-conditions/).

- Use the following Tuvima notice in Credits, listing the relevant roles. “Tuvima Library uses [Fanart.tv](https://fanart.tv/) for artwork including backgrounds, posters, logos and music images. Images belong to their respective rights holders.” In a title’s artwork information identify the specific image, for example “Background from [Fanart.tv](https://fanart.tv/)”. Keep any supplied artist, copyright and source links. These are proposed words, not a prescribed slogan.
- Use the documented API from the local Engine. Send the approved project key in `api-key` and, when supplied, the personal key in `client-key` on the same provider request. Keep the personal key in the local encrypted store. Neither key belongs in an image URL, browser response, export or log. Never send these headers to image hosts or onward redirects. Removing the personal key restores project-only access.
- Do not expose a third-party forwarding, search or bulk data API. Limit artwork queries to eligible library items and deliberate user requests. Share identical lookups, respect rate limits and expiry, fetch selected images at appropriate sizes and never mirror the catalogue. No scraping.
- Record the project account owner and check the contact email stays accurate at release and on ownership changes. Require written permission before commercial use. Confirm key type, project registration and permitted distribution before packaging. No credential values in this register. Do not automatically reuse a retired provider’s secret.

## Provider register

**Required** identifies a documented condition for the specified use. **Courtesy** is Tuvima’s additional credit. **Review** marks terms, licensing scope or assets that need confirmation before that feature ships. A working key or source link alone grants no rights to reuse artwork, lyrics, subtitles or other content.

| Provider and evidence | Credit, placement and release decision |
|---|---|
| [TMDB](https://developer.themoviedb.org/docs/faq) | **Required.** Display the approved TMDB logo and prominently show “This product uses the TMDB API but is not endorsed or certified by TMDB.” in About → Credits. Follow logo size, color and non-endorsement rules. Include a TMDB record link in item sources. |
| [TheTVDB](https://www.thetvdb.com/api-information) | **Required** unless explicitly exempted. Show [Metadata provided by TheTVDB](https://thetvdb.com/) with a direct link wherever its data is viewed, including browse and details. For a shared row use one visible credit only if it clearly covers the displayed data. Keep attribution visible to non-admin viewers. |
| [Fanart.tv](https://api.fanart.tv/) | **Required.** Identify the site and the images used as described above. Include legacy art with known provenance. |
| [MusicBrainz](https://musicbrainz.org/doc/About/Data_License) | **Courtesy** for CC0 core data. Link the relevant release or artist. **Required** for covered supplementary data. Credit MusicBrainz, link the source and [CC BY-NC-SA 3.0](https://creativecommons.org/licenses/by-nc-sa/3.0/), identify adaptations and observe noncommercial and ShareAlike conditions. Keep unclassified fields out until reviewed. |
| [Cover Art Archive](https://coverartarchive.org/) / [Internet Archive](https://archive.org/) | **Courtesy** source and release links for cover images. **Review** rights for the image separately from the MusicBrainz data. Preserve artist, rights notices and item links. |
| [Wikidata](https://www.wikidata.org/wiki/Wikidata:Copyright) | **Courtesy** for structured CC0 data. Link the item when known. Do not carry the data licence over to prose or images. |
| [Wikimedia Commons](https://commons.wikimedia.org/wiki/Commons:Reusing_content_outside_Wikimedia) and linked wiki content | **Required according to each file or page.** Store title, credited creator, source page, licence version and link, required notices and modification history including crops. Follow ShareAlike where applicable. Use only compatible records with the necessary evidence. |
| [Open Library](https://openlibrary.org/dev/docs/api/covers) | **Courtesy.** Link the edition or book from the cover credit, and name Open Library in Credits. **Review** separate cover rights and [permitted lookup scope](https://openlibrary.org/developers/api). |
| [Apple Search API](https://developer.apple.com/library/archive/documentation/AudioVideo/Conceptual/iTuneSearchAPI/index.html) | **Review** current rights by media and asset. Promotional uses carry store link and badge conditions. Do not enable permanent library cover use under promotional terms alone. Retain Apple source and destination on eligible results. |
| [Audnexus](https://audnex.us/) / Audible | **Review** data and cover permissions for the applicable marketplace. Identify the actual data source and link the correct edition where allowed. A software licence does not clear upstream catalogue data. No direct Audible default assumed. |
| [Comic Vine](https://comicvine.gamespot.com/api/) | **Review** the registered developer terms for required text, linking and image reuse before distribution. Plan a linked Comic Vine credit to the exact issue or volume beside its details. |
| [Grand Comics Database](https://www.comics.org/contact/) | **Required** when using covered GCD data directly. Link the record and [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/), credit Grand Comics Database, identify changes and respect ShareAlike and exclusions. Distinguish an identifier obtained from Wikidata from a GCD data import. Check cover rights separately. |
| [YouTube](https://developers.google.com/youtube/terms/branding-guidelines) | **Required** for API features. Clearly identify YouTube content. Apply approved linked branding, including the YouTube icon beside individual mixed-source results where applicable. Follow [developer policies](https://developers.google.com/youtube/terms/developer-policies) on retention, privacy and links. Local-only files must not imply an API result. |
| [SubDL](https://subdl.com/terms) | **Courtesy.** Credit SubDL in search results and track information. Preserve language, release, translator and supplied notices. **Required** to confine API calls to the key owner. Check subtitle rights separately. |
| [OpenSubtitles](https://www.opensubtitles.com/en/consumers) | **Review.** Deferred until approved application terms, logo, link, download rights and credit placements are established. Preserve translator credit and notices in any retained tracks. |
| [LRCLIB](https://lrclib.net/terms) | **Courtesy.** Show “Lyrics via LRCLIB” with a link in the lyrics view when it supplied the result. Retain supplied author and rights notices. **Review** lyric display, storage and sharing rights separately. |
| [MDBList](https://docs.mdblist.com/docs/api_usage) | Identify MDBList at connection and list import. Show [Data via MDBList](https://mdblist.com/) wherever its ratings appear, required for the developer backend model and adopted as a courtesy for connected accounts. Name each underlying ratings source. Check separate branding rights. No bundled shared key. |
| [Trakt](https://trakt.tv/) | **Review** application terms and branding. Identify Trakt in authorization and imported list details. Preserve list author and permitted links within the owner’s visibility. |
| [Stash-box](https://docs.stashapp.cc/) | **Review** the selected instance’s terms. Confine required source and performer-image notices to authorized Vault views. Omit public disclosure of connected instances and private material. |
| [TVmaze](https://www.tvmaze.com/api) | **Required if adopted.** Link TVmaze at the data and retain applicable CC BY-SA notices, changes and ShareAlike obligations under the public API terms. |
| [Google Books](https://developers.google.com/books/branding) | **Required if adopted.** Use the prescribed Google branding beside search and results, permitted links, preview controls and rights notices. Keep the required separation from competing search logos. Deferred. |
| [Fandom lore](../../src/MediaEngine.Plugin.FandomLore/FandomUniverseLoreProvider.cs) | **Review** each community, page and image. Identify the wiki and contributors, link the page and relevant licence, record edits and meet applicable ShareAlike terms. |
| [ListenBrainz](https://listenbrainz.org/) | **Courtesy** at opt-in and activity delivery. This integration submits listens. **Review** terms before importing or displaying data. |
| Local files, tags, NFO, sidecars, feeds and administrator uploads | Retain supplied credits, authors and licence notices. Keep private sources private. Never attribute a local picture or subtitle to the provider that identified the title. Review additional sources before registering them. |

## Release evidence

The [12 December verification report](../reports/2026-12-12-ingestion-completion.md#release-checks) records live source coverage, the controls checked locally and conditions still open for distribution.

WP15 should track each enabled provider, capability, terms URL and review date, applicable plan or licence, approved notice and logo version, link target, placement, and decision owner. Cover bundled, optional and indirect sources. Check rights to display, download, retain, modify and redistribute independently. Keep credentials and private account details out of the register.

Test public credits, inline links, exact notices, approved logo assets, personal key addition and removal, mixed-source images, corrected matches, offline access, replacement, cached renditions, exports, provider retirement and restricted profiles. Verify both headers with synthetic values only. Reject missing required credit or unresolved usage rights for the affected capability. Keep independently permitted local and online features available.

**When complete**, people can tell which service supplied the details or artwork they are looking at. The administrator can connect a personal account without changing the way the library selects providers.
