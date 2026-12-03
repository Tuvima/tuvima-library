# 0016 — Engine logic lives in the Application module; the shell keeps only what is bound to requests

**Date:** 2026-12-03 (spec: [Engine and Dashboard health pass](../../specs/engine-and-dashboard-health-pass.md), decisions D2, D14, D16, D17; packets WP22 to WP29) · **Status:** Accepted

## What
The Engine's logic (the read side, libraries, editing and matching, playback, plugins, backups, networking, the background workers) lives in the **Application module** (`src/MediaEngine.Application/`), filed by **area**: one top-level folder per area, namespace `MediaEngine.Application.<Area>`, registered by one `Tuvima<Area>ServiceCollectionExtensions.cs` beside it, tested in `tests/MediaEngine.Application.Tests/<Area>/`. Today that is 51 areas, 1,037 files. No loose service files: every service belongs to a named area (D16).

The **shell** (`src/MediaEngine.Api/`, the Engine's web host) keeps only what is bound to receiving requests and live connections: connection points (`Endpoints/`), live-connection hubs (`Realtime/`), request middleware, request-bound security (`Security/`), start-up wiring (`Program.cs` and `DependencyInjection/`) and developer support. Its `Services/` folder is a **fixed allow-list of 68 files**, each with the reason it cannot move, in `tests/MediaEngine.Application.Tests/shell-services-baseline.txt`. A new service never starts in the shell; a file may leave the list, never join it.

### What the Application module may lean on (D14)
The Domain and Contracts modules, plus the data store (`Storage`), `Providers`, `Ingestion`, `Intelligence`, `Processors`, `AI`, `Identity` and `Plugins` modules, and a short list of libraries (hosting and logging abstractions, imaging, document readers, cron, the model runtime). It may **never** lean on web hosting (no ASP.NET types, no `HttpContext`, no `IResult`, no hub context), never name the shell or the Dashboard, and never reference a leaf plugin project. Where a service needs something only the shell can supply (who is asking, the request in flight, a live connection), the Application module owns an interface and the shell implements it. Four guardrails hold this: `ApplicationBoundaryGuardrailTests` (no web hosting, no shell, only the allowed project references), `ShellServicesShrinkGuardrailTests` (the shell's service list only shrinks, and every entry has a reason), `ShellSeamsRatchetGuardrailTests` (the files that still lean on the shell's security and request types only go down) and `AreaLinkRatchetTests` (D17: how many files of one area import another area only goes down; today 126 pairs of areas, 245 files, none may rise and no new pair may appear).

### What stays in the shell, and why
The 68 allow-listed files stay because each one needs something the Application module may not hold:
- **Who is asking:** `HttpContext`, the shell's authority resolver and `CatalogueResourceAuthorizationService`, or `PlayerCatalogueScope` (the signed-in person's catalogue scope). The largest group: the bookmark, cast, playback-capability and collection-artwork services.
- **Web hosting types:** ASP.NET Data Protection (cast and streaming grants), a SignalR hub context (live updates, Watch Together pushes), `IResult` answers (the retail-match writer), the health-check types.
- **Packages the Application module does not carry:** Serilog (the shipped-provider file repair), the Fandom lore plugin project (`PluginUniverseLoreService`).
- **Files that wait on one of those files** (for example the services that call a web-bound neighbour).

Each reason sits on the line above its file in the list. A file leaves the list only when the seam it waits on (who-is-asking, Data Protection, an `IResult`-free retail-match writer, Serilog) has been designed and built, and the lower count is appended to the recorded chain in `ShellServicesShrinkGuardrailTests` in the same change.

**The `WatchTogether/` folder line.** `shell-services-added-by-other-threads.txt` holds one line, `WatchTogether/`. It is not a second allow-list. It exists only to keep two web-bound files (`WatchTogetherLiveChannel`, the SignalR hub context, and `CatalogueWatchTogetherTitleAccess`, the shell's catalogue authorization) out of the seam ratchets that count files naming the shell's security and request types, because they were added to the folder by another thread while the move was running. Both are on `shell-services-baseline.txt` with their reasons, and a test fails for any other file under that folder, so the line covers nothing new. It can go when the two files do.

## Why
- **Maintenance:** before this, the shell's services folder held 794 files and 169,000 lines beside the connection points, so a change to one rule meant searching a pile. Named areas say what a file belongs to, and a link between areas can only go down.
- **Reliability:** logic that cannot name a web type can be tested without starting a web host, and the Engine's start-up file stays a short list of steps.
- **Extensibility:** a new area is a folder, a registration module and a test folder; nothing else changes.
- **Cost of the alternative:** wrapping each of the 223 service files that use the data store directly in a new interface would add code with no benefit to anyone using Library, so the Application module leans on the data store module directly (D14).

## Trade-offs accepted
- After the move any area can still reach any other, so the area-link ratchet records the links rather than removing them; removing one is later work.
- The shell keeps 68 files that read as "services" but are web-bound. They stay behind interfaces the Application module owns where one exists.
- The moves changed names (modules) and paths only; the app's ingredient list, background services and Engine actions are compared before and after by the Engine snapshot tests.

## Revisit if
The who-is-asking, Data Protection, Serilog or plugin-leaf seams are built (files then leave the list), or the area-link ratchet shows a pair that should be merged into one area.
