# App Store listing text and privacy answers (iPhone and iPad)

> Spec: [ios-apps](../specs/ios-apps.md), WP-A8 · Written 2026-11-29 · Companion to [the by-hand checklist](native-apple-testflight-2026-11.md) · Status: Text ready, not entered in App Store Connect (needs Shy)

Paste-ready text for the App Store listing. The app is called **Library**; "Tuvima" appears only as the developer (the company). Field limits are the ones I know; App Store Connect shows its own beside each box and wins if it differs. **Shy to supply** or **Shy to decide** marks what is not in the repository.

## Names and money

| Field | Value |
|---|---|
| Name (30 characters or fewer) | Library (the App Store needs a unique name; if it is taken, **Shy to decide** the alternative, for example "Library by Tuvima") |
| Subtitle (30 characters or fewer) | Needs a Library server |
| Bundle ID (cannot change after the first upload) | `com.tuvima.library.Tuvima` (what the project builds today; **Shy to confirm** before the first upload) |
| Seller | Tuvima (shown once the account is converted to the company account, spec D7) |
| Price | $4.99, one time, iPhone and iPad together. No in-app purchases, no subscriptions, no ads. |
| Apple TV | Built with a separate bundle ID (`com.tuvima.library.tv`). Selling it under the same purchase would need the same bundle ID as the phone app, which cannot be changed after release. **Shy to decide** before either is uploaded. |
| Licence | Open source, Mozilla Public License 2.0 (https://github.com/Tuvima/tuvima-library, folder `clients`). **Shy to confirm** the App Store licence agreement can stay Apple's standard one beside MPL 2.0 source. |
| Support URL | https://github.com/Tuvima/tuvima-library/issues |
| Marketing URL | https://docs.tuvima.com/products/library/ |
| Privacy policy URL | https://docs.tuvima.com/products/library/policies/privacy/ (open it once to confirm it loads) |
| Category | **Shy to decide**; recommended Entertainment, secondary Music |

## Promotional text (170 characters or fewer)

Your own movies, shows, music and books on iPhone and iPad. Needs a Library server on your network.

## Description (4,000 characters or fewer)

Library shows the movies, TV shows, music, audiobooks and photos you already own on your iPhone and iPad, organised the way Library on your computer organises them.

IMPORTANT: this app needs a Library server. Library is free software that you run on your own computer or home server. It is not a streaming service, it does not come with any videos or music, and there is no Library account to create. Without a Library server this app has nothing to show. Get the server at https://docs.tuvima.com/products/library/.

What you can do
- Continue where you left off, on any of your screens.
- Browse Watch, Read and Listen, your collections and each Universe.
- Play video with subtitles, audio choices, bookmarks and Picture in Picture.
- Listen to music with a queue, lyrics and a lock-screen card, and to audiobooks with speed and a sleep timer.
- Send playback to an Apple TV or speaker with AirPlay.
- Download titles to play without a connection.
- Switch between the people in your household.

(Add "Keep a My List" once the My List page loads in the app.)

Connecting
1. Choose "Find my server on this network", or type your server's address.
2. The app shows a short code.
3. An administrator approves the code on your Library server. No password is typed in the app.

Your media stays yours. The app talks to your own server. It has no ads and no tracking, and it sends nothing to Tuvima.

(Add "CarPlay" to the list only once Apple has granted the CarPlay entitlement and a signed build shows it.)

## Keywords (100 characters or fewer)

media server,movies,tv shows,music,audiobooks,home library,self hosted,offline,photos

## What's New (first version)

First release. Connect to your Library server, browse, play and download.

## Privacy answers ("App Privacy")

| Question | Recommended answer |
|---|---|
| Do you or your partners collect data from this app? | **No, we do not collect data** (**Shy to confirm**). The app sends data only to the server the person connects it to, which is theirs; nothing goes to Tuvima or a third party. |
| Tracking | None. No advertising identifier, no analytics, no third-party code. |
| Privacy manifest | `clients/apple/iOS/PrivacyInfo.xcprivacy` declares no tracking, no collected data and the one required-reason API the app uses (its own settings, reason CA92.1). |
| Export compliance | The app uses only the system's HTTPS. `ITSAppUsesNonExemptEncryption` is `false` in the build, so App Store Connect does not ask each upload. |
| Local network | The app asks with "Library connects to your server on your home network." |
| Unencrypted connections | A home-network server may use plain `http`; the app allows that for local addresses only (`NSAllowsLocalNetworking`). |
| Account deletion | There is no Tuvima account. Settings, Sign out removes the device from the person's server. |
| Age rating | The app has no content of its own. Answer "None" to the content questions; **Shy to check** the rating offered, since it shows whatever the person owns. |

## Reviewer notes (App Review Information)

> Library is a player for the user's own server. To review it, connect to the demo server at **[address: Shy to supply]**: enter the address, choose Connect, and the app shows a code. Approve the code at **[Dashboard address]/pair** signed in as **[demo administrator: Shy to supply, entered only in App Store Connect]**. The app has no ads and no purchases beyond its price, and sends data only to the server entered.

Apple's reviewers connect over the internet, so the demo server needs a public `https` address.

## Screenshots

Use only the generated small test library and sample covers: never a real library, address or name. Capture from the simulators in the app's own dark theme. App Store Connect lists the exact sizes it needs (a large iPhone size and a 13-inch iPad size today; **check the page**).

1. Home with the hero card and Continue. 2. Watch grid. 3. A title's details. 4. Video player. 5. Music Now playing. 6. Audiobook player with its panel. 7. Downloads. 8. First connect.
