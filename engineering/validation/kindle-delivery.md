# Personal Kindle delivery

Send one permitted, unprotected EPUB or PDF from a selected Library shelf. This local tool hands the entire document and filename to your mail provider and Amazon. Use it only when you have permission. Library does not send mail in the background or use the household notification account.

## Set up once

1. In Devices, pair a dedicated read-only reader. Leave progress, Kobo sync and enriched copies off. Select titles, a collection or next volume. The adapter lists eligible selections only. The pairing itself can still browse the profile’s OPDS catalog.
2. Install Node 24 and PowerShell 7 (`pwsh` on PATH) on your private computer. Create a private directory for delivery receipts and reuse it across runs.
3. Provide `TUVIMA_READER_PASSWORD` through the child process environment using a secret manager. Use the HTTPS OPDS address shown at pairing. Never put passwords in the URL, arguments or a checked-in file.
4. For sending, set `TUVIMA_KINDLE_TO` to one personal @kindle.com address and `TUVIMA_SMTP_FROM` to an [approved sender](https://digprjsurvey.amazon.com/csad/help/node/GX9XLEVV8G4DB28H). Supply `TUVIMA_SMTP_HOST`, `TUVIMA_SMTP_USER` and `TUVIMA_SMTP_PASSWORD` in the same private environment. Use a provider supporting password or app-password submission on port 587 with STARTTLS. Clear credentials after use.

## Preview and send

Run from the repository root. Replace the example values with the catalog address, private directory and one asset ID printed by preview.

```sh
node tools/kindle-delivery.mjs <https-opds-address> <private-directory>
node tools/kindle-delivery.mjs <https-opds-address> <private-directory> --send <asset-id>
```

Preview reads only the shelf. Each send downloads one file, checks its length and signature, then rechecks the selected entry. The tool caps the attachment at 32 MiB before mail encoding. Your mail provider can impose a lower limit. A valid header does not establish compatibility or rights. Check [Kindle format support](https://digprjsurvey.amazon.com/csad/help/node/TNtSm13k3txFI4EvDV).

The directory stores empty markers keyed by a hash of the server address, recipient and document bytes. A submitted marker suppresses repeats. A pending marker blocks concurrent or uncertain retries. If interrupted, rerun the same command to identify the pending marker. Confirm the earlier process has stopped and the mail provider did not accept the message before removing that one marker to retry. Replacing the directory or changing the server address loses duplicate protection. Revocation stops future Library access. It cannot recall a sent file.

## Separate manual check

Use a permitted test EPUB and PDF with a disposable pairing. Confirm preview, receipt and readability on Kindle separately. Repeat the command and verify no duplicate. Try a withdrawn selection and revoked pairing. Record only format, client version and outcome. SMTP acceptance cannot establish Kindle conversion or delivery. Kindle progress and notes do not return.
