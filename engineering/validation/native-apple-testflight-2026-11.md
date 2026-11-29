# TestFlight and App Store: what Shy does by hand

> Spec: [ios-apps](../specs/ios-apps.md), WP-A8 (D7) · Written 2026-11-29 · Text to paste: [native-apple-store-listing-2026-11.md](native-apple-store-listing-2026-11.md) · Status: Not started (needs Shy)

The build made the signing setup, the upload script, the app icon, the privacy manifest and the listing text. Nothing below can be done by a build: Apple needs a person to sign in, accept agreements and press submit. Written from what I know of Apple's process; I did not open App Store Connect, so button names may differ. **Nothing is submitted to the App Store, and the CarPlay entitlement is not requested, until the account conversion is done** (D7).

## 1. Convert the developer account (yours alone)

Ask Apple Developer Support to convert the individual account to an organisation account for Tuvima (D-U-N-S number ready). It can take weeks. If Apple refuses, a new organisation account costs another yearly fee.

## 2. Agreements and money (after conversion)

In App Store Connect, under Business: accept the Paid Apps agreement and fill in banking and tax. Without it a paid app cannot be released.

## 3. Create the app record

Apps, New App: iOS, name Library, bundle ID `com.tuvima.library.Tuvima` (read the Apple TV question in the listing text first), SKU of your choice.

## 4. Make the App Store Connect key (once)

Users and Access, Integrations, App Store Connect API: generate a key with the **Admin** role (I believe cloud signing for distribution needs it; if App Manager is enough on the page, use that). Download the `.p8` file (offered once), note the Key ID and Issuer ID. Keep the file outside every repository, for example `~/Secrets/library-apple/`. Never paste it into a chat, an issue or a pull request.

Find your Team ID on developer.apple.com under Membership.

## 5. Send a TestFlight build (from the Mac Mini, after the conversion)

Upload only after the account conversion (D7), or the app record lands under the individual account. Connect your
iPhone to the Mac once and let Xcode register it: automatic signing needs at least one registered device.

Sign in to Xcode with the Apple ID once (Xcode, Settings, Accounts). Then, from the repository folder:

```bash
export TUVIMA_APPLE_TEAM_ID=YOUR_TEAM_ID
export TUVIMA_ASC_KEY_ID=YOUR_KEY_ID
export TUVIMA_ASC_ISSUER_ID=YOUR_ISSUER_ID
export TUVIMA_ASC_KEY_FILE="$HOME/Secrets/library-apple/AuthKey_YOUR_KEY_ID.p8"
export TUVIMA_BUILD_NUMBER=1
clients/apple/release/testflight.sh
```

The script archives the app, signs it for distribution and uploads it. Raise `TUVIMA_BUILD_NUMBER` for every upload. `--archive-only` stops before uploading. Without the CarPlay entitlement the signed app has no CarPlay (that is expected); once Apple grants it, set `TUVIMA_CARPLAY=1`.

## 6. Install on your iPhone and iPad (Local check)

In App Store Connect, TestFlight: wait for processing, add yourself as an internal tester, install the TestFlight app on both devices and install Library. Then run the real-device checks in [the batch list](batch.md).

## 7. Ask for the CarPlay entitlement (after conversion)

developer.apple.com, request the **CarPlay audio app** entitlement. It can take weeks. When granted, add the CarPlay capability to the app ID, then upload with `TUVIMA_CARPLAY=1`.

## 8. Before submitting

1. Run the demo server for Apple's reviewers on a public `https` address, with a few public-domain files and a demo administrator.
2. Paste the listing text, privacy answers, screenshots and reviewer notes.
3. Set the price to $4.99.
4. Submit for review.

## Open decisions

1. Bundle ID, and whether Apple TV is sold under the same purchase (same bundle ID) or separately.
2. App Store name if "Library" is taken.
3. Category, age rating, the privacy answer.
4. Where the demo server runs.
