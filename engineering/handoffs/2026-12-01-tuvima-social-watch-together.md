# Handoff: Tuvima Social support for Library's Watch Together chat

> **Status:** Draft handoff, written 2026-12-01 for the Tuvima Social planning thread. Self-contained: it does not rely on any file outside this document. Product owner: Shy.

## Why this exists
Library (the local-first home media app) is adding Watch Together: people on one Library server watch the same title in step, at home or away. Chat and reactions inside Library are a **Tuvima subscription feature powered only by Tuvima Social**. Library has no chat system of its own and offers no way for any other product to send chat in. Tuvima Social needs to supply a small, temporary community for each active Library server.

## What Library does (so Social knows the other side)
- Watch Together sessions are kept by the Library server (the "Engine"); video streams from that server. Social carries only chat text and reactions.
- Library shows a short fading chat column, a typing box and four quick reactions in its player (desktop, phone, TV read-only), supplied through Social.
- The server owner holds the Tuvima subscription; it covers everyone using that server. Each person still signs in with a **Tuvima ID**.
- Chat is off until someone turns it on; first use shows a card saying chat passes through Tuvima's service.
- Library does not store messages. Kid profiles have chat off unless a parent turns it on.

## Update from Shy, 2026-12-01 (supersedes the "temporary community" wording below where they differ)
- **"Active" is for Tuvima Social to define.** In practice the Social features are available whenever a server is online with the owner's subscription.
- **It does not list itself as a community.** Nothing is browsable or discoverable. It is a private service for that server's people.
- **It does more than chat.** Social also provides: **seamless sign-in for people away from home, without any outside VPN**, and **advanced Watch Together features** beyond the basic sync and chat. So Social acts as the meeting point that lets a friend's app reach the server and sign in with a Tuvima ID.
- This raises design choices the Social team and Shy must settle (see "Open questions"): how connection through Social is made, what passes through Tuvima's servers, and how this fits Library's privacy rules.

## What Social needs to provide
0. **Seamless away sign-in and direct connection (no media relay).** A person with a Tuvima ID, vouched for by the server, can open their Library app anywhere and reach that server without setting up a VPN, router doors or a tunnel. Library's current Remote access options (Tailscale, a tunnel, own proxy, router door) stay for people who prefer them.
1. **Temporary server community.** Created when a Library server becomes active with a valid owner subscription; destroyed, with all content, when the server stops being active. Proposal for "active": the server has checked in within the last 10 minutes. No history survives destruction.
2. **Membership by server vouching.** A person joins only if (a) they sign in with a Tuvima ID and (b) the Library server vouches for them with a short-lived signed token naming their profile on that server. Social never lists or searches these communities publicly.
3. **Rooms per session.** Inside the community, one room per Watch Together session, created and closed by the server. Messages and reactions visible only to people in that session.
4. **Interface for Library:** create/refresh community with owner subscription proof; mint join tokens; open and close session rooms; send and receive messages and reactions in real time (all through Library's own player UI); "who is here" presence.
5. **Subscription check:** a way to verify the owner's active subscription and to stop the community promptly when it lapses, with a plain message back to the server.
6. **Safety (required before kid profiles can use chat):** block, mute and report; server owner can remove a person from the community; message length and rate limits; plain-text only, links never auto-open; abuse handling and a statement of what Social retains and for how long.
7. **Privacy:** collect the minimum (Tuvima ID, display name, message text, server identifier); no viewing history, no titles unless the server owner allows it; retention stated in plain words and shown on Library's first-use card.
8. **Reliability:** if Social is unreachable, Library shows "Chat is unavailable" and playback and sync carry on; Library never waits on Social.

## What Social must tell Library (Shy, 2026-12-01)
Library has to know which of its people are Tuvima ID users and which premium features the server may use. Social should provide, to the server that owns the subscription:
1. **Entitlements.** A signed, short-lived statement of what this server's owner subscription includes (for example chat and reactions, away sign-in, advanced Watch Together) and when it expires, so Library switches features on and off without guessing and keeps working if Social is unreachable (it keeps the last statement until it expires).
2. **Who is a Tuvima ID user.** For each person on the server, whether their profile is linked to a Tuvima ID, the ID's display name, and whether the link is verified. Library links a profile to a Tuvima ID only when the person signs in and agrees.
3. **Households.** How Tuvima ID groups people (a household under one owner, with members and kid profiles) so Library can map it to its own Household and profiles. Social states the shape (who owns, who may invite, kid flag); Library does not invent it.
4. **Changes as they happen.** A person joins, leaves, is removed or loses the subscription: Social tells the server promptly, and Library removes outside access for that person at once.
5. **Minimum data only:** Tuvima ID, display name, household role, kid flag, entitlements. No viewing history, no titles.
6. **A Library-side contract:** Library will expose small, documented actions for linking a profile to a Tuvima ID, reading entitlements and reacting to changes; the Tuvima ID sign-in spec in Library (Locked, not built) is the starting point and Social should say where it differs.

## Accounts and sign-in model (Shy, 2026-12-01)
- A server owner with a subscription and a Tuvima ID **converts** the server to Tuvima ID enabled. The owner's sign-in then uses the Tuvima ID email and password or passkey.
- **Local accounts stay.** The sign-in screen offers "Sign in with Tuvima ID" or the local sign-in.
- **Linking by email.** If a local profile's email matches the Tuvima ID email, they become one linked account. Other people link from their profile, or simply by signing in with Tuvima ID, which links to the profile with the same email stored on the server.
- **What Social must give Library for this:** a verified-email flag with each sign-in, a way to unlink and to tell the server when a Tuvima ID account changes its email or is closed, and sign-in that works as a standard sign-in the server can verify offline from signed tokens (so a Social outage doesn't lock the owner out of their own server; local sign-in remains the fallback).
- **Safety rule (agreed by Shy, 2026-12-01):** only link automatically when Tuvima ID has verified the email; unverified local emails need a one-time confirmation from the local sign-in; both the person and the server owner are told and either can unlink.

## Open questions for the Social team and Shy
- **Connection method: DECIDED (Shy, 2026-12-01, A).** Direct connection is the only requirement. Social introduces the two sides (signaling and NAT traversal) and never carries video, audio or any media, so Tuvima bears no streaming cost. There is no media relay, not even as a last resort. When no direct path can be made (for example a server behind a shared-address provider), Library says so plainly and points to its other Remote access routes (Tailscale, a tunnel, own proxy, router door). Social may still carry small messages (chat text, reactions, entitlements, join tokens). The Social team should say what introduction technique it will use and how often it expects a direct path to succeed.
- **Privacy line.** Whatever route is used, video and audio must be end-to-end encrypted so Tuvima's servers cannot read them, and Library must say in plain words what Tuvima's service sees (who connected, when, the server identifier) before the person turns it on.
- **How this fits the standing rules.** Library's rule is that outside access is opt-in and needs a password or passkey. Proposal: signing in with a Tuvima ID (passkey or password held by Tuvima ID) satisfies "password or passkey", the server owner still has to opt in, and no-password profiles stay home only.
- Where Tuvima ID lives and how Library obtains and refreshes tokens (Library's Tuvima ID sign-in spec is Locked but unbuilt).
- Cost and capacity: many small short-lived communities; does Social meter them against the subscription?
- Do people with a Tuvima ID but no profile on a server ever get to join? (Proposed: no.)
- Can a person keep one chat identity across servers? (Proposed: yes, one Tuvima ID name.)
- Moderation ownership: who handles reports, the server owner or Tuvima?

## Not asked of Social
Video, voice, any third-party bridge, or exposing the community to other products.

## Timeline note
Library ships the non-chat parts (announcements to Discord and webhooks) first. Chat in Library waits until Social can meet items 1 to 6 above.
