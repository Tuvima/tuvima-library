# Read-only migration samples

Use the file drop under Settings → Import. These files contain invented data. A fresh catalogue has no matches. The HTTP tests create two films in a disposable catalogue, A1 (1981, IMDb tt9900001) and B1 (TMDB 9900002).

| Sample | Matched | Ambiguous | Skipped | Denied | Watched | Positions |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| local.plex.json | 2 | 0 | 0 | 0 | 1 | 1 |
| local.jellyfin.json | 2 | 0 | 0 | 0 | 1 | 1 |
| cloud.json | 1 | 0 | 0 | 0 | 1 | 0 |
| plex.json | 2 | 4 | 1 | 1 | 0 | 0 |
| jellyfin.json | 2 | 8 | 1 | 1 | 0 | 0 |

Every preview reports zero imported. The checkpoint identifies the same bytes by row count and a short SHA-256 prefix. There is no saved job or destination profile. Only the first eight row reasons are shown.

## Native JSON samples

Use a file ending in `.plex.json` for a Plex library section result or `.jellyfin.json` for a Jellyfin items query result. A single page of 1–500 items is checked. Native responses leave playback unassigned. The preview only reads supplied text, including file names. It never opens those paths.

- The Plex sample uses the [published synthetic section response](https://github.com/lukehagar/plex-api-spec/blob/8165485711845e87dc71db40b5e089147e2fc9c9/plex-api-spec.yaml#L32558-L32879) with invented movies, IDs and times. The [offset unit is milliseconds](https://github.com/lukehagar/plex-api-spec/blob/8165485711845e87dc71db40b5e089147e2fc9c9/plex-api-spec.yaml#L60214-L60217). This community example does not establish support for arbitrary Plex dumps.
- The Jellyfin sample was serialized and round-tripped as `QueryResult<BaseItemDto>` with [Jellyfin.Model 10.11.11](https://www.nuget.org/packages/Jellyfin.Model/10.11.11) and Jellyfin's PascalCase JSON options in a disposable project. The dependency is only for generating the sample.
- Both local files describe the same position, 90,125 milliseconds or 901,250,000 ticks. A positive position must be shorter than the supplied duration. Watched state alone never produces a position.

## Selecting one source profile

`cloud.json` illustrates a Tuvima preview envelope. It models the [documented limitation of Plex cloud sync](https://support.plex.tv/articles/sync-watch-state-and-ratings/). It is synthetic and does not claim a native cloud export format. For local data use `"origin": "local"` with the native JSON object under `response`. A marked envelope can also be pasted.

The selected `sourceUser` must match one exact ID in the optional `profiles` roster. Each ID must be unique. Names and emails never select a profile. For a signed-in human administrator the estimate compares all roster entries as new people against remaining household space. No slots are reserved. No source ID grants access or chooses a destination.

The two shorter named samples exercise per-row source IDs in the flat envelope, tagged paths, conflicting IDs, cuts, episode orders, books and privacy holds. A different source user is denied. There is no conversion between episode orders or editions. No live account, cloud request, server backup, media file or sidecar is involved.
