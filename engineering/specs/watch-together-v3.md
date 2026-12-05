# Spec: Watch Together, Version 3 (chat through Tuvima ID and Tuvima Social, as agreed with the Tuvima team)

> **Status:** Locked (Shy, 2026-12-02: admin via ID A, kids chat if they can watch, watch_plus name only, away connection test first, order A) · **Version:** 3 (amends Version 2; v1 and v2 bodies stay as locked) · **Related docs:** watch-together-v2.md · tuvima-id-sign-in.md (Version 3 planned) · the Tuvima team's reply v1.2 · 2026-12-01 hand-off

> **Pointer (2026-12-05):** Tuvima's final reply (ADR-0432) removes kid seats and the `kid` flag: every profile that can access the title gets its own chat seat with its own name and the household's shared Tuvima ID, as the contract's 14.3 now reads (see [Sign in without email](archive/sign-in-without-email.md) section 9). Where D18 says a kid uses a kid seat ticket with no Tuvima ID, read it as that profile's seat under the household's ID; the parent's switch rule is unchanged. This spec's body is unchanged.

## Decisions (change v2 as follows)
- **D12 (amended).** Chat and reactions stay powered only by Tuvima Social. Library's server never carries chat text: it signs a short seat ticket for each person and the app talks to Social directly.
- **D15 (replaced).** The first-use card says: chat goes through Tuvima; it is not end-to-end encrypted; Tuvima can read it while it is kept; it is kept only while the session lasts and deleted within 10 minutes of the session ending; reports go to Tuvima staff with a few earlier messages; film and library details are never sent. Wording lives in one text file. Library never stores chat.
- **D16 (amended).** The owner's plan covers everyone. A person who chats needs a Tuvima ID, signed in once on each device from the first-use card, except kid profiles (D18). Without a plan, or without an ID, sessions work as in v1.
- **D16a (replaced).** Tuvima ID handles linking, sign-in, the plan proof, changes and later the away connection. Social handles chat only. Chat is available while the server is linked and the plan is active or in grace; features come from the signed plan proof, names `watch_chat` and `watch_plus`. Library never waits on either service.
- **D18 (amended, Shy 2026-12-02).** A kid who can watch the title can chat once the parent's switch is on, using a kid seat ticket and no Tuvima ID. No extra household rule. The parent switch's wording sits in one text file because Tuvima's lawyer will review children's privacy before beta. Block, mute and report show in the chat for everyone.
- **D21 (replaced).** Tuvima ID tells the server who is linked and what changed (changes feed) and what the plan allows (plan proof). Library keeps its own households; Tuvima sends nothing about families. Library keeps the last plan proof until it expires.
- **D22 (kept) plus** three ways to link: from the profile, from an invitation, or from the sign-in page ("What's your email on this server?").
- **D23 (new).** A room opens when someone in the session turns chat on, closes when the session ends, a seat is removed when a profile leaves, and the time limit is the film length plus a margin.
- **D24 (new).** Tuvima's caps (3 rooms, 25 people, 500 characters) appear as quiet notes. Playback is never affected.
- **D25 (new).** TV shows chat read-only only if the TV app is already signed in to Tuvima ID through pairing; otherwise reactions and "Chat on your phone". Roku has no chat for now.
- **D28 (new, Tuvima answer 4).** In a browser, chat works when the person signed in to the server with Tuvima ID: the server receives a short-lived chat pass and hands it to the browser. A browser signed in locally is offered "Sign in with Tuvima ID to chat". Only the native apps sign in to Tuvima ID themselves. The exact pass shape arrives from Tuvima before the chat build starts. This replaces "signed in on each device" in D16 for browsers.
- **D29 (new).** Every seat counts toward 25 per room, kids included. Roku and apps that cannot run WebRTC show "This server can only be reached from the Tuvima Library app on phones, computers and TVs that support it" when a server is introduction-only.
- **D26 (new).** `watch_plus` is registered as a name only. No feature sits behind it yet.
- **D27 (new).** The away connection (friend reaches the server through Tuvima with no setup) is a separate spec after a feasibility test. Its own switch, never turned on by linking.

## Version 3 amendments of 2026-12-03 (Shy, from the review of Tuvima's contract v1)
- **D23 (amended).** Library never tells Tuvima Social how long the film is. Every room opens with one fixed time limit (6 hours, the contract's default) and Library closes the room itself when the session ends. A session still going at 6 hours opens a fresh room.
- **D29 (amended).** The "introduction-only server" message is dropped: with the away connection by open port (WebRTC parked), that state does not exist for Library.

## Work packets (replace v2 WP9 to WP11)
WT-WP9 chat UI incl. block, mute, report, reactions laugh/wow/heart/sad, cap notes (Complex). WT-WP10a server side: Social token, room lifecycle, seat tickets, removals (Complex). WT-WP10b each device's Tuvima ID sign-in and Social connection: Dashboard, Android, Apple, TV web (Complex per platform). WT-WP11 kid ticket and parent wording (Standard). WT-WP12 first-use card, lapse card, docs (Standard). All wait for Tuvima Social being testable; sign-in packets ID-WP1 to WP6 go first.

## Local checks added
L11 session ends, room gone, new session starts empty. L12 plan paused: chat controls disappear, playback unaffected. L13 fourth session gets the quiet "chat is full" note. L14 kid with the switch on chats without a Tuvima ID. L15 third-party tool still cannot post into a session.

## Plain English summary
Chat works as before for people, but Tuvima now splits the work: Tuvima ID checks who you are and what the owner pays for, Social only carries temporary chat. Kids who can watch can chat when a parent allows it. Chat is not private from Tuvima and disappears when the session ends, and the card says so.
