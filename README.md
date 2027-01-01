<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/images/tuvima-logo-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="assets/images/tuvima-logo.svg">
  <img src="assets/images/tuvima-logo.svg" alt="Tuvima Library" height="90" />
</picture>

**One library. Every story.**

Your books, films, shows, music, audiobooks, comics and personal media, together in one private library that understands how they connect.

[![License: AGPLv3](https://img.shields.io/badge/License-AGPLv3-blue.svg)](LICENSE)
[![Status: Early Access](https://img.shields.io/badge/status-Early%20Access-8852FC.svg)](https://docs.tuvima.com/products/library/product/status/)
[![Docs](https://img.shields.io/badge/docs-docs.tuvima.com-8852FC.svg)](https://docs.tuvima.com/products/library/)
[![Docker](https://img.shields.io/badge/docker-ghcr.io-2496ED.svg)](https://docs.tuvima.com/products/library/install/docker/)

**[Install](https://docs.tuvima.com/products/library/tutorials/getting-started/)** · **[Documentation](https://docs.tuvima.com/products/library/)** · **[What's ready](https://docs.tuvima.com/products/library/product/status/)** · **[Report an issue](https://github.com/Tuvima/tuvima-library/issues)**

</div>

---

## Your stories are scattered. Tuvima Library brings them together.

A single story often lives in five places: the ebook in one folder, the audiobook in another app, the film on a hard drive, the comic adaptation in a reader, and the soundtrack somewhere in your music. Each app shows its own slice. None of them knows they belong together.

Tuvima Library starts with the story instead of the file type. Point it at your folders and it identifies what you own, adds artwork and details, and connects the book, the film, the audiobook and the soundtrack into one place you can browse, read, watch and listen. It runs entirely on your own computer or server. No cloud account, no subscription, nothing leaving your home unless you choose it.

## Why people choose Tuvima Library

- **Every format in one library.** Books, comics, movies, TV, music and audiobooks live together, organised into **Read**, **Watch** and **Listen**. You don't need a separate app for each.
- **Your stories, connected.** Tuvima links a novel to its film adaptation, its audiobook narration and its soundtrack, and groups them into a Universe you can explore. *Dune* becomes one place: the novels, the films, the audiobooks and the score.
- **Build a private guide.** Server administrators can use **Edit → Build world** on owned books, audiobooks, comics, movies, TV episodes and music. Choose a source, connect two entries and cite the evidence. **Explore world** and **Collections → My private worlds** show connections visible to that profile at its current progress. History lets you correct a connection, separate merged entries or undo a change. AI can stay off. The [personal draft preview](engineering/specs/world-draft-review.md) is available only in a development simulation with synthetic sources. Each suggestion requires individual review.
- **Read, watch and listen built in.** Read EPUBs, comics and PDFs in the browser. Move the pointer to the top edge or tap the centre to show the controls. Close stays visible in the top right. Play music with lyrics and a queue. Listen to audiobooks with chapters, bookmarks, speed and a sleep timer. Watch films and shows with subtitles and Up Next. **Continue Across Media** puts your unfinished book, show and audiobook in one row.
- **It organises itself, and asks when it isn't sure.** Tuvima reads each file's metadata, checks trusted catalogues and open knowledge from Wikidata and Wikipedia, and fills in titles, artwork, series order, cast and creators. When a match is uncertain, it goes to a **Review Queue** instead of being silently guessed.
- **A private space for personal media.** **View** gives every profile its own Personal Space for photos, home videos and documents, with a timeline, folders, galleries and favourites. Documents, including scans and photos of paper, are read on your own computer so you can search them, then filed with tags, correspondents and an Inbox. Personal files never go to online catalogues.
- **Reading & Listening Sync.** Select words in a verified sentence to hear it from the beginning. For an immediate return to paused audio, stay on the same page and switch back within a minute. With matching local passages, open **Contents** in an EPUB to continue listening or **Chapters** in the audiobook to preview a passage in the reader. [Local speech checks](engineering/specs/reading-listening-alignment.md#engineering-handoff) start off. Manage them under **Settings → Server → AI → Models and hardware** and check progress in **Library jobs**.
- **Browse your photos by date.** In View → Photos, drag the date marker or pick a month. Start at Medium and use the tile slider, plus and minus buttons or a pinch to change size without leaving the timeline.
- **Photo backup from your phone.** When pairing iOS or Android, allow uploads separately from photo browsing. Open **Photo backup** in Photos or Settings, confirm whose private space to use and grant access to your camera roll. A household with one profile starts with that person selected. Switching who you browse as leaves backup with the chosen person. Keep the originals on your phone until you have a separate, tested backup.
- **Made for households.** Households group up to eight people. Each person gets a profile with their own progress, lists and favourites, optional PINs and per-library access, and can have their own sign-in.
- **Free and open source, for good.** There is no premium tier, no feature paywall and no product telemetry. The AGPLv3 license keeps the source open, so your library never depends on one company staying in business.

## How Tuvima Library compares to Plex and other apps

Plex, Jellyfin, Emby, Audiobookshelf, Kavita and calibre are excellent at what they were designed for. Most were built around one kind of media. Tuvima Library was built around the story, across every kind of media you own.

**If you use Plex, Jellyfin or Emby today, Tuvima Library gives you:**

- **Books, comics and audiobooks as first-class media**, not add-ons or workarounds next to your movies and music.
- **Connections across formats.** Your library knows that a film is based on a book you own, that an audiobook narrates it, and that an album is its soundtrack.
- **No outside account.** Plex requires a Plex account and sells premium features through Plex Pass. Tuvima Library needs no account with anyone, and every feature is free.
- **Identification you can see and correct.** Tuvima shows how confident it is about each match. You fix mistakes in place from the item's own page, without renaming files to satisfy a scanner.

| Kind of app | Examples | What they do really well | What Tuvima Library adds |
| --- | --- | --- | --- |
| Media servers | [Plex](https://www.plex.tv/), [Jellyfin](https://jellyfin.org/), [Emby](https://emby.media/) | Polished video and music streaming, transcoding, live TV and apps on many devices | Books, comics and audiobooks in the same library, connected to their films, shows and soundtracks |
| Media centres | [Kodi](https://kodi.tv/about/) | Flexible, customisable playback on a TV | A shared, server-side catalogue of every work, person, series and collection you own |
| Reading libraries | [calibre](https://calibre-ebook.com/about), [Kavita](https://www.kavitareader.com/), [Komga](https://komga.org/) | Ebook management, conversion and dedicated comic and manga readers | Your reading next to its audiobooks, screen adaptations and creators |
| Audio libraries | [Audiobookshelf](https://www.audiobookshelf.org/), [Navidrome](https://www.navidrome.org/) | Focused audiobook, podcast and music playback with mobile apps | Each audiobook or album linked to its source work, other formats and wider series |
| Download automation | [Sonarr](https://sonarr.tv/), [Radarr](https://radarr.video/), [Lidarr](https://lidarr.audio/) | Monitoring releases and organising new downloads | Understanding what you already own and how it all fits together |

**You don't have to replace anything.** Tuvima Library can watch the same folders your other apps use, as read-only sources it never changes. Automation tools can keep feeding it files, and specialist apps can stay on the devices where they shine.

**Where others are ahead today.** Tuvima Library is in Early Access. It runs in your web browser, and native TV and phone apps are still in development. If you depend on living-room TV apps, live TV or long-established remote streaming, Plex and Jellyfin are more mature today. Many people run Tuvima alongside them.

## What we mean by a Universe

A **Universe** is the map of a creative world. It connects the works you own (books, comics, audiobooks, films, TV and music) with the series they belong to, the adaptations between them, and the people who made them: authors, directors, narrators, performers and composers.

Owning a film trilogy gives you a tidy shelf in Watch. Owning the novels, the films, the audiobooks and the score gives you a Universe that brings them all together. Tuvima builds these connections only from trusted evidence, such as shared identifiers in Wikidata, never from similar titles alone.

A single series can also open a Universe when your library has linked characters or places to the titles you own. A book can belong to that world without being part of the numbered series. Your spoiler setting controls which details you see. These connections work with AI turned off.

Learn more in [How Universes and Series work](https://docs.tuvima.com/products/library/explanation/how-universes-work/).

Open Universe Explorer beside My List to see connections in your library. For a film or episode with indexed subtitles, pause on desktop or follow along in Companion. Lens can show who was mentioned and what was said earlier. A speaker needs a matching caption label and an earlier introduction.

## Quick start

The recommended way to run Tuvima Library is Docker Compose. Download the maintained configuration:

```sh
curl -fsSL https://raw.githubusercontent.com/Tuvima/tuvima-library/main/docker-compose.yml -o docker-compose.yml
```

Edit the folder paths under `volumes` to point at your media and app-data folders, set your timezone and user/group IDs, then start it:

```sh
docker compose up -d
```

Open **http://YOUR-SERVER:5016**, work through the six setup steps (name your server, create your administrator account and save your recovery codes, add your media folders, choose your language, optionally enhance your library), and you are in. Libraries can be skipped and added later. The [Docker guide](https://docs.tuvima.com/products/library/install/docker/) explains every setting, and what to do if your host can't download the image.

Other ways to install:

- **Windows 10 or 11:** the [Windows installer](https://docs.tuvima.com/products/library/install/windows/) (Early Access) runs Tuvima as Windows services.
- **NAS:** step-by-step guides for [Unraid](https://docs.tuvima.com/products/library/install/unraid/), [Synology](https://docs.tuvima.com/products/library/install/synology/), [QNAP](https://docs.tuvima.com/products/library/install/qnap/) and [TrueNAS SCALE](https://docs.tuvima.com/products/library/install/truenas-scale/).
- **From source:** for developers and evaluators, see [Run from source](https://docs.tuvima.com/products/library/install/from-source/).
- **Windows from source:** double-click [tools/Launch-Library.bat](tools/Launch-Library.bat) to open your library or an isolated sample library. See [launcher options](tools/README.md) before resetting any data.
- **On a Mac (from source):** run `Launch-Library.command` in the repository folder. It needs the .NET SDK and, from Homebrew, `ffmpeg-full`, `tesseract` and `exiftool`.

## Private by design

Accept a [Library invitation](https://docs.tuvima.com/products/library/guides/away-from-home/invite-friends/) in your browser, then pair your devices. Kids profiles go Home if they follow a Recycle bin link. To open a router port through Library, first set a password or passkey for a server administrator.

Remote access recognizes an available household Tuvima ID for members. Administrators still need a password or passkey and must use two-step verification when signing in with Tuvima ID. If the server is busy while pairing a phone or TV, it tells the app how long to wait before asking again.

Watch Together chat goes through Tuvima Social. Messages are not end-to-end encrypted and are deleted when the session ends. Tuvima staff never review chat. You can mute or block someone and ask your server owner for help.

- Your media, catalogue, artwork and optional AI models stay on your own machine.
- No Tuvima account or subscription is required. Playback diagnostics stay on your server.
- In **Settings → Server → Activity**, administrators can inspect live playback, conversion load and library jobs. **History** keeps up to 30 days of new diagnostic intervals. Choose 1 day, 7 days or Off to keep less. Turning collection off clears these intervals and leaves personal activity intact.
- Online metadata, artwork, lyrics and subtitle services are contacted only when they are configured and needed.
- On a phone or tablet, ask Companion about a cast member, character or the title you are following. Current lookups use Library credits without a model or any API charges.
- Optional built-in AI runs on your machine. You can also approve selected tasks for a model server on your own computer or private network, or use your own OpenAI, Claude or Gemini API key. Cloud spending starts at zero. Choose a monthly allowance in Connections, then monitor or pause it under AI. Review each plugin’s data sharing before enabling it.
- Uncertain matches are shown to you, never silently treated as correct.

Some features, such as maps in View, can load data from the internet. [Privacy and local-first behavior](https://docs.tuvima.com/products/library/explanation/privacy-local-first/) explains exactly what connects where.

## Powered by open knowledge

[Wikidata](https://www.wikidata.org/wiki/Wikidata:Introduction) gives Tuvima Library structured identities and relationships: which works form a series, which film adapts which book, who wrote, directed or performed. [Wikipedia](https://en.wikipedia.org/wiki/Wikipedia:About) adds the readable history and context. Tuvima attributes both and keeps outside knowledge clearly separate from the files you own.

To link an unmatched person, an administrator can open **Edit → Match** on the person’s page and enter a Wikidata QID or Wikipedia article URL. Check the name, occupation and source before choosing **Save person match**. This links the identity immediately and preserves the existing biography.

Both are built by volunteers. You can [contribute to Wikipedia](https://en.wikipedia.org/wiki/Wikipedia:Contributing_to_Wikipedia), [help with Wikidata](https://www.wikidata.org/wiki/Wikidata:Contribute) or [support Wikimedia](https://donate.wikimedia.org/).

## Built on open-source software

Tuvima Library stands on the work of many open-source projects. Thank you to everyone who builds and maintains them.

| Project | What it does in Tuvima Library |
|---|---|
| [.NET, ASP.NET Core and Blazor](https://dotnet.microsoft.com/) | The Engine, the Dashboard and live updates (SignalR) |
| [SQLite](https://sqlite.org/) and [Dapper](https://github.com/DapperLib/Dapper) | The local data store |
| [FFmpeg](https://ffmpeg.org/) | Reads, streams and converts video and audio |
| [TagLibSharp](https://github.com/mono/taglib-sharp) | Reads and writes music, audiobook and video tags |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Thumbnails, artwork and image processing |
| [VersOne.Epub](https://github.com/vers-one/EpubReader) and [SharpCompress](https://github.com/adamhathcock/sharpcompress) | Reads books and comic archives |
| [foliate-js](https://github.com/johnfactotum/foliate-js) | The in-browser book and comic reader |
| [PDF.js](https://mozilla.github.io/pdf.js/), [PdfPig](https://github.com/UglyToad/PdfPig), [PDFtoImage](https://github.com/sungaila/PDFtoImage) and [PDFium](https://pdfium.googlesource.com/pdfium/) | Shows and searches PDF documents |
| [Open XML SDK](https://github.com/dotnet/Open-XML-SDK) | Searches Word, Excel and PowerPoint files |
| [Tesseract OCR](https://github.com/tesseract-ocr/tesseract) | Reads scanned pages and photos of paper |
| [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet) and [SFace](https://github.com/opencv/opencv_zoo/tree/main/models/face_recognition_sface) (OpenCV Zoo) | Find and tell apart faces in your own photos, on your own computer |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) | Runs the two face models |
| [ExifTool](https://exiftool.org/) by Phil Harvey | Writes the profile name into photos, phone videos and PDFs in View |
| [hls.js](https://github.com/video-dev/hls.js) | Adaptive video playback in the browser |
| [LLamaSharp](https://github.com/SciSharp/LLamaSharp) with [llama.cpp](https://github.com/ggml-org/llama.cpp), and [Whisper.net](https://github.com/sandrohanea/whisper.net) with [whisper.cpp](https://github.com/ggml-org/whisper.cpp) | Optional local AI and speech-to-text, all on your own computer |
| [Wasmtime](https://wasmtime.dev/) | Runs plugins safely in a sandbox |
| [Serilog](https://serilog.net/), [Polly](https://github.com/App-vNext/Polly), [Cronos](https://github.com/HangfireIO/Cronos) and [QRCoder](https://github.com/codebude/QRCoder) | Logging, reliable connections, schedules and invitation QR codes |
| [Astro](https://astro.build/) and [Starlight](https://starlight.astro.build/) | The documentation site |

Open **About & credits** in the Dashboard to browse providers, software libraries, fonts and icons, or read bundled notices offline. Every project keeps its own licence. The full list, with versions and licences, is on the [Attributions](https://docs.tuvima.com/products/library/policies/attributions/) page, and the notices each licence requires are in [third-party notices](THIRD-PARTY-NOTICES.md).

## Why I built Tuvima Library

I loved Plex, Audiobookshelf and the other tools in my setup, but I was still the one who had to remember how everything connected. The book was in one app, its audiobook in another, the film adaptation somewhere else and the soundtrack somewhere else again. I wanted to read a few chapters at home and pick up the audiobook in the car, the way Kindle and Audible do for the books they sell, but for media I owned myself.

That grew into a bigger idea: a library that understands the story, not just the files. The name comes from **túvima**, a word in Tolkien's Quenya recorded as meaning "discoverable". Tuvima Library is the library I wanted for myself, built in the hope that it becomes that library for you too.

[Read the full story and where it's heading](https://docs.tuvima.com/products/library/product/story/).

## Project status

Tuvima Library is in **Early Access** and under active development. Browsing, reading, playback, editing, personal media, profiles and library management work today. Cross-format position syncing between ebooks and audiobooks, native device apps and richer recommendations are on the way. See [Product Status](https://docs.tuvima.com/products/library/product/status/) and the [Beta Roadmap](https://docs.tuvima.com/products/library/product/beta-roadmap/) for details.

## Documentation

The full documentation lives at **[docs.tuvima.com](https://docs.tuvima.com/products/library/)**, organised into Guides, Develop and Reference.

| I want to… | Start here |
| --- | --- |
| Get started | [What is Tuvima Library?](https://docs.tuvima.com/products/library/explanation/what-is-tuvima/) · [Getting started](https://docs.tuvima.com/products/library/tutorials/getting-started/) · [Your first library](https://docs.tuvima.com/products/library/tutorials/first-library/) |
| Install a server | [Docker](https://docs.tuvima.com/products/library/install/docker/) · [Windows](https://docs.tuvima.com/products/library/install/windows/) · [Unraid](https://docs.tuvima.com/products/library/install/unraid/) · [Synology](https://docs.tuvima.com/products/library/install/synology/) · [QNAP](https://docs.tuvima.com/products/library/install/qnap/) · [TrueNAS SCALE](https://docs.tuvima.com/products/library/install/truenas-scale/) |
| Use Tuvima Library | [Find your way around](https://docs.tuvima.com/products/library/guides/dashboard-tour/) · [Play, read and listen](https://docs.tuvima.com/products/library/guides/playback-and-reading/) · [Fix an item](https://docs.tuvima.com/products/library/guides/editing-items/) |
| Set up and manage | [Libraries](https://docs.tuvima.com/products/library/guides/library-settings/) · [Metadata providers](https://docs.tuvima.com/products/library/guides/configuring-providers/) · [Remote access](https://docs.tuvima.com/products/library/guides/remote-access/) · [Troubleshooting](https://docs.tuvima.com/products/library/guides/troubleshooting/) |
| Understand how it works | [The pipeline](https://docs.tuvima.com/products/library/explanation/how-the-pipeline-works/) · [Universes and Series](https://docs.tuvima.com/products/library/explanation/how-universes-work/) · [Privacy](https://docs.tuvima.com/products/library/explanation/privacy-local-first/) |
| Contribute or extend | [Contributing](https://docs.tuvima.com/products/library/develop/contributing/) · [Developer setup](https://docs.tuvima.com/products/library/tutorials/dev-setup/) · [Build a plugin](https://docs.tuvima.com/products/library/guides/building-a-plugin/) · [Add a provider](https://docs.tuvima.com/products/library/guides/adding-a-provider/) · [Architecture](https://docs.tuvima.com/products/library/architecture/technical-overview/) |
| Look something up | [Configuration](https://docs.tuvima.com/products/library/reference/configuration/) · [Media types](https://docs.tuvima.com/products/library/reference/media-types/) · [Engine actions (API)](https://docs.tuvima.com/products/library/reference/api-endpoints/) · [Feature status](https://docs.tuvima.com/products/library/product/status/) |

Internal planning documents (product overview, architecture decisions, design system and feature specs) are indexed in [engineering/README.md](engineering/README.md).

## Contributing

Bug reports, documentation fixes, metadata providers, plugins and code are all welcome. Start with [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md).

The weekly [live metadata checks](CONTRIBUTING.md#live-provider-checks) explain provider errors, setup issues and possible regressions separately. Pull requests use offline examples.

The Web CI job checks that Series titles and cover art stay clear of each other in Chrome. See [Series browser checks](scripts/visual-qa/series/README.md) to reproduce the desktop, tablet and phone layouts locally.

Before publishing a Docker image, CI checks startup and restart on both AMD64 and ARM64. See [Docker smoke tests](tests/container/README.md) to run these checks locally.

## Security

Please report vulnerabilities privately, as described in [SECURITY.md](SECURITY.md). Don't post security details in public issues.

## Community

Use [Issues](https://github.com/Tuvima/tuvima-library/issues) for questions, ideas and bug reports.

## License

Tuvima Library is free and open-source software under the [GNU AGPLv3](LICENSE). Anyone can run, study, improve and share it, and anyone who offers a modified version over a network must share their changes too. See [what the license means for you](https://docs.tuvima.com/products/library/policies/license/) and the [third-party notices](THIRD-PARTY-NOTICES.md).

---

<div align="center">

**You already own the stories. Tuvima Library makes them easier to find, understand and enjoy.**

</div>
