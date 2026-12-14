# Handoff: Tuvima Cloud backup (Library asks the Tuvima ID team)

> **Status:** Draft handoff, 2026-12-02. Self-contained. Product owner: Shy.

Library wants to offer Trove owners a cloud backup. Library seals the backup on the owner's computer with a passphrase before upload, so Tuvima ID stores only unreadable bytes. On a new computer the owner signs in with Tuvima ID, picks a backup, and Library opens it with the passphrase. Backups hold Library settings and personal state, a few megabytes each.

## What Library needs from Tuvima ID
1. **Storage per account, not per server.** A fresh install has no linked server, so backups belong to the person's Tuvima ID account.
2. **Sign-in for a fresh install.** The Library app signs in as its own app client (like contract 9.2) with a scope such as `backup`. It must work before any server is linked.
3. **A few calls:** upload a sealed backup (with a client-made label and date), list backups (date and size only), download one, delete one. Library keeps the last 5; Tuvima ID enforces it and replaces the oldest.
4. **Plan feature:** `cloud_backup` in the plan proof, switched on in Library's plan for linked servers or the owner's Trove (your choice), checked at upload and download.
5. **Limits:** proposed 10 MB per backup and 50 MB per account.
6. **Lapse:** keep backups 90 days after the plan pauses past grace, then delete; refuse downloads meanwhile with a plain error; tell the owner before grace ends.
7. **Privacy:** Tuvima ID never sees contents; log only that an upload or download happened; no metadata beyond date, size and label.
8. **Rate limits:** a restore may try the same backup repeatedly with different passphrases on the owner's computer; that is offline and needs no limit from you.

## Questions for Tuvima
- Can the backup sign-in finish before any server is linked, and does it count against the 3-server limit? (It should not.)
- What storage cost per account do you expect, and are the limits above acceptable?
- Which Trove levels include `cloud_backup`?
- Retention after a lapse: is 90 days acceptable?

## Plain English summary
Library asks Tuvima ID to keep up to five small sealed backups per account for Trove owners, usable on a brand-new install after signing in. Tuvima cannot read them. We need a storage service, a sign-in that works before a server is linked, and a `cloud_backup` plan feature.
