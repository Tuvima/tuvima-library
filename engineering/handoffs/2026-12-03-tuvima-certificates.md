# Handoff to the Tuvima team: certificates for Library's Tuvima address

Run by Shy: paste this to the Tuvima team. Related Library specs (Locked, Version 2 amendments to follow): `engineering/specs/away-connection-port-first.md` (WP2 changes from Library ordering to Tuvima ordering), `engineering/specs/built-in-https-and-router-door.md` (certificate key not backed up), `engineering/contracts/self-hosted-apps-contract.md` section 8 and 10.

Date: 2026-12-03. From: the Library planning project. Status: Ready to send. Answers agreed by Shy 2026-12-03: Q185 A (Tuvima orders), Q186 A (certificate key never backed up), Q187 (no home HTTPS from Tuvima), Q188 A ("unlisted, not secret"), Q189 A (address stops after grace, label kept).

## 1. What Library is deciding

A Library server that is linked to Tuvima ID and on a paid plan gets a fixed address `<random>.library.tuvima.app`, reachable from outside with a browser-trusted HTTPS certificate. The owner opens one router port; video goes straight home-to-viewer. **Tuvima never carries video.** The certificate's private key never leaves the home server.

**Decided (Shy, 2026-12-03):** the certificate is part of the paid plan. Library does NOT provide HTTPS for home-network use; people who want it at home use their own route (Cloudflare tunnel, a reverse proxy, Tailscale). So there is no "home name" and no home certificate in this handoff. Plain local addresses keep working exactly as today.

## 2. What Tuvima must provide

1. **Authoritative DNS for `library.tuvima.app`** with an API: one A (and later AAAA) record per server label, 60-second life, kept pointing at the home's current public address (already in contract section 8).
2. **Certificate issuance, free CA (Let's Encrypt)**, for exactly one name per server: `<label>.library.tuvima.app`. Two routes,:
   - **Decided (Q185 A): Tuvima orders on the server's behalf.** New call `POST api/servers/me/certificate` with the server's certificate signing request (CSR; key generated at home, never sent). Tuvima validates ownership of the name itself (it owns the DNS), orders the certificate, and returns the chain, either at once or via polling (`GET api/servers/me/certificate` with `state` = `pending | ready | failed`, `notAfter`, `retryAfter`, plain `reason`). Tuvima handles rate limits, ACME renewal information, certificate profile changes and, if wanted, a second free CA as backup. Library carries no ACME code.
   - **Not chosen (Q185 B, Library runs ACME itself):** Library runs ACME itself (Certes, MIT) and uses the existing `PUT/DELETE api/servers/me/acme-challenge` calls. Tuvima only publishes the TXT record. If kept, publish the challenge through a CNAME to a separate challenge zone so a leaked DNS credential cannot touch the address records.
3. **Public Suffix List entry for `library.tuvima.app`** (start now, it takes weeks; Tuvima must prove control of the domain and check the list's current registration-length rules). Effect: each server counts as its own registered domain for Let's Encrypt limits, and servers cannot read each other's cookies.
4. **Let's Encrypt rate-limit increase** for the registered domain (their override form), as a backstop. Background: 50 new certificates per week per registered domain, shared by all accounts; renewals are exempt only when requested using ACME Renewal Information (ARI). Also note 5 duplicate certificates per week for the same exact name (matters when one server restores repeatedly) and a failed-validation limit per hour (so retries must back off). See https://letsencrypt.org/docs/rate-limits/.
5. **Renewal by fraction, not days.** Let's Encrypt cuts maximum lifetime from 90 to 45 days by February 2028 (https://letsencrypt.org/2025/12/02/from-90-to-45). Renew at about one third of lifetime left or when ARI says so. Use the default profile, not 6-day certificates (home servers sleep). Spread renewals with jitter. Tuvima outage tolerance shrinks to about two weeks at 45 days: a status page and an alert on the issuance service are required.
6. **Monitoring:** watch Certificate Transparency logs for any certificate for `*.library.tuvima.app` that Tuvima did not order; alert on Let's Encrypt errors and limit usage.
7. **Plan-lapse behaviour.** During the 7-day grace nothing changes. After `graceUntil`: stop publishing the address record, refuse certificate orders (`connect_not_in_plan` or a new `address_paused` code, plain reason), keep the label reserved (labels are never reused) so renewal restores the same address. The certificate already at home simply expires; home use is untouched. Contract section 10's table row ("keeps the link, ids and address") and its text ("the address stops") should be reworded to say exactly this. Unlink/suspend: remove the record at once; no revocation needed (short lifetime, record gone).
8. **Status for Library's screens:** extend `GET api/servers/me/address` with `certificate: { state, notAfter }` so Library can show "Secure connection ready / renews on <date> / expires soon".

## 3. What Library will do (so Tuvima knows the other side)

- Keep the private key in the Engine's protected data folder. **Q186 A: the certificate key is never put in a backup**; after a restore Library asks for a new certificate (about a minute). The Tuvima ID server key keeps its existing rule (only with "Include keys" plus PIN).
- Check daily (jittered), retry with backoff (1 h, 6 h, 24 h), keep serving the old certificate until it expires, show an amber card 10 days before expiry, and mark away access "Not reachable: certificate expired" if it does. Home use never depends on it.
- Show wording **"unlisted, not secret"**: browsers require certificates to appear in public Certificate Transparency logs, so every `<label>.library.tuvima.app` name and its DNS address is discoverable. Protection comes from sign-in on every route, rate limits, and the owner's opt-in, not from secrecy.
- Wait for your wave 4; until then Library builds against a fake that follows this file.

## 4. Open points for you

- Confirm you are happy to run the small issuance service (A means a queue, retries and monitoring on your side).
- Realistic date for the Public Suffix List request and the Let's Encrypt limit increase; launch of away access should wait for at least the increase.
- Whether to add a second free CA as backup (needs an account with that CA).

## 5. Plain English summary

Library owners on a paid plan get a web address and a free security certificate from Tuvima. The secret key stays on their computer. Tuvima must ask Let's Encrypt for a higher weekly limit and get the address domain listed so every server counts separately, otherwise only about 50 new servers a week could get a certificate. Renewals follow the shrinking certificate lifetimes. If a plan lapses, the address and new certificates stop after a week, the same address comes back when the plan does, and home use is never affected. HTTPS for the home network is not Tuvima's job.
