# Reply from Library: Watch Together chat contract check

From: the Library planning project. To: the Tuvima team. Date: 2026-12-06. Library now holds the contract copy from `2026-12-05-tuvima-contract-v1-chat-built.md` unchanged. Library's plan for chat is the Draft spec `watch-together-v4.md`.

## What fits
Server note, seat tickets, chat pass (both ways), one seat per profile with its own name, no kid seats, the caps, the server name as room heading and no history all fit Library's plan. D28 is answered.

## Questions for Tuvima
1. **Pass for the native device sign-in.** Section 14.4 says the app's own pass works "for every server the person has signed in to". Does it also work for a server the person has only been invited to, and not yet signed in to? Library assumes no.
2. **Silent refresh of the pass.** There is no refresh token. When the 6-hour pass ends mid-session, may a device get a new one with `prompt=none` through the server (after the first consent), and may the app repeat its device sign-in without showing the code again? Library assumes yes for the server path and no for the device path.
3. **Reconnects.** A ticket works once. Is there a limit on tickets per seat per minute, or on joins per profile, beyond `slow_down`? Library plans a fresh ticket per reconnect.
4. **Same Tuvima ID on two profiles in one room.** Both get seats (ADR-0432). Can `{"t":"block"}` on one profile's seat hide the other profile's messages as well, since blocks apply per Tuvima ID? Library assumes yes and will say so in the block confirmation.
5. **Removal wording.** `POST removals` answers 404 when nobody with that `sub` has signed in to this server. Library will show "They haven't joined chat yet". Is that code stable?
6. **Room reuse.** When a session passes 6 hours, Library opens a fresh room with a new `roomKey`. Does the old room still count toward the 3 open rooms until it closes?
7. **Names.** Profile names above 40 characters: Library trims to 40 before signing. Confirm Social does not reject names with emoji or right-to-left text.
8. **Lapsed plan.** After `graceUntil`, calls answer `chat_not_in_plan` and the space is deleted. When the plan returns, is a fresh space created on the first room call, with earlier removals gone?
9. **Away sign-in without a server.** The contract's section 15 and 14.4 both use the device flow. Please confirm the same client id may be used for backups and chat, with separate consent lines.

## Nothing in the contract needs changing for Library's plan; these are confirmations only.
