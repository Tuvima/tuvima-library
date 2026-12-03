# 0016 — The Tuvima Cloud backup keeps a key made from the passphrase, never the passphrase

**Date:** 2026-12-03 (spec: [Tuvima Cloud backup](../../specs/tuvima-cloud-backup.md), D2 to D4; packet CB-WP2) · **Status:** Accepted, needs the independent security review the spec asks for · **Related:** [encrypted plugin and integration keys](../../specs/encrypted-plugin-keys.md)

## What
The automatic weekly Tuvima Cloud backup has to be sealed when nobody is there to type the passphrase. So when the owner sets the passphrase, the Library makes the key from it once (PBKDF2, a fresh random salt, the one slow step) and keeps only that key. The passphrase itself is used for that one step and is never stored, logged, written to config or the data store, or sent back to the Dashboard.

- **Where the key lives:** one entry (`data_key`) in the encrypted keys store under its own owner, `tuvima-cloud-backup`, locked with the install's root key like every provider key. It is not in the data store and not in `config/` as text, it survives a data store wipe, and it does not move to another computer.
- **Sealing with it:** the envelope is the same format as sealing with the passphrase (the key's salt is the one written in the header, and each backup gets a fresh nonce), so the owner opens any copy with the passphrase alone, on any computer.
- **Kept out of local backups:** the "Include keys" bundle (locked by a 4-digit PIN) leaves this owner out. A key as strong as the passphrase must not travel in something only a PIN protects.
- **After a move or restore:** the key cannot be opened on a computer with a different install key, so the card says "Type your passphrase again" and the owner sets it again. Backups already in Tuvima Cloud stay sealed under the passphrase they were made with.
- **Changing the passphrase** makes a new key. Earlier copies still open with the old passphrase; new ones with the new.

## Why
- **Privacy:** Tuvima still cannot read a backup, and a leaked Library data store or config folder holds neither the passphrase nor the key.
- **Reliability:** the weekly run needs no one at the keyboard.
- **Maintenance:** one existing place for sensitive values (the keys store), no new storage.

## Trade-offs accepted
Anyone who can read the Library's own keys store on the owner's computer (the root key plus the key file) can seal and open this chain of backups. That is the same exposure every provider key already has. The passphrase is the only thing that opens a copy somewhere else.

## Revisit if
The spec adds a way to unlock only while the owner is signed in (no unattended weekly backup), or Tuvima ID offers a key escrow the owner controls.
