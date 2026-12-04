# Spec: Sign in without email (Tuvima ID covers a household)

> **Status:** In progress · **Version:** 1 · **Last updated:** 2026-12-04 · **Related docs:** [Users, profiles and households](users-profiles-households.md) (v6, revised by this spec) · [Sign in with Tuvima ID](tuvima-id-sign-in.md) (v3, revised by this spec) · [Away connection, port first](away-connection-port-first.md) · [Remote access](remote-access.md) · [Security model](../../docs/architecture/security.md)

Locked by Shy 2026-12-04 ("lock it and build it"). Proposed 2026-12-03; answers to questions 1A, 2 (not needed), 3A, 4A, 5 yes, 6 yes. Does not rewrite the Locked specs; where they differ, this spec wins once Locked.

## 1. Goal
Library no longer uses email as anyone's identity. At home, people use the profile picker (PIN optional). Away, they use a Tuvima ID, which covers a whole household like a streaming account, or, on a port the owner opened, a per-profile password or passkey. Everything works without Tuvima ID except Watch Together.

## Product walkthrough
1. **Setup.** The first administrator enters a name and a password or passkey (or starts without one while there is one household). No email is asked, ever.
2. **At home.** The profile picker as today; PINs and no-password profiles unchanged.
3. **Away with Tuvima ID.** The Tuvima address offers only "Sign in with Tuvima ID". After sign-in the household's profile choice appears; Kids and PIN rules apply as at home, and administrator profiles always ask for their PIN or password when outside.
4. **Away on the owner's own port, reverse proxy or Tailscale, no Tuvima ID.** Each profile has a sign-in name (not an email) and a password or passkey. The sign-in limiter is on. Setup guidance recommends HTTPS and strong passwords.
5. **Forgot a password.** Use a recovery code, or an administrator resets it in the Dashboard. If every administrator is locked out, the owner runs the reset command on the server (docs say so).
6. **Invite someone.** A link, code or QR only. Optional Tuvima ID email-invitation delivery (A15) stays, since Tuvima sends it, not Library.
7. **Link Tuvima ID.** One link per household; whoever links picks which profile they are. Others in the home use the same ID's profile choice.

Stays the same: profiles hold roles and access; PINs; passkeys; recovery codes; household rules; home use works offline.

### Acceptance criteria
- AC1. No screen, route, setting or doc asks for or shows an email as a sign-in.
- AC2. Setup completes with name and password/passkey only.
- AC3. A Tuvima ID signed in away lands on the household's profile choice, never another household's.
- AC4. An outside visitor without Tuvima ID can sign in only with a profile's password or passkey; five wrong tries from one address are slowed down; no-password profiles are never offered.
- AC5. The mail server is no longer part of sign-in. Reset links are gone.
- AC6. An administrator can force a password reset from the server, documented.
- AC7. Works at phone width.

## 2. Scope
**In:** remove email from accounts, setup, invitations, reset and the Tuvima ID email-match; sign-in name; household-level Tuvima ID link; limiter back on; outside sign-in rule; docs.
**Out:** Tuvima ID itself, relay of any traffic, upgrade or migration (pre-beta; a reset is fine), notification email (mail server stays for notifications only if wanted; separate).

## 3. Decisions made
- **D1.** A sign-in is a name plus password or passkey. The email field and normalised email are removed (Shy, no upgrade path needed).
- **D2.** Reset without email: recovery codes, administrator reset, server-side command. Reset-by-email is removed (Q3A).
- **D3.** Tuvima ID links to a household, not a profile (Q4A). Linking is by a one-time local sign-in or invitation; the email-match route is removed (Q5), so Library never sends an email to Tuvima ID.
- **D4.** Own-port access uses per-profile password or passkey (Q1A). The limiter (`SignInAttemptLimiter`) must be on for outside traffic before this ships.
- **D5.** Administrator rules unchanged: admin powers from a Tuvima ID sign-in only with two-step (A2), and admin profiles ask for their PIN or password when outside.

## 4. UI behaviour
- Empty/first run: name and password/passkey. Error: "That name or password isn't right" (no hint which). Locked after repeated tries: "Too many tries. Wait a few minutes."
- Tuvima ID offline: button explains; home sign-in unaffected.
- Phone: same flow; picker as full screen.
- Settings > Security: Users and sign-in lists name, profile and household; Invite; Reset password; Delete. No email column.

## 5. Data and model changes
Remove `Email`/`NormalizedEmail` from accounts, add `SignInName` (unique). Household-level external link replaces per-account external email match. Wire types in Contracts change, with fixtures and snapshots. Storage epoch bump; existing test stores reset.

## 6. Work packets
- **NE1 Sign-in name instead of email (Complex):** account model, setup, invitations, Contracts, tests. Depends: none.
- **NE2 Remove reset-by-email and email sending from sign-in (Standard):** reset endpoints, mail sender use, recovery codes kept, server reset command documented. Depends: NE1.
- **NE3 Household-level Tuvima ID link (Complex, reviewer sign-off):** link, sign-in lands on household choice, admin PIN rule outside, drop email-match. Depends: NE1; Tuvima answer (Q5).
- **NE4 Outside sign-in and limiter (Standard, Shy security review):** enable per-visitor limiter, outside traffic requires password/passkey. Depends: none; must land before away docs.
- **NE5 Docs (Standard):** sign-in, households, remote access guide, security page, reset instructions. Depends: NE1 to NE4.
Done-when checks follow the acceptance criteria.

## 7. Local checks
- L1. Fresh setup with no email; sign in at home, and from a phone on mobile data via a test port with password/passkey.
- L2. Five wrong passwords from one address are slowed.
- L3. Reset a password with a recovery code, from the Dashboard, and with the server command.
- L4. Tuvima ID (when live): one ID, two profiles, Kids limits hold.

## 8. Risks and open questions
- Tuvima must confirm household-level linking and dropping email-match (message drafted).
- Several documents still describe email accounts; docs pass is part of NE5.
- Shared household ID gives free switching between profiles; PINs are the only barrier (as at home).

**Plain English summary:** Library stops using email. At home nothing changes. Away, one Tuvima ID covers the family and shows "who's watching?"; if you open your own port, each person has a password or passkey. Lost passwords are fixed with recovery codes or an admin reset, and the sign-in limiter must be switched on first.
