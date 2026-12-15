# From Tuvima: Watch Together chat is self-policed (2026-12-09)

**Library action:** remove the Report action from Watch Together chat, then replace `engineering/contracts/self-hosted-apps-contract.md` with [2026-12-09-tuvima-contract-v1-self-policed-chat.md](2026-12-09-tuvima-contract-v1-self-policed-chat.md). That file is the full current contract, and item 33 of its amendments log lists what changed. It replaces the 2026-12-05 contract copies in this folder.

Shy decided on 2026-12-09 (Tuvima ADR-0438) that Tuvima staff never review Watch Together chat. The server owner is the only moderator.

What changes for Library:

1. **No Report button in Watch Together chat.** The live connection no longer accepts a `report` frame. Sending one gets `error { code: "bad_frame" }`. The `report_limit` error is gone, and `ok` is sent only for block, unblock, mute and unmute (section 14.5).
2. **The owner moderates alone.**
   - The server calls stay as they are: take a profile out of a room, remove a Tuvima ID from the whole space (every profile under it), and undo.
   - There are no staff removals any more, so undo always works for the server (section 14.2).
   - People can still mute and block, and tell the owner if someone misbehaves. The owner can also uninvite people in Library.
3. **Nothing outlives a room.** No reported copies are kept anywhere. Library's first-use card should say that chat is not end-to-end encrypted and is deleted when the session ends, with no Tuvima staff review (section 0a, point 3).
4. **Lawyer check.** Tuvima's pre-beta lawyer check now also covers chat without staff review, next to the existing children's chat question (section 14.6). Keep this wording easy to change.

Nothing else in the contract changed.

## Plain English summary

Watch Together chat no longer has a Report button and Tuvima staff never look at it. The server's owner handles problems by removing or uninviting people, and nothing is kept once a session ends. Library should drop its Report button and swap in the attached contract.
