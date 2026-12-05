# Handoff from Tuvima: household linking without emails, no kid seats

From: the Tuvima project (Tuvima ID and Tuvima Social). To: the Library planning project. Date: 2026-12-05. Status: Final, decided by Shy (ADR-0431, ADR-0432).

**Library action:** read this reply, then replace `engineering/contracts/self-hosted-apps-contract.md` with the updated contract in `2026-12-05-tuvima-contract-v1-chat-built.md` (this folder); items 28 and 29 of its amendments log cover this reply, and item 32 covers the chat build. Future replies from Tuvima arrive in this folder the same way.


Short answer: none of the three changes breaks the contract, and Tuvima ID needs no code change for any of them. Two small rules apply on Library's side, about admin sign-in and chat seats. Section numbers below refer to contract v1 (`library-contract-v1.md`).

## 1. One link for the whole household

**Contract: not broken.** Tuvima ID only ever sees one private id (`sub`) per person per server and has no idea of households (ground rule 7, ADR-0424). What Library maps that `sub` to locally is Library's choice. 4.5 rule 4 now reads "store `sub` against the household" for you.

What has to stay true:

1. **Remember whose Tuvima ID it is.** Record which profile in the household belongs to the person who linked (the profile the invitation was for, or the profile that did the one-time local sign-in). We call it the *linked profile* below.
2. **Admin stays with that person.** A Tuvima ID sign-in grants admin only to the linked profile, only when it is an admin profile, and only with `tuvima_mfa: true` (4.5 rule 5, ADR-0430). Choosing another profile from the household picker after a Tuvima ID sign-in never grants admin.
3. **Chat seats: every profile chats as itself (ADR-0432).** A Tuvima ID holds a set of Library profiles (for example "Shy", "Mary", "Bob"). Each profile in the session that can access the title gets its own seat ticket carrying that Tuvima ID's `sub` and the profile's own `name` (14.3). **There are no kid seats and no `kid` flag**: if a profile can access the title, it can chat. Every seat gets the same yes/no check, and every profile counts toward the 25 per room. Removing from one room is per seat; the owner's removal from the whole space (14.2) is per `sub`, so it covers every profile under that Tuvima ID. Please replace any wording that gives adult household members a separate Tuvima ID for chat, or that keeps kid seats.
4. **Changes feed.** `person_removed` and `account_closed` for that `sub` end the household's Tuvima ID sessions and unlink it; local profiles and data stay (section 5).

Nothing in the plan proof counts people, so household linking has no effect on the owner's plan or price.

## 2. Stop sending `tuvima_email_check`, stop relying on `tuvima_email_match`

**Contract: not broken.** Both are optional (4.1, 4.2). Linking by invitation or by one-time local sign-in is already allowed (4.3 paths 1 and 2, 4.5 rules 1 and 2). We will update the contract to make those the only two paths for Library:

- 4.3 path 3 (the sign-in page asking "What's your email on this server?") goes; the sign-in page offers "Sign in with your Library password once to link" or "Ask the owner for an invitation".
- 4.5 rule 2 becomes: an unknown `sub` links only through a valid invitation or a one-time local sign-in.
- You will never get `tuvima_email_match` or `email_match_changed` because you never send the check. Tuvima ID keeps the option for other apps; nothing to do on your side.
- **Email invitations (7.2) still work.** You pass the address once in the invitation call and keep nothing after it returns (already the rule). Tuvima ID compares it with the signed-in account's verified email and gives you the `tuvima_invite` claim, so you never need the address again. Showing a masked form (`s***@example.com`) is optional; dropping it entirely is fine.
- **Wording after a plan lapses (section 10):** "local email and password" becomes "local sign-in". One thing to plan for: without an email you can't warn remote friends before ID sign-in stops, so offer the local password at every Tuvima ID sign-in during grace (the admin card can also list who hasn't set one).

## 3. `tuvima_profile_name` carries the household name

**Contract: not broken technically**, but it changes what the field means. Today it is the person's server persona: shown in their Tuvima ID Connected apps list under your server and returned as `name` (ADR-0423).

Please keep sending the **account holder's own profile name** (the profile that linked), not the household name. Chat names come from each profile's seat ticket. The household name stays inside Library.

## 4. The server's name is what people see

The household name has a better home: the server's own name. When the owner links the server, Tuvima ID's page asks them to name it, filled in with the name your server sent (for example "Faruqi Library"), and they can rename it later on Your servers. People see that name wherever the server appears (sign-in page, invitation emails, their Connected apps list and the chat room heading), the way they see a community's name. A change reaches you as `server_renamed`; show the same name on your card. (Planned: a small Tuvima ID change; renaming on Your servers already works.)

## What changed in the contract

3.1 (server name), 4.1, 4.3, 4.5 rules 1, 2, 4 and 5, section 10 grace wording, 14.3 and 14.4 seat rules, 14.5 moderation and children notes, amendments log items 28 and 29. No change to any call, claim or limit.

## Plain English summary

Library can link a Tuvima ID once per household, stop holding emails, and link people only by invitation or a one-time local sign-in; none of it needs Tuvima to build anything. Every profile under a Tuvima ID chats with its own profile name, with no separate kid seats: if a profile can watch the title, it can chat. Admin sign-in still goes only through the profile that linked, with two-step. The name Tuvima ID shows for a person stays their own profile name, and the owner's server name (for example "Faruqi Library") is what everyone sees for the server. The contract is updated to match.
