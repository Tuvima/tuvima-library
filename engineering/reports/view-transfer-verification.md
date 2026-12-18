# View transfer verification

## Pairing and ownership

On a new pairing, request and approve camera upload separately from access to see photos. A previously paired phone needs a new pairing to gain the upload grant. Camera backup starts only after the owner enables it on the phone and grants OS access.

The Engine serves the phone's choice at `GET /api/v1/view/backup`. The server counts people in the household before filtering by grant and View policy. The default is available only for one eligible person in a one-person household with no prior assignment. `PUT` requires the current revision, an eligible profile ID and its PIN if protected. Administrator assignment and clearing both advance the revision and invalidate confirmation. A phone continues browsing independently.

## Transfers

Use `/api/v1/view/transfers` on phones and `/view/transfers` for Dashboard uploads above 4 MiB. The Dashboard continues to send small files and documents through its existing upload endpoint. Only photos and personal videos are eligible for resumable transfer.

1. Start with `POST` and send `file_name`, `total_bytes` and lowercase hexadecimal `sha256`. A phone must include the confirmed `profile_id` and `revision`. Opening the same original returns its existing session for that owner.
2. Get the acknowledged byte count at `GET /{id}`. Append up to 4 MiB of raw data at `PUT /{id}?offset=N`. Retry identical bytes or query the acknowledged offset after a disconnect. Re-select the same file after a browser reload.
3. `POST /{id}/complete` verifies the staged digest and length, then uses View's ordinary filing rules. The phone path reopens the indexed original within the selected library and verifies its length and digest before issuing a receipt. This includes exact duplicates. The server records a completed response for retries. A receipt describes that point in time and cannot authorize deletion.
4. `DELETE /{id}` cancels a pending transfer. The maintenance sweep expires private staging data and receipts according to the upload abandonment setting. The per-file limit is 4 GiB. Each account can have up to 32 pending originals reserving at most 16 GiB in total. The free-space margin also applies.

## Queue and resource checks

1. Select a profile and pause the phone during a large batch. Swipe left or use Delete to skip an unfinished item. Verify that Undo and Restore all return it to the queue and Retry all leaves skipped items alone. Reopen the queue after a restart and check the history for the original destination.
2. Send the phone's aggregate counts using `PUT /api/v1/view/backup/progress` with `profile_id`, `revision`, `verified`, `pending`, `failed`, `skipped` and `state`. No filenames are needed. Settings → Security → Devices refreshes while open and marks old reports stale. Compare the report time with the separate last verified transfer time. Change the destination and check that the old revision can no longer update the report.
3. Upload the primary first. Each paired resource uses its own transfer with `companion_of` set to the primary's SHA-256. Confirm that all receipts identify the same item and that a rescan preserves the pair. A missing primary in the confirmed space must leave the item unverified. Android media access does not cover standalone XMP files.
4. In View, interrupt a browser upload and resume with the original bytes. Check the session history after changing profiles. A phone receipt records successful delivery at that time. Deleting a delivered item in Library does not instruct the phone to upload an unchanged original again.

## Physical-device release checks

- Pair two devices to different people. Try an invalid PIN, a read-only token and a profile with View disabled. Clear and change the destination while a transfer is paused. Confirm the old transfer cannot commit. Check the same scenario with a single household member and an explicitly cleared assignment.
- Back up a mixed 400-item camera roll with overlapping albums, paired resources, limited access and large videos. Interrupt at 42%, restart both app and server and compare offsets. Verify each stored resource against its source digest. Check background scheduling under charging, Wi-Fi and battery restrictions. Review partial resources individually.
- Verify display changes and SDR fallback with a physical HDR display before enabling the experimental Ultra HDR JPEG rendition via `TUVIMA_VIEW_HDR_PREVIEWS=1`. Check highlights, color, rotation and zoom with representative camera originals. Unsupported sources continue to use SDR previews.
- Restore to a clean device before considering any device cleanup feature. This implementation leaves camera originals in place. A successful upload does not provide off-site protection for the server's media folders.
