# Settings review and server activity plan

> **Status** Implemented, field checks pending · **Version** 4 · **Last updated** 2026-12-13 · **Related docs** [Profile and Household](archive/profile-and-household.md) · [Playing now](playing-now-and-general-tabs.md) · [Settings alignment](archive/settings-alignment.md) · [Design system](../design/design-system.md)

[Start the guided walkthrough](../../design/mockups/settings-and-server-activity.html) · [Findings](#3-what-fails-and-what-is-missing) · [Page-by-page review](#4-page-by-page-review) · [Measurement rules](#5-what-the-numbers-mean) · [Delivery and evidence](#6-work-packets-and-evidence)

**Design review complete · December 13.** Shy reviewed the guided mocks and approved the design direction for the 15 existing settings pages and the new Server Activity page. The three critical fixes below are implemented. Shy approved all three stages and 30 days of local diagnostic history with an Off control on December 13. [Section 8](#8-release-scope) records the scope. Sections 3 and 4 describe the original build for comparison.

| Critical fix | What changed | How to check it |
|---|---|---|
| F1 · Playing now | Count live sessions separately from conversion jobs. Associate real stream reads with the device or browser session. Show a shared job once. Keep offline requests separate. | [Session tests](../../tests/MediaEngine.Application.Tests/Playback/PlayingNowTests.cs) cover two people with zero, one or two jobs, two devices sharing a profile, a switch to direct playback, closing one device and private titles. |
| F2 · Playback → Advanced | One editor owns hardware and optimized copies. Immediate changes preserve unsaved fields. A failed save keeps the draft. | [Editor tests](../../tests/MediaEngine.Web.Tests/PlaybackPageTests.cs) exercise both save orders and retry. Simultaneous edits in separate browser tabs remain outside this fix. |
| F3 · Live TV | Use the Engine’s registered routes. Offer Retry on a failed read. An unavailable recording folder cannot be edited as if it were blank. A failed tuner check leaves usage unknown. The administrator permission is read-only because server administrators can always record. | [Client tests](../../tests/MediaEngine.Web.Tests/EngineApiClientLiveTvTests.cs) cover reads and writes. [Panel tests](../../tests/MediaEngine.Web.Tests/LiveTvSettingsTests.cs) cover loading, denial, recovery and settings. |

## 1. Goal and recommendation

**Fix the counts and saves first. Give admins one place to see what is happening. Keep personal settings about the person using the app.** The existing dark layout, Settings groups, per-person pages and live conversion controls are worth keeping. Most confusion comes from switching whose information is being shown, or mixing live work into configuration pages.

Two people can watch the same movie while the server converts it only once. The original list could show one viewer. A beautiful chart built on that count would give an administrator the wrong answer. The first milestone was a trustworthy live list. The next is being able to explain yesterday's slowdown without turning on a technical log.

### Product walkthrough

[Open the guided mock](../../design/mockups/settings-and-server-activity.html) and choose **Next** to review 29 screens across 16 destinations. **Previous** retraces the tour. Use the top screen picker to jump to a particular view. The role picker shows how access changes. **Phone view** narrows the layout on desktop. The mock uses invented examples. Some controls illustrate proposed outcomes and have no action.

Each numbered change has a matching work packet in section 6. The walkthrough describes the reviewed design. The sample activity and measurements are illustrative.

1. **Change my own settings (WP3).** Avery picks their picture and opens **My profile**. Preferences offers Watching, Listening, Reading, Home and a clearly separate **This device**. Subtitles follow Avery. A surround sound override stays in this browser. Shared row order is under Libraries. Avery can tell where a change will apply before making it. Signing in as Morgan and switching to Avery never makes Morgan's password look like Avery's.
2. **Help another person without becoming them (WP3).** Morgan opens **Household → Avery**, sees the household and name throughout, and changes Avery's subtitle preference where permitted. Morgan remains the person using the app. There are no controls for Morgan's browser on Avery's page. Access & safety explains what Avery can use and why. Selecting Morgan's own row opens My profile. A family with one sign-in can still have several profiles.
3. **Manage a sign-in (WP3).** A server administrator sees “No sign-in” on Avery's page, chooses **Add sign-in for Avery**, and sees Avery and the household already selected. The confirmation names the profile that will open. The administrator can return to Avery. Removing a sign-in and deleting a profile have separate wording and consequences.
4. **See who is playing what (WP2, WP4).** From the top activity indicator or **Server → Activity → Now**, Morgan sees Avery watching an episode on the TV and Jo playing the same episode on a tablet. Two sessions, one picture conversion. A paused audiobook and a queued mobile copy have their own labels. The viewer's position is independent of how much the server has prepared. A direct stream has no conversion to stop.
5. **Explain a problem (WP1, WP4).** Open Jo's row. The tablet requested a lower resolution. The details show original and delivered quality, which tracks changed, where the work runs, and whether it keeps up. Follow the link to the relevant limit or open Performance at that moment. If the server cannot verify the reason, it says so. Changing hardware and then saving the limit must retain both after reopening.
6. **Check last week (WP5).** Under Usage, choose seven days. Select the busiest day or a profile to see the matching History entries, with time, device, method and outcome. Back preserves the date and filters. An admin can reconcile the hours with the entries and see how many plays have unknown delivery. A member sees their own Activity only.
7. **Separate library problems from playback (WP1, WP6).** An idle scanner and a movie folder waiting for a metadata source can coexist. Library jobs explains the hold and links to the correct source. A failed TV source load offers Retry without claiming there are no tuners. An unavailable plugin page never becomes a dead end.
8. **Use it on a phone (WP3, WP4, WP6).** The Settings menu stays reachable from My profile. The selected tab is in view. A small screen shows the same authorized session, a full-width detail view, and a back action that restores the list. Nobody needs to guess what “Watch…” means.

**What stays the same.** Profiles retain their preferences, personal history, restrictions and lists. Existing household limits, PIN checks, administrator unlocks, private media boundaries and local storage remain. The player, profile picker, first-run setup, content matching and backup format are outside this redesign. No external analytics service, remote-control player, new access grant or automatic publication of viewing data is proposed.

## 2. Scope and navigation

The main review covers all **15 Dashboard menu pages** across environments, including the three developer tools grouped on one page, conditional tabs, child pages and phone layouts. Native settings are covered separately below. The review reflects the baseline before the three fixes above.

| Group | Proposed order | Why |
|---|---|---|
| Personal | My profile · Security & devices | These are about the active profile or the signed-in account. Name each explicitly. |
| Household | People & limits | Only for people who can manage a household. Keep **Household** as the familiar entry label if this is the only row, omitting the extra heading. |
| Library | Libraries · Playback · Live TV | Keep familiar places. Label Playback “Server playback” in search and help. It controls shared delivery. |
| Server | **Activity** · General · Sign-ins & households · Network & remote access · Local AI · Plugins when available · Integrations · Backups · System | One new page. Remove the two operational tabs from General. System keeps machine health, tools, schedules and logs. |
| Developer | Developer Tools | Development environments only. |

**Activity tabs** are Now, History, Usage, Performance and Library jobs. Keep the current Playing now and Library activity addresses as the destinations of Now and Library jobs. Change their menu placement, title, selected tab and incoming links together. No duplicate pages or blanket redirects. The busy indicator opens the relevant tab, with both destinations offered when both are busy. Keep a route to Activity when idle. The Settings entry still opens My profile.

| Viewer | Personal | Household | Server |
|---|---|---|---|
| Member | Own profile and permitted sign-in actions. Name the account even when a different profile is open. | No management. | No monitoring or counts. |
| Kid | Existing standalone Profile, Activity and read-only Taste. | No management or import into Settings. | None. |
| Household administrator | Same personal controls. | Own household only. Preserve allowed member preferences, limits and audited history. | No cross-household live monitor, authentication policy or new export rights. |
| Server administrator | Same personal defaults. | Authorized households and people. | All permitted administration after required unlocks. Access to a title still follows private media rules. |

Use **Me** by default even for an administrator. Move cross-person Activity and read-only Taste comparisons out of personal tabs into People & limits, with an explicit group selector. Keep personal export, permitted administrative export and existing deletion authority. Do not drop a capability when moving its entry point.

## 3. What fails and what is missing

These are the original findings. Changes for F1–F11 are in the working tree. The checks in section 7 still require real equipment, media, network conditions and user roles. The review suggestions below also include longer-term options outside the first release.

**Evidence key** — **Observed** means a browser result or a focused running check in a disposable Library. **Traced** means the controlling code or configuration was read. **Gap** means the experience is absent or incomplete. **Design** means a usability recommendation. P0 protects correct results or restores a blocked function. P1 is the next usable release. P2 is refinement.

| Priority and evidence | Finding | Reproduce and accept the fix |
|---|---|---|
| P0 · Observed · F1 | Playing now can drop or misidentify simultaneous viewers. It matches a job to the latest viewer of a file, then suppresses other rows for that file. | Two live profiles, same file. With zero, one and two running jobs the observed pairs of (watching, distinct profiles shown) were (2,2), (1,1), (2,1). Require (2,2) in each case. Also test two devices on one profile, which should read (2,1). |
| P0 · Observed · F2 | Playback → Advanced can undo a successful hardware save. Separate panels hold older copies of all settings. | Choose Processor only, wait for save, change maximum active encodes from 1 to 2, save and reopen. The stored mode went Automatic → Processor only → Automatic. Require Processor only and 2, in either edit order, including a failed second save. |
| P0 · Observed · F3 | Both Live TV tabs failed. Four list/settings reads returned “not found”. Sources also claimed “No sources yet”. The Dashboard and Engine use different addresses. | Open Sources and Recording with a signed-in admin. Require successful source, tuner, recording-folder and permission reads, or a specific actionable refusal. Verify writes separately. A second test client reached the registered addresses but was refused access. Changing the address alone is unproven. |
| P1 · Observed · F4 | A switched member profile with no sign-in saw “Your password” leading to the original administrator's sign-in name and password controls. This establishes confusing ownership. No account change was attempted. | Sign in as Morgan, choose Avery, open Security. Name the account, separate it from Avery's PIN, recheck authority for each action and keep sensitive actions behind existing proof. Test denied saves. |
| P1 · Observed · F5 | Movies showed “Up to date”, “Folder offline” and “Waiting for a source” together. Its naming example was a sample book ending in .epub. | Use an available Movies folder with no identification source. Say “Scan idle · Movies needs a source”, link to the source setup, and preview a film filename. Disconnect the drive and show a different remedy. |
| P1 · Traced · F6 | Kids' standalone overview draws Import outside the adult check. Its destination is in Settings, which sends a Kid home. | Hide that entry for Kids. Confirm standalone Activity and Taste still work. |
| P1 · Traced · F7 | Production hides the partial Plugins page. Local AI offers “Open Plugins” unconditionally. Phone navigation also omits Local AI, Plugins and Integrations even though their routes can be available. | Check every incoming link against actual availability and authority. Offer an explanation or a supported setup path. Do not enable unfinished plugin installation to repair navigation. |
| P1 · Traced · F8 | Playing now filters only the rows. Counts and Stop all unwatched still cover the whole server. A failed bulk stop has no result message. The last list can remain actionable while disconnected. | Filter by device with a hidden idle job. Label global totals, scope or suppress bulk actions while filtered, name the affected jobs, recheck on the Engine and report stopped, skipped and failed. Disable actions on stale data. |
| P1 · Observed · F9 | On a 390 px phone Watching and Listening truncate. The Live TV Add an IPTV source button clips at the right edge. A direct visit to Playing now or Advanced can show only the first tabs. My profile and Household lack the Settings page chooser shown elsewhere. | Wrap source actions. Keep the active tab visible after deep link, Back and resize. Put one Settings menu in the header. Test long labels, zoom and keyboard navigation. |
| P2 · Observed · F10 | ExifTool installation failed here. The log named an empty archive entry. Tools and Logs both surfaced the failure. | Validate the supported archive and installer on each platform. Retain verification checks and show affected features, retry and a manual option. This single Linux result does not establish failure on other machines. |
| P2 · Traced · F11 | Maximum active encodes allows 1–4 in the form and the Engine accepts 1–8. Prepared download quality uses a choice control but waits for the form save. | Agree one supported range with the runtime, expose it from one source and preserve existing values. Mark the whole draft group explicitly or save that choice immediately and independently. |

**Missing today.** There is no single server view connecting the people watching, the conversion taking place, the measured impact on this computer and the matching historical session. Personal Activity already provides useful history. It cannot explain a conversion or reliably reconstruct bandwidth or peak concurrency. The earlier Playing now plan described a Right now pair of cards on General. The tested General page shows name, address, installation and language instead. Use Activity as the shortcut and destination. Do not add another copy of the dashboard.

## 4. Page-by-page review

Read each row as a recommendation. Existing functions were seen on screen or traced in the implementation. Loading a page does not establish that every operation succeeds. F1–F11 above carry the evidence for defects.

### Personal and household

| Page or tab | What is useful now | What to change, remove or explain |
|---|---|---|
| 1 · My profile → Profile | Clear picture, name, PIN, links to password and devices, personal stats, Continue, recent activity and taste. | Keep identity first. Promote Preferences next to Edit. Label Import **Import lists & settings** and make it secondary. Replace four empty panels with one first-use message. “Last 30 days” currently includes “Right now” and “All time”. Use **Your activity** with a period per figure. Count sign-ins as sessions unless unique devices are known. |
| Import | File or link recognition covers lists, collection packs, bookmarks and plugin settings. | Preview destination, changes, duplicates and skipped entries before applying. Identify privileged formats early. Keep media files in Libraries → Import folder. Fix F6. |
| Preferences → Watching | Resume, chapters, spoilers, quality, skips, audio, subtitles, device test and invitations. | Too long and mixes scopes. Group playback, languages and skips. Move lyrics to Listening, device overrides to This device. Show the effective quality and which limit wins. Keep personal Watch Together consent here. |
| Listening | Skip amounts, rewind on resume and end-of-chapter sleep. | Keep compact. Label when settings only affect audiobooks. Explain any shared video/audiobook chapter preference once and link to it. |
| Reading | The live sample makes theme, type, spacing, size, layout and width understandable. | Keep the sample visible while adjusting. Distinguish flowing book defaults from fixed pages and title overrides. Add reset to defaults with preview. |
| Home and More | Banner, slide count, new items, media types, personal and shared rows, theme music and weekly digest. | Retire the vague More selector. Put the two extras under **Home & appearance**. Keep personal hide/order here. Shared rows affect everyone with access and belong in Libraries → Rules. Preserve who can change them. |
| Activity | Search, dates, groupings, filters, export and authorized history deletion. Admin scope can be buried in Filters. | Pin My activity to self. A person's Activity stays on that person, even after clearing filters. Give authorized comparisons a separate entry. Show what a history deletion affects, including reports, before confirming. |
| Taste | Genres, moods, eras and other inferred or chosen tastes. Admins can inspect group views. | Explain how a suggestion arose and whether a change affects future suggestions. Keep edits self-only, separate read-only comparisons and avoid showing a blank section per category. |
| Linked accounts | Appears when a plugin needs a personal connection. | Keep conditional. Distinguish a personal connection from a shared provider key. Show last success, permissions, reconnect and disconnect consequences. |
| Access & safety | Conditional roles, PIN protection and private media controls. | Keep sensitive disclosure rules. The self view used “Lets them” and “other people” in this run. Use first person for self, a name for another person. Omit inapplicable controls. |
| 2 · Security & Devices → Sign-in | Password, sign-in name, extra protection, sign out elsewhere, photo access history and conditional Tuvima ID. | F4 first. Put the actual account above account controls. Keep photo access tied to the profile. Hide unavailable promotional panels unless the user can do something about them. Explain PIN vs password in one line. Confirm whether Tuvima ID plan deadlines should show local calendar dates or UTC dates. |
| Devices | Signed-in browsers and paired apps in one place. Admins can filter by household and profile. | Personal entry starts with this account, person entry retains the existing profile filter, management offers All explicitly. Distinguish last seen from playing now. Show profile, sign-in, device and impact before revoking. |
| 3 · Household | People grouped by household, add profile, rename, shared Kids ratings and server-controlled library ceiling. | Call the row **Household** and put the household name on the page. Separate people from shared rules. Explain that creating a profile does not issue a sign-in. Do not repeat rename in two unrelated forms. |
| Person → Profile | Picture, name, PIN, sign-in link, devices and roles. | Keep identity and sign-in status. Move roles to Access & safety to match self. Use one delete entry there, away from picture editing. Keep photo disposition and last-admin protections. |
| Person → Preferences, Access & safety, Activity | Reused controls correctly omit Home and the current browser for another person. The tested member's Access showed Vault, Kids and Delete. | Carry a persistent “Editing Avery · Oak household” line. Show effective ordinary libraries and restrictions with their source. Link to shared rules. Respect view-only limits and existing audit logging. Avoid inventing individual overrides unsupported by the Engine. |

### Library

| Page or tab | What is useful now | What to change, remove or explain |
|---|---|---|
| 4 · Libraries → Libraries list | Areas, totals, statuses, folder popovers, add, scan, edit and pinned Import folder. | Separate count of titles from count of libraries. Give blocked rows the actual cause and next action (F5). Use **Scan all libraries** vs **Scan Movies**. Keep Import as the row's dialog. Show destination readiness before upload. |
| One library | Folders, File handling, Activity and conditional Lookup. Managed paths can allow writes. Per-library Activity reuses the jobs view. | Show effective server → library → folder rule with a media-specific example. Indicate read-only protection before offering move, tag, NFO, duplicates or recycle choices. Preview number and kind of files affected. Keep private-library controls separate. |
| View kinds | Folders, Access, File handling and media Activity. Documents have their own rules. | Show personal versus shared destination, owner, permissions, duplicate handling and recovery before adding. Do not assume a missing count is zero. No private names in server charts. |
| Needs Review | Queue, search, filtered entry from a library, link to activity. | Keep the queue. Show why a match is uncertain, evidence and next safe action. Return to the same filters and position after correction in the existing item editor. Distinguish a blocked provider from a bad match. |
| Matching | Ordered providers by type, primary/fallback and setup state. Existing copy correctly limits changes to future matches. | Make Needs setup lead to the supported connection/test action and back. Show why the fallback ran for a sample title. Keep credentials out of this table. |
| Rules | Duplicate policy, write schedule, artwork and write now. | Label as shared defaults. Show exceptions and next run, consolidate shared display rows here in a separate group. Avoid another full file editor. |
| 5 · Playback → Quality | Remote quality, upload protection, reserve and bandwidth test. | Rename **Streaming**. Put maximum live conversions, paused allowance and idle stop together here. Explain upload capacity vs measured traffic. Link to System → Tools for speed tests. |
| Mobile versions | Progress, pause, active hours, speed check, storage, eligible libraries, optional High and cleanup. | Show eligible/blocked films and reason before the calendar. Explain automatic film versions versus cached download copies. Label which cleanup can touch which files. Keep originals protected. |
| Watch together | Announcement destinations, title disclosure, chat state and external connection switch. | Start with availability and privacy. Replace inverted “Turn all off” with **Send announcements**. Edit event routing once in Notifications, with a filtered link here. Keep invitations and Kids consent separate. |
| Internet radio | Opt-in directory with clear external connection disclosure. | Keep off by default. Show station test, unavailable stream reason and who can use it. Replace unrelated remote streaming page description. |
| Advanced | Hardware choice, cache, scheduling, scrub previews, music analysis, checks and tool status. | F2/F11. Separate immediate choices and draft fields visually. Put playback limits on Streaming. Move music analysis beside music library processing with one shared owner. Keep links to the active job and Tools, remove repeated values. |
| 6 · Live TV → Sources and source detail | Intended tuner discovery, USB/IPTV setup, guide, groups, channels and matching. | F3 blocked the original review. Show connection → channel count → guide coverage → last refresh. Keep failed, empty, refreshing and partial states distinct. Offer a test channel before saving. |
| Recording | Managed TV folder and per-profile recording permission. | Check folder writability and free space before scheduling. Show conflicts, tuner availability, next recording and last result. Explain watching vs recording permission. |

### Server and developer

| Page or tab | What is useful now | What to change, remove or explain |
|---|---|---|
| 7 · General → Name and address | Name, local address, copy, install, QR and region. | Keep server identity and installation here. Label language as shared. Link to Network for connection tests. Drop the generic description on unrelated tabs. |
| Notifications | Home messages, channels, tests, events, delivery history and mail server. | Separate **Message the household** from automated alerts. Show audience including Kids, what leaves the computer and test result. Collapse mail setup until needed. One editor for event routing. |
| Library activity | Current work, progress, background tasks, per-area batches and history. | Move intact to Activity → Library jobs. Distinguish waiting, blocked, failed and idle. Keep per-library links and private progress scope. Separate ingestion history from viewing history. |
| Playing now | People/device filters, title, profile, device, direct, repackaging, audio, picture, encode slots, countdown and Stop. | Promote to Activity → Now. Fix F1/F8. Show both viewer position and job progress, explicit pause, measured rate, reason and diagnostics. Keep off-line preparation separate. |
| 8 · Users & Households → Users | Sign-in → profile → household mapping, invites, temporary passwords and account actions. | Rename page **Sign-ins & households** and first tab **Sign-ins**. Link the profile name to the person. Reuse existing-profile selection on the Add flow. Explain invitation expiry and removal impact. |
| Households | Create, rename, remove, counts and removal blockers. | Retain lifecycle actions here. Add **Manage people & limits** for the chosen household. Use the same rename dialog from either entry. |
| Advanced | Passwords, passkeys, external providers, session and invite lifetime, extra home ranges. | Name it **Sign-in policy** in help. Explain affected future sessions and last working sign-in before saving. Link trust ranges to Network, distinguish trust from reachability. |
| 9 · Network → Home | Test connection, LAN visibility, TV apps, local name and discovery. | Separate “reachable here” from “reachable away”. Remove repeated Reach from other devices heading. Keep QR/name edits in General. Give a specific test result per client. |
| Remote access | Guided setup, existing proxy/tunnel and router option. | One start action with alternatives below. State changes, sharing and rollback before opening anything. Show the last independent outside check, time and failure reason. |
| Advanced | Ports, router, trusted proxies, diagnostics and reset. | Reconcile the proxy-first guidance with the router option. Preview disruption, reconnection address and reset effects. Collapse technical facts until requested. |
| 10 · Local AI → Status and models | Locality, model choice, requirements, benchmark and plugin usage. | The fixture showed both switched off and Broken. Use Off, Setup needed or Failed as applicable. Lead with the missing requirement and a working remedy (F7). Show download size and available space first. |
| Advanced | Runtime, model path, benchmark reset, allowance and recent usage. | Keep advanced. Clarify hourly budget vs seven-day usage, last throttled plugin and next retry. Group saves by effect. |
| 11 · Plugins | Categories, filters, cards/list, upload, restore, per-plugin Set up, Activity and File. Partial in production. | Preserve feature gates. Separate approved management from raw file tools in any future production release. Show permission, outward data, dependent libraries and removal effects. |
| 12 · Integrations | Wizard, Overview, Access, Keys and conditional Deliveries. | Explain app permission vs installed plugin vs paired device. Remove the duplicate New integration action on empty pages. Keep expiry, last use, revoke, test and delivery result together. |
| 13 · Backups → Back up and restore | Key inclusion, create, restore staging and automatic schedule. | Lead with last successful **and last verified** backup, next run and coverage. Keep “media excluded” visible. Preview destination, secrets, restart and rollback before restore. |
| Destinations and Advanced | Local test, extra destinations, plan-dependent cloud, pending progress retention, monthly check and archive size. | Distinguish connection test, completed backup and verified restore. Name retention by destination. Explain what expires. Show cloud eligibility without an unusable action. |
| 14 · System → Health | Version, uptime, addresses, processor, memory, storage and data store. | Keep as inventory. Label Engine process vs whole machine. Link to Performance for trends. Do not count the same drive twice. |
| Tools | Capability test, graphics fallback, required programs and features. | Preserve one test owner and measured date. Separate unavailable acceleration with working fallback from playback failure. Link each missing tool to affected pages. Fix F10 if reproducible. |
| Scheduled tasks | Current state, cadence, last/next run and owner. | Put running and failed first. Give each failure a last result, next retry and logs link. Distinguish continuous work from a task awaiting a schedule. |
| Logs and Advanced | Events, technical log, retention and support export. | Keep events readable, link errors to a related job/session with a non-sensitive reference. Show redaction preview. Keep operational logs and viewing history on separate retention policies. |
| 15 · Developer Tools | Provider Tester, Enrichment Tester, Development data. | Keep development-only. Identify read-only lookups vs external requests vs destructive test resets. Show target and confirmation before resets. Replace obsolete “Operations” text with Library jobs. |

### Companion app boundaries

The following is a source review. Actual devices still need validation. Keep server administration in the Dashboard.

| Surface | Keep and clarify |
|---|---|
| Android phone/tablet and iPhone/iPad | Server connection, profile switch, photo access, Wi-Fi/download limits and sign-out. Distinguish device storage from server mobile copies. Explain re-pairing and offline effects before sign-out. |
| Android TV and Apple TV | Keep frame-rate matching local. Android TV also has density and motion. Label device-only choices and provide a reset. Avoid claiming identical features on every TV. |
| Samsung/LG web TV and Roku | Keep web TV quality/HEVC, density and motion separate from server quality. Roku's density, motion and player skip controls stay local. Use remote-friendly focus and explain the active playback method when available. |

### Look, feedback and accessibility

Keep the dark surfaces, purple selection, restrained headings, flat tabs and one back link. Use rows for edits, cards only for comparable numbers or self-contained sessions. Put a target name beside every management heading. Replace repeating page introductions and generic amber Advanced warnings with the actual consequence beside the risky field. Reserve amber for action needed and red for failure or destruction. A word always accompanies color.

On a phone, retain one title and a Settings menu. Use one full-label selector instead of a second cramped tab strip. Stack facts in reading order, keep targets at least 48 px high, allow long names to wrap and reserve space above the dock. Keyboard and screen-reader users get named buttons, focus return, textual chart summaries and status announcements only when state changes. Preserve filters and scroll on Back. Save ordinary switches immediately, show inline confirmation, roll back on failure. Keep multi-field forms as visible drafts with Save and leave-page protection.

## 5. What the numbers mean

Use the useful parts of Plex's session inspector and Tautulli's reporting workflow. Start with a person and a title, explain the delivery path, then let the administrator validate a trend against its underlying sessions.

| View | First screen | Evidence on demand |
|---|---|---|
| Now | Active, paused and preparing separately. Profile, title/episode, device, local/remote/unknown, elapsed/total, play state, method and last update. Filter by person, device or method. | Sign-in when different, player/version, start time, copy used, original → delivered container, resolution, video/audio codecs and channels, HDR conversion, subtitles, reason, actual encoder, speed, frame rate, buffer events and outbound rate when measured. |
| History | Recent completed, stopped, failed and expired sessions. Date, person, client, title, media, library, connection, method and outcome filters. | Open a row for time played vs position, quality changes, stalls, end reason and nearby server events. Preserve personal Activity, including reading and list additions, as a different record. |
| Usage | Today, 7 days, 30 days and custom dates. Starts, played time, unique profiles, peak concurrency, daily trends, method split and measurement coverage. | Rank titles, libraries, profiles, devices and clients by starts or time. Select a bar, failure or method to open matching history. Include unknowns. Keep Watch, Listen and Read separate. |
| Performance | Recent Engine CPU and memory, conversion workers, slot occupancy and outgoing stream traffic. Show queued work and disk pressure alongside stalls. | Select a time window and see overlapping sessions, background work and failures. Label host vs process, actual GPU measurement vs configured acceleration and outbound bytes vs a quality target. |
| Library jobs | Current and waiting work, cause, affected library, retry, last success and batch history. | Open the existing filtered library, provider, Tools or event log. Do not count scans, file conversion jobs or downloads as viewers. |

**Counting contract**

- Count active player sessions by stable session identity. Count distinct profiles separately. A shared stream, Watch Together room, device, title, conversion job and player session are different things. A manifest alone means **Starting**. Reconcile it with the first player report and expire it if no report arrives. Keep paused sessions separate from playing even if they still protect an encode.
- One play starts on first confirmed forward playback per session. Merge retries of the same session. Separate attempts that failed before first play. Exclude seeks, pauses and stale gaps from played time using the existing credited play intervals. Label it **viewer time**. Two simultaneous ten-minute plays equal 20 viewer-minutes and peak 2. Split intervals across local midnight and daylight-saving transitions, count the start once. Use server timezone, show it in reports and store instants in UTC.
- Peak is the largest overlap of confirmed playing intervals, with ending intervals removed before same-time starts. Do not infer peaks from start/end spans containing pauses. Video delivery categories are direct, repackaged, audio-only conversion, picture conversion and unknown. Count a mixed session once by highest confirmed work. Show changes in its detail. Percentages identify the denominator and unknown count. No speculative historical backfill.
- Only a verified output or stream host can establish actual delivery. Record constraints separately from observed results. A selected copy is not proof of a live transcode. Use stream bytes over elapsed time for throughput. Count delivery once at one boundary. Label estimates. Missing GPU, buffer, dropped frames, network or reason data reads **Unavailable**. Do not infer stalls from low speed alone.
- Start with Watch. Add Listen where player reports are complete. Existing Reading history stays independent of playback concurrency. Declare gaps for offline, older clients, unsupported live TV and external playback. Deduplicate delayed reports. Gaps in coverage are visible beside totals.

**Privacy and cost.** Restrict the monitor to effective server admins. Apply scope before queries, totals, rankings, downloads and thumbnails. Keep Vault masked in live rows, suppress titles, art, filenames and identifying drill-down for restricted content, and exclude private content from identifiable reports. Never collect chat text, raw addresses or media paths for analytics. Clear data on logout, role loss, expiry or profile change. Audit administrative reads and actions under the existing rules. No extra sharing with plugins or notification channels.

Proposed defaults for review are a 15-minute in-memory performance window, optional 24-hour minute summaries and 30 days of new local diagnostic detail. Retain existing personal history under its own rules. Prior to enabling durable reporting, disclose it, allow Off and shorter windows, define backup exclusions, and make deletion purge related projections and invalidate aggregates. Use bounded batches and indexed pages. Keep collection off the playback request path. Monitoring failure must never interrupt playback.

**Failure behavior.** Show loading until a successful read, a dated last-known view with disabled controls on a brief outage, and no cached identities on authority loss. Distinguish empty, filtered-empty with Clear filters, missing measurements and partial client reporting. Retry without duplicating rows. An authorized Stop applies to a named conversion only. Confirm when it can interrupt anyone, name all affected sessions and reject a changed target. There is no generic Stop button on direct play.

## 6. Work packets and evidence

### Critical fix checks · December 13

The build with warnings treated as errors passed. The focused runs passed 44 Engine and 34 Dashboard tests. The Dashboard checks used a disposable administrator and household member.

- **Playing now.** The three original two-viewer cases now show two sessions and two distinct profiles each. Two devices sharing one profile show two sessions and one profile. The test supplies actual read events to the registry. It does not measure playback performance on physical devices. One session with just one candidate job keeps its combined row while waiting for a read. Multiple candidates without a matching read remain separate.
- **Playback.** On a disposable server, starting at Automatic and one slot, selecting Processor only and saving two slots left both values in the stored settings and in the reopened editor. The reverse order and failed save with retry are covered in the component tests.
- **Live TV.** In a signed-in administrator session, the four reads returned HTTP 200. With no tuner configured, Sources displayed its empty state. Turning off a regular profile’s recording permission and restoring its default each returned 204. The permission remained off after a page reload and came back on at reset. An administrator’s recording permission stays on by design. The Dashboard now explains that rule and disables that switch. A nonexistent recording folder returned 400 and displayed “That folder does not exist.” Physical tuner discovery, guide refresh and end-to-end recording require separate testing.
- **Layout.** Checked the affected Dashboard pages at 1920 × 1080 and 390 × 844. Followed the mock’s Next action through 29 screens at widths of 320, 390, 768, 1024 and 1440 pixels. The live Dashboard’s phone issues are tracked in F9. The mock does not implement those fixes in the app.

**Additional finding during validation.** The [Tuvima ID card](../../src/MediaEngine.Web/Components/Settings/TuvimaIdCard.razor) displays plan deadlines in local time. Its grace-period test expects December 1 for a deadline of midnight UTC, which appears as November 30 in Chicago. The class passed in UTC. Clarify the intended date convention before changing that account screen.

### Implementation checks · December 13

- Checked the Dashboard in Chromium at 1920 × 1080 and 390 × 844 on an isolated Engine. The activity tabs, personal and household pages, and administration pages were exercised under an administrator sign-in.
- Four synthetic sessions produced three confirmed play starts, 4 minutes 40 seconds of viewing, one profile, two concurrent plays at peak and one attempt with no confirmed playback. The Repackaging link opened History with the matching session.
- The retention control opened at 30 days. After confirming Off and restoring 30 days, the isolated database contained zero diagnostic intervals and all four original personal activity entries.
- The Linux archive for ExifTool 13.59 matched its pinned SHA-256. The updated extractor preserved the empty test output and the extracted program matched its pinned hash. This check covered extraction only.

### Verification baseline

Reviewed Tuvima Library at `8ecae7088`. Used the isolated smoke Engine and Dashboard in Development with disposable accounts, no personal folders, Chromium at 1440 × 950 and ten representative settings routes at 390 × 844. Traversed the 15 menu entries, their tabs, conditional paths and selected child flows, including adding a profile, opening its four tabs, switching into that profile, and testing scope and save behavior. The 48 desktop route checks included two unlinked probes, bare Import and View library paths, which are not counted as defects. Import is a dialog and View requires a kind. The smoke helper's sign-in step needed a local test-only adjustment for sign-in name instead of email.

The filtered Web settings/profile/household/Playing now suite passed **1,371** tests. Existing Playing now tests passed **37** cases. Three additional disposable tests exercised F1. The two conversion cases failed and the direct control passed. This is a synthetic Engine test, not a physical streaming benchmark. Automated layout checks and source tests do not certify every button. Production gates, Kids and household-only administration were traced. No real tuner, remote router, cloud restore, mail delivery, private library, hardware performance or native device was tested. No live household statistics were collected.

| Evidence | Where to verify |
|---|---|
| Menu, phones, F6, F7, F9 | [Inventory and production filter](../../src/MediaEngine.Web/Models/ViewDTOs/SettingsNav.cs), [menu builder](../../src/MediaEngine.Web/Services/Navigation/SettingsMenuBuilder.cs), [page and Kids handling](../../src/MediaEngine.Web/Components/Pages/Settings.razor), [overview](../../src/MediaEngine.Web/Components/Settings/Overview/OverviewPage.razor), [Local AI](../../src/MediaEngine.Web/Components/Settings/LocalAiSettingsTab.razor), [production host](../../docker-entrypoint.sh) |
| F1, F8 | [Row construction](../../src/MediaEngine.Application/Playback/PlayingNowReadService.cs), [viewer registry](../../src/MediaEngine.Application/Playback/PlaybackActivityRegistry.cs), [refresh and stop](../../src/MediaEngine.Web/Services/Integration/PlayingNowState.cs), [filters and bulk action](../../src/MediaEngine.Web/Components/Settings/PlayingNow/PlayingNowPage.razor), [existing tests](../../tests/MediaEngine.Application.Tests/Playback/PlayingNowTests.cs) |
| F2, F11 | [Advanced editor host](../../src/MediaEngine.Web/Components/Settings/PlaybackDeliverySettingsTab.razor), [form copies and writes](../../src/MediaEngine.Web/Components/Settings/EncodeSettingsTab.razor), [whole-object save and range](../../src/MediaEngine.Api/Endpoints/TranscodingSettingsEndpoints.cs) |
| F3 | [Dashboard base](../../src/MediaEngine.Web/Services/Integration/EngineApiClient.LiveTv.cs) originally used `/api/v1/livetv`. [Source actions](../../src/MediaEngine.Api/Endpoints/LiveTvEndpoints.cs) and [recording actions](../../src/MediaEngine.Api/Endpoints/LiveTvRecordingEndpoints.cs) register `/livetv`. The four prefixed GETs returned 404. The helper's unprefixed checks returned 403. |
| F4, scope | [Person](../../src/MediaEngine.Web/Components/Settings/ProfileDetailPage.razor), [preferences](../../src/MediaEngine.Web/Components/Settings/ProfilePreferencesPanel.razor), [shared lanes](../../src/MediaEngine.Web/Components/Settings/HomeLanesSettings.razor), [sign-in](../../src/MediaEngine.Web/Components/Settings/SecuritySettingsPage.razor), [history](../../src/MediaEngine.Web/Components/Settings/Activity/ActivityPage.razor) |
| F5, F10 | [Folder health](../../src/MediaEngine.Web/Components/Settings/Libraries/LibraryFolderHealth.cs), [library states](../../src/MediaEngine.Web/Components/Settings/Libraries/LibraryListing.cs), [file choices](../../src/MediaEngine.Web/Components/Settings/Libraries/LibraryFileHandlingTab.razor), [installer](../../src/MediaEngine.Application/Tools/ToolInstallerService.cs) |
| Existing measurements | [Session writer](../../src/MediaEngine.Api/Services/Playback/PlaybackTelemetryLifecycleService.cs) populates unknown mode and connection and tracks Watch live. [Session storage](../../src/MediaEngine.Storage/Playback/PlaybackTelemetryRepository.cs) credits played time. [Personal summaries](../../src/MediaEngine.Contracts/Activity/PersonalActivityContracts.cs) cover a different purpose. [Resources](../../src/MediaEngine.Contracts/Settings/SystemResourcesContracts.cs) are process-focused. [Load estimates](../../src/MediaEngine.Application/Playback/PlaybackActivityService.cs) distribute a sample across jobs. They cannot support a precise per-stream CPU chart. |

### Sequence

The three stages have landed together in the working tree. The table records the original plan. The implementation covers the following scope.

- **Controls and access.** Playback saves use the loaded revision to detect another editor's change. Streaming supports one to eight simultaneous encodes. Live TV reports unavailable settings. The Linux installer accepts verified archives containing zero-byte regular files, including the empty QuickTime test output in ExifTool 13.59.
- **Settings.** My profile, This device, sign-in controls and managed people show where changes apply. Shared Home rows live with library rules. A missing matching source has a separate remedy from an offline folder. Phone navigation, setup links and administrator actions follow the available pages and role.
- **Activity.** Server administrators can open Now, History, Usage, Performance and Library jobs. A viewer and a conversion are counted separately. Usage opens matching History entries. A shorter retention period requires confirmation. Turning collection off clears delivery intervals and leaves personal activity alone.

**Measurement limits.** Only supported Watch and Listen reports can contribute. Collection starts with the upgrade. The interval queue is bounded and the newest 100,000 intervals per report are used, with a warning when the query is truncated. A busy server may lose samples. Charts cover recent Engine process load, encoder work and estimated traffic from completed media responses. Missing connection and delivery observations remain unknown. GPU utilization, player stalls, exact per-session throughput, detailed disk pressure, a historical performance timeline and exports remain follow-up work.

| Wave and packet | Depends on · size | Technical work and completion test |
|---|---|---|
| 1 · WP1 · Restore reliable controls | None · Complex | F2/F3/F11. Share a single versioned playback edit model or send scoped changes with conflict detection. Test simultaneous edits and reload. Align Live TV routes for all operations and enforce current authority with a real Dashboard session. Verify success, empty, denied and unavailable against a running Engine. |
| 1 · WP2 · Count and protect viewers | None · Complex | F1/F8. Extend the registry and stream producers with explicit session → delivery → job associations, including shared jobs, offline requests and device-aware fallback. Use separate viewer and job collections, validate cancellation against current viewers. Add the three baseline cases and paused, stale, abandoned seek, reconnect, shared job and private-title tests. |
| 2 · WP3 · Personal and managed contexts | WP1 · Complex | F4/F6/F9. Change SettingsNav, SettingsMenuBuilder, Settings, Overview, ProfileDetailPage, Activity, Devices and invitation components together. Pass explicit actor, active profile and target, clear pending drafts on changes. Test self, switched member, Kid, delegated household, locked and full administrator, plus stale direct links and denied writes. |
| 2 · WP4 · Activity and diagnostics | WP1, WP2 · Complex | Project authorized session details, observed delivery events, resource and worker samples. Reuse the existing poll while visible and share a bounded sampler. Rehome tabs and links, avoid duplicate polling. Verify 0/1/many viewers, stale states, method changes, slot pressure and a phone drill-down. No sample may appear as a measured zero. |
| 3 · WP5 · History and Usage | WP2, WP3, WP4 · Complex | Add a scoped read service over session facts, admitted activity and new compact intervals. Link by stable IDs, avoid double counting joined rows. Index time/profile, page results, purge and rebuild derived counts. Test two overlapping plays, midnight, seeks, retries, missing client facts, revoked access, deletion and no backfill. Benchmark a large history with playback running. |
| 3 · WP6 · Consistency and release checks | WP3, WP4 · Standard | F5/F7/F10, remaining page edits in section 4, role-aware links, native wording, accessibility, localization and help. Verify production and development menus, links and recovery actions. Update product guides and the support checklist with the completed features. |

No new product library or hosted service is required for the first release. Use existing Settings frames, controls, local storage services and test tools. Gate extended reporting separately. Publish correct live monitoring even if historical delivery facts need longer to validate.

## 7. Local acceptance checks

1. Switch from an adult sign-in to a member and Kid. Confirm account ownership, PIN explanation, direct-link behavior and no cached admin rows. Edit another profile, switch back, then restart and confirm only the intended settings changed.
2. On a TV and tablet play the same episode using direct and converted paths. Check identities, pause, seek, reconnect, end one player and retain the other. Queue a mobile copy. Confirm slot use and cancellation scope.
3. Play a demanding HDR title with and without supported acceleration, change subtitles, simulate a restricted uplink and compare the reported path with player and encoder diagnostics. A missing measurement must remain unknown.
4. Compare a known week of plays with the report and export. Remove allowed history, change access and restart. Verify totals, privacy and the retention boundary. Measure playback startup and CPU with monitoring both on and off.
5. Try a real tuner, non-writable recording folder, offline drive, disconnected source, failed tool download and disposable restore. Verify each recovery action and that success is reported only after a check.
6. Check 320/390 px phones, tablet, desktop, 200% zoom, long localized names and keyboard-only navigation. Test outside access from a genuinely separate network without changing a live router during review.

## 8. Release scope

- **History.** Keep 30 days of local delivery details with an Off option. Live-only costs less and gives up retrospective diagnosis. Longer retention should be a deliberate choice.
- **Adults' preferences.** Preserve today's permitted management and distinguish the target clearly. Limiting managers to Kids preferences would improve autonomy but remove existing support workflows.
- **Actions.** Keep conversion cancellation as the first release boundary. Ending a direct stream or messaging a viewer requires separate player support, authorization and audit design.
- **Production plugins.** Keep the current release gate until approved management is ready. Decide separately which management functions can be exposed. Do not promote raw file editing by accident.

## Plain English Summary

People should be able to tell whose settings they are changing and where those changes take effect. Administrators should be able to find a session, explain why it needs server work and check what happened later. The first three fixes address the viewer count, overwritten playback choice and failed Live TV loads. My profile and Household now show whose settings are open. Server Activity brings live sessions, recent usage and performance together. Local diagnostic history defaults to 30 days and can be turned off. Real-device checks are still needed before release.
