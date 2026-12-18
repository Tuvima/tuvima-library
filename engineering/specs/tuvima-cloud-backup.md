# Spec: Tuvima Cloud backup (a Tuvima+ feature)

> **Status:** Locked (Shy, 2026-12-02) · **Version:** 1 · **Last updated:** 2026-12-02 · **Related docs:** backup-and-restore.md (D2, D12, D15, D16) · tuvima-id-sign-in.md (Version 3, A13) · contracts/self-hosted-apps-contract.md · first-run-setup-rework.md

Original direction from Shy on 2026-12-02, using current terminology. Tuvima+ can offer a cloud backup so a new Library can restore settings by signing in with Tuvima ID and typing a passphrase; Tuvima has no access. Setup's Restore offers "From a local backup" or "From Tuvima Cloud". Answers 1A, 2A, 3A, 4A, 5A. Mock-up: [Tuvima Cloud backup](../design/mockups/tuvima-cloud-backup.html). Supersedes backup-and-restore.md's "cloud backup out of scope" for this destination only.

## 1. Goal
An eligible Tuvima+ member keeps a sealed copy of their Library's settings and personal state with Tuvima, and restores it on a new computer with only their Tuvima ID and a passphrase.

## 2. Scope
**In:** a new backup destination "Tuvima Cloud"; sealing on the owner's computer; automatic weekly and "Back up now"; keep the last 5; restore at setup and from Settings; the server key (sealed) with rotation after restore; plan feature `cloud_backup`; the Tuvima ID storage service (Tuvima's side, specified in a handoff).
**Out:** backing up the catalogue or media (same contents as today's backups, backup D2); recovery of a lost passphrase; sharing a backup between people; any Tuvima ability to read a backup.

## 3. Decisions made (Shy, 2026-12-02)
- **D1. Opt-in on both Tuvima+ plans.** Feature name `cloud_backup` in the plan proof. Off until the owner turns it on and sets a passphrase.
- **D2. Sealed on the owner's computer.** Library seals the backup with a key made from the passphrase before it leaves; Tuvima stores unreadable data and cannot open it. Reason: Privacy.
- **D3. No passphrase recovery (2A).** Lost passphrase means the cloud copy cannot be read. The setting says so in one plain line and asks the person to confirm. No printed code.
- **D4. One named exception to backup D15.** D15 (no passphrase anywhere) stays for local backups and every other destination; this destination alone is sealed because it is stored by someone else.
- **D5. Same contents as today (backup D2)** plus, new here, the server's private key (3A), sealed with everything else. After a restore Library rotates the key at once so the old machine's key stops working. A local backup still includes the key only behind "Include keys" and the PIN (sign-in A13).
- **D6. Keep the last 5 (4A).** Automatic weekly, plus a "Back up now" button; the oldest is replaced. A size cap per backup (proposed 10 MB) and per account (proposed 50 MB), enforced by Tuvima ID.
- **D7. Setup (Shy).** The setup screen offers one "Restore". Choosing it shows two options: "From a local backup" and "From Tuvima Cloud". Tuvima Cloud is always shown. For a person without a Tuvima+ plan or without a backup, choosing it explains plainly and offers a way back (5A).
- **D8. Restore with Tuvima Cloud.** Sign in with Tuvima ID (owner of the account), pick one of the backups (date and size only), type the passphrase, restore as any backup does. A wrong passphrase changes nothing and can be retried; tries are slowed.
- **D9. Works with no linked server.** A fresh install has no server link, so the storage is per Tuvima ID account, not per server, and sign-in uses the person's own Tuvima ID (Library's app client, like the friend-side sign-in in the contract section 9.2).
- **D10. Lapse.** If the plan pauses past grace, Tuvima keeps backups for 90 days (proposed), then deletes them; restores are refused meanwhile with a plain message. Library tells the owner before grace ends.

## 4. UI behaviour
| Where | What the person sees |
|---|---|
| Setup, first screen | "Restore" |
| After Restore | Two cards: "From a local backup" and "From Tuvima Cloud" |
| Tuvima Cloud, signed in | List of up to 5 backups (date, size), then passphrase box |
| No plan or no backups | Plain note and "Use a local backup instead" |
| Wrong passphrase | "That passphrase didn't open this backup. Try again." |
| Settings > Backup | Destination "Tuvima Cloud": on/off, set passphrase, last backup time, Back up now, the one-line no-recovery warning |
| Tuvima unreachable | "Tuvima Cloud can't be reached right now." Nothing else affected |
| Phone | Same, one column |

## 5. Data / model changes
Backup archive gains the server key (only for this destination, and only when the person chose the cloud). A sealed envelope format (key from passphrase, authenticated encryption, version field). New plan feature `cloud_backup`. Tuvima ID stores up to 5 sealed blobs per account with date and size only.

## 6. Work packets
- **CB-WP1 Sealed envelope and key handling (Complex, reviewer sign-off).** Done when: a backup seals and opens with the passphrase; wrong passphrase fails cleanly; a tampered file is refused.
- **CB-WP2 Cloud destination and schedule (Standard).** Depends WP1 and Tuvima's storage service. Done when: weekly and Back up now work; the oldest is replaced.
- **CB-WP3 Setup Restore flow with both options (Standard).** Depends WP2 and the first-run setup rework. Done when: both cards show; a restore from the cloud succeeds on a fresh install.
- **CB-WP4 Key rotation after restore (Standard).** Depends sign-in WP1. Done when: the old key stops working after a restore.
- **CB-WP5 Settings card, warnings, lapse messages, docs (Standard).** The restore screen says in one line that the Library is rebuilt from the folders and can take a while.
- **CB-WP6 Measure and check (Standard).** Measure a real backup and tune the caps before shipping; restore onto a fresh install pointed at the same small test library and compare before and after (progress, corrections, titles). Also confirm whether folder paths survive a move to another computer and whether the rescan starts by itself.
- **Tuvima side:** per-account sealed storage, sign-in for a fresh install, limits, 90-day lapse rule, `cloud_backup` feature (handoff).

## 7. Local checks
- **L1.** Back up to Tuvima Cloud from SHY-DESKTOP, wipe a test Library, restore from the setup screen.
- **L2.** Wrong passphrase and a lapsed plan show the plain messages.
- **L4.** Restore onto a fresh install pointed at the same small test library; compare progress, corrections and titles with before.
- **L3.** After restore the old machine can no longer sign in to Tuvima ID as the server.

## 8. Risks and open questions
- **Risk:** a forgotten passphrase loses the copy (D3). **Risk:** a weak passphrase is guessable offline if Tuvima's storage leaks; use a slow key derivation and show a strength hint.
- **Structural fixes are now kept ([backup and restore](backup-and-restore.md) Version 10, D21):** locked matches, series placements, episode coverage and moved editions travel in the backup (about 150 bytes each, so well under the 10 MB cap) and are applied before the Engine guesses after a restore (Shy, 2026-12-03). This replaces the earlier note that they were re-guessed. Version 11 (D27 to D32) adds a locked or rejected match on a show or album (kept by the fingerprints of up to five of its files, under 500 KB for 1,000 of them), and applies fixes for files already in the Library at the end of a restore, in the background; a file that already holds a different locked choice keeps it.
- **Open for Tuvima:** the storage service and limits; whether "set up with Tuvima ID" can complete before any server is linked; exact retention after a lapse.

## Plain English summary
Eligible Tuvima+ members can keep a sealed backup with Tuvima. On a new computer, Restore offers a local file or Tuvima Cloud. Sign in, pick a backup, type the passphrase, and the Library returns as it was. Tuvima cannot read it, and a forgotten passphrase cannot be recovered.
