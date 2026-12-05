# Spec: Away connection by open port and Tuvima address

> **Status:** Built, awaiting Local checks · **Version:** 2 · **Last updated:** 2026-12-03 · **Related docs:** [Product overview](../product/overview.md) · remote-access.md · tuvima-id-sign-in.md (Version 3) · away-connection-spike.md · contracts/self-hosted-apps-contract.md (sections 8, 9.4) · spike findings (`away-connection-spike/findings.md`)

Locked by Shy 2026-12-03 ("lock it and build it"; answers 177A to 182A). Questions used range 177 to 182 (Remote access range 170 to 179 and Tuvima ID 190 to 199 are the neighbours). **Build order (Q179A):** WP1 and WP3 are built first as their own spec, `built-in-https-and-router-door.md`; this spec's WP1 and WP3 are done when that spec is Built. Tuvima's address service is wave 4 of their build and does not exist yet, so the Tuvima-dependent packets are built against a fake and switch on when it ships.

## Version 2 amendments (Shy, 2026-12-03; from the certificate handoff and the review of Tuvima's contract v1 of 2026-12-03)
Where these differ from Version 1, these win. Version 1's body is not rewritten.
- **C1. Tuvima orders the certificate (replaces D6 and WP2; Q185A).** WP2 becomes "Certificate by Tuvima order": the Engine sends a CSR to `POST api/servers/me/certificate`, polls `GET api/servers/me/certificate` (pending, ready or failed, with `notAfter`, `retryAfter` and a plain reason), installs the chain and renews when about a third of the lifetime is left or when Tuvima says so, with jitter. It checks daily (jittered), retries after 1 hour, 6 hours, 24 hours, keeps the old certificate until it expires, shows an amber card 10 days before expiry and "Not reachable: certificate expired" if it does. No ACME code, no Certes, no new licence entry. Done-when runs against a fake Tuvima ID. The order is placed only after the server is linked and the owner has turned remote access on, because the address becomes public in certificate logs when the certificate is issued.
- **C2. Key never backed up (replaces the backup line in section 5; Q186A).** After a restore Library asks for a new certificate. Certificate lifetimes fall from 90 to 45 days by February 2028, so renewal is by fraction, not days; Tuvima being down for about two weeks is the limit at 45 days (replaces the "90 days, renewal starts at 60" risk).
- **C3. "Unlisted, not secret" (replaces "hidden" in D3 and D8; Q188A).** The first-use card gains: "Your server's address will appear in public certificate lists. Protection comes from sign-in on every page, not from the address being secret."
- **C4. Plan lapse (Q189A).** During the 7-day grace nothing changes. After it, Tuvima stops publishing the address, refuses new certificates and keeps the name reserved; the certificate already at home runs out; home use is untouched. The card says so, and renewing brings back the same address.
- **C5. Status.** The card shows "Secure connection ready", "Renews on <date>" or "Expires soon" from the `certificate` status on Tuvima's address call.
- **C6. Return address with a port.** Our default outside port is not 443, and the contract registers the sign-in return address without a port. Until Tuvima answers, Library registers `https://<label>.library.tuvima.app:<port>/auth/tuvima/callback` as one of its own extra return addresses and updates it when the port changes.
- **C7. WebRTC and wave 5.** Contract sections 9 and 13 (WP8 doorbell and WebRTC) are not part of Library's plan (Q182A). Away sign-in works from Tuvima's wave 4 in direct mode; wave 5 is not needed. Tuvima is asked to hold wave 5 spend until the L6 data is in.
- **C8. Review gate.** Shy still reviews WP1, WP2 and WP5 before merge (Q181A).
- **C9. No home HTTPS from Tuvima (Q187).** The certificate is part of the paid plan and covers the outside address only. Library gives no HTTPS name for the home network; people who want it at home use their own route (tunnel, reverse proxy, Tailscale). Plain local addresses work exactly as today.
- **C10. Away from home, Tuvima ID is the only way in (Shy, 2026-12-03).** While the built-in secure connection (the Tuvima address) is on and the server is linked to Tuvima ID, a sign-in from clearly outside is accepted only when it comes through Tuvima ID. Local passwords and passkeys are refused from outside (home and this computer are unchanged), so there is nothing to guess and the per-visitor guessing limit is not needed. Own ports, tunnels, proxies, Tailscale and servers not linked to Tuvima ID keep sign-in name plus password or passkey (spec sign-in-without-email).

## 1. Goal

A person away from home reaches their Library server, at full quality, through a plain address that never changes, with no VPN. The owner opens or forwards one port on the home router (Library does it automatically where the router allows, and shows plain steps where not). Tuvima only supplies the helper parts: the hidden address, a free certificate, and an outside check. **Tuvima never carries the video**, and there is no relay.

This is the "port first" direction Shy chose on 2026-12-02, after the feasibility test showed the WebRTC route is unproven for film-quality video and its .NET library has a licence-versus-security problem.

## 2. Scope

**In scope**
- A fixed hidden address `<random>.library.tuvima.app` for a linked server, kept pointing at the home's current public address by Tuvima ID.
- Library opens a router port by itself (UPnP, NAT-PMP, PCP) when the router allows it; otherwise it shows manual port-forward steps with a live tick.
- Built-in HTTPS on that port with a free certificate (Let's Encrypt, via Tuvima ID's DNS record), private key kept at home, renewed automatically.
- An outside "can you reach me?" check from Tuvima ID, shown as "Reachable from anywhere" or a plain reason it is not.
- Outside connections treated as internet traffic: every route needs sign-in; no-password profiles stay home only.
- Roku and plain web browsers work through this address.

**Out of scope**
- WebRTC introductions, relays, TURN, any media through Tuvima (parked; revisit only if real-network data shows many homes cannot open a port).
- IPv6 helper from Tuvima (later, when Tuvima ships it).
- Tailscale, tunnel and own-domain routes: unchanged from remote-access.md; they stay for homes that cannot open a port.
- Tuvima ID sign-in itself (tuvima-id-sign-in.md). This spec only needs a linked server.

## 3. Decisions made

- **D1. Port first.** The owner's port is the main away path (Shy, 2026-12-02). Reason: full-speed direct play of the original file, works for Roku and any browser, no transcoding, no licence trouble.
- **D2. No relay, ever.** If the port is closed, away access is simply off and Library says why and what to try (Tailscale or a tunnel). Reason: Privacy and cost (standing rule: never relay video through Tuvima).
- **D3. Tuvima helps, never carries.** Tuvima ID provides the address, the DNS record for the certificate, and the outside check. It sees only that the server is online, its address, and check results.
- **D4. Owner opts in.** Away access is never switched on automatically (contract P1). The Remote access guide offers it as a method beside Tailscale and own address.
- **D5. Automatic first, manual second.** Library tries to open the port itself and verifies it from outside; manual steps appear only if that fails.
- **D6. Certificate stays at home.** The private key never leaves the server; Library asks Tuvima ID only to publish the DNS check record. ACME library: Certes 4.1.0 (MIT), licence confirmed in the spike.
- **D7. Outside is internet.** Anyone arriving through this address is outside traffic: no-password and PIN-only profiles are never offered; sign-in is required on every route; rate limits and sign-in logs use the visitor's own address (contract 9.4).
- **D8. Plain wording.** The Remote access card says in one sentence that Tuvima can see whether the server is online and nothing about what is in it.
- **D9. Roku rule.** Roku and similar apps use the plain address only when the check says "Reachable from anywhere" (Shy's rule: Roku connects by plain address only).

## 4. UI behaviour

Lives inside the Remote access guide (remote-access.md): a new method "Tuvima address" in the Choose step, suggested when the router allows port opening and the server is linked to Tuvima ID.

| Situation | What the person sees |
|---|---|
| Not linked to Tuvima ID | Method shown greyed with "Link your Tuvima ID first" and a button to Settings > Security |
| Normal | Card "Open the door": a progress list (Router answered, Port opened, Certificate ready, Outside check passed), each ticking live |
| Router opened the port itself | Green tick, one sentence "Library opened port N on your router" |
| Router refuses | Plain steps for forwarding by hand with the server's home address and port ready to copy; "Check again" button |
| Shared-address provider (carrier-grade NAT) | Warning first, before any step: "Your internet provider shares one address between homes, so a door cannot work. Try Tailscale or a tunnel." |
| Certificate pending | "Getting your secure certificate (takes about a minute)" with progress |
| Outside check fails | The single likeliest reason (port closed, firewall, wrong forward target) and one next step |
| On | Status "Reachable from anywhere", the address with Copy and QR, recent outside sign-ins, one off switch (existing) |
| Address changes at home | Silent; if the check fails after a change, a banner "Your connection changed, re-checking" |
| Tuvima ID offline | "Tuvima's address service is not answering. Home use is unaffected." Away use keeps working for people who already have the address if the home address has not changed |
| Phone | One step per screen, steps that must run on the server computer are tagged |
| TV | Not shown |

First-use card text (required): "Tuvima helps your friends find your server. Video goes straight from your computer to their device. Tuvima can see when your server is online, never what is on it."

## 5. Data / model changes

- `network.json`: remote access method gains a Tuvima-address option, with outside port, automatic-or-manual flag and last check result. Pre-release: reset acceptable, no conversion.
- Certificate and private key stored in the Engine's protected data folder, included in backup (key backup rule from tuvima-id-sign-in.md applies).
- No content facts leave the home. Tuvima ID receives: server label, outside port, certificate-check records, probe answers.
- Engine answers a probe at `/.well-known/tuvima-probe/<token>` over HTTPS (contract section 8).

## 6. Work packets

### WP1 — Built-in HTTPS (delivered by built-in-https-and-router-door.md)
- **What it does:** The Engine serves HTTPS on a chosen outside port with a certificate it holds, and reloads it when renewed. Prerequisite named in the spike spec and remote-access D16; this packet is the first piece of that later spec.
- **Files likely touched:** Engine hosting and certificate store (to be confirmed), tests
- **Depends on:** none
- **Size:** Complex (security review)
- **Done when:** a test connects over HTTPS with a test certificate and a renewed certificate is picked up without a restart.

### WP2 — Certificate by DNS record
- **What it does:** Gets and renews a Let's Encrypt certificate for the server's hidden address by asking Tuvima ID to publish the DNS record, keeping the key at home; renews with a third of the lifetime left.
- **Files likely touched:** new Engine service using Certes, a Tuvima ID client (to be confirmed), tests with a fake ACME and a fake Tuvima ID
- **Depends on:** WP1, Tuvima wave 4 (fake until then)
- **Size:** Complex
- **Done when:** against the fakes, a certificate is issued, stored, renewed early, and a failed record shows a plain error. Licence entry added for Certes.

### WP3 — Router door (delivered by built-in-https-and-router-door.md)
- **What it does:** Opens and keeps the outside port through the router automatically (UPnP, NAT-PMP, PCP) using what the Engine already has for router mapping, with the manual-steps path and live ticks.
- **Files likely touched:** existing router-mapping provider under Engine network code (to be confirmed), Dashboard Remote access pages
- **Depends on:** none
- **Size:** Standard
- **Done when:** a spy router provider reaches "Port opened" and a refusing spy reaches the manual steps card; shared-address warning shows before any step.

### WP4 — Probe and outside check
- **What it does:** Answers the probe, calls Tuvima ID to start a check, shows "Reachable from anywhere" or the single likeliest reason.
- **Files likely touched:** Engine probe action, Tuvima ID client, Dashboard status (to be confirmed)
- **Depends on:** WP1, Tuvima wave 4 (fake until then)
- **Size:** Standard
- **Done when:** with a fake Tuvima ID, success and each failure reason render the right card.

### WP5 — Outside traffic rules
- **What it does:** Confirms all traffic via the address is classed outside: sign-in required, no-password profiles refused, rate limits and logs by visitor address.
- **Files likely touched:** existing ingress classifier and sign-in checks (to be confirmed), tests
- **Depends on:** WP1
- **Size:** Standard (security review)
- **Done when:** a no-password profile cannot sign in through the address; a test shows the visitor's own address in the log.

### WP6 — Guide method, wording and phone
- **What it does:** Adds the "Tuvima address" method to the guide, the first-use card, the status and off switch, phone layout, and the "Tuvima ID offline" and "connection changed" states.
- **Files likely touched:** Remote access pages, shared App* parts (to be confirmed)
- **Depends on:** WP3, WP4
- **Size:** Standard
- **Done when:** every row of section 4 renders at phone and desktop width in a component test; mock-up at 1024, 1280, 1440 and phone matches.

### WP7 — Public documentation
- **What it does:** tuvima-docs page: how away access by open port works, what Tuvima sees, router help, when to use Tailscale or a tunnel instead.
- **Files likely touched:** `content/products/library/` pages and manifest (to be confirmed)
- **Depends on:** WP6
- **Size:** Standard
- **Done when:** docs build passes with the new pages listed in the manifest.

## 7. Local checks

- **L1.** On SHY-DESKTOP with a linked server, press Open the door on the real router; record whether UPnP opened the port itself.
- **L2.** From a phone on mobile data, open the address; sign in; play a 1080p and a 4K film from a generated test library; note start time and any stalls (never real media over a test route).
- **L3.** Roku: connect by the plain address only after the check says "Reachable from anywhere".
- **L4.** Repeat on a home behind a shared-address provider (if available) and confirm the warning appears before any step.
- **L5.** Change the home's public address (restart the router) and confirm the address follows within a few minutes.
- **L6.** Try 5 to 10 other homes and note the share where Library opens the port by itself, where manual forwarding is needed, and where it is impossible. This is the number that decides whether WebRTC is revisited.

## 8. Risks and open questions

- **Risks:** some homes (shared-address providers, double routers, locked-down routers) cannot open a port, and Tuvima's helper cannot change that; they fall back to Tailscale or a tunnel. Opening a port exposes the server to the internet, so sign-in strength and rate limits matter (WP5 security review). Tuvima's address service depends on their wave 4 and a spend approval on their side. If Tuvima ID is down for long, certificates cannot renew (they last 90 days, renewal starts at 60).
- **Q177. Port number. ANSWERED 2026-12-02: A (fixed high default port, changeable; exact number chosen at lock after a clash check).** Plex uses a fixed default (32400, changeable in its settings), so a fixed port is the proven mechanic. A. One fixed Library default port (a high number, not 443), changeable in Advanced; Library picks the next free one only if the router refuses it (recommended, matches Plex); B. Fixed 443 (nicest address, often taken or blocked by providers); C. A random high port per server (fewer clashes, but harder to forward by hand and to explain).
- **Q178. ANSWERED 2026-12-03 (A: build the Library side now behind stand-ins, switch on when Tuvima ships). Switch-on timing.** A. Ship the Library side behind fakes now, switch on with Tuvima wave 4; B. Wait for Tuvima. Recommend A so Library is ready the day Tuvima ships.
- **Q179. ANSWERED 2026-12-03 (A: built-in HTTPS and router door first as their own spec, this spec on top). Order of build.** A. Built-in HTTPS and router door first as their own spec (useful for own-domain users too), this spec on top; B. All in this spec. Recommend A (smaller, safer security review).
- **Q180. ANSWERED 2026-12-03 (B: also add the address to invitations once Tuvima ID invitations exist). Plain address for browsers.** A. Show the address and QR to the owner to share; B. Also add it to invitations automatically. Recommend B once tuvima-id-sign-in invitations exist.
- **Q181. ANSWERED 2026-12-03 (A: Shy reviews WP1, WP2 and WP5 before merge). Security review gate.** WP1, WP2 and WP5 touch certificates and outside sign-in. A. Reserve a review for Shy before merge; B. Independent reviewer agent only. Recommend A (standing rule for security changes).
- **Q182. ANSWERED 2026-12-03 (A: park WebRTC, decide after L6). WebRTC.** A. Park it and decide after L6; B. Drop it from the Tuvima contract. Recommend A.

## 9. Plain English summary

This lets a friend or you away from home reach your Library through a stable Tuvima address. Library opens one door in your router by itself when it can (or shows you how), gets a free secure certificate, and checks from outside that it works. Video goes straight from your computer to the viewer; Tuvima only helps with the address and the check and never carries video. Homes that cannot open a door keep using Tailscale or a tunnel. Tuvima's side of this is not built yet, so Library is built against a stand-in first.
