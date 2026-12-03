# Spec: Built-in HTTPS and router door

> **Status:** Built, awaiting Local checks · **Version:** 1 · **Last updated:** 2026-12-03 · **Related docs:** [Product overview](../product/overview.md) · away-connection-port-first.md (Locked, this spec delivers its WP1 and WP3) · remote-access.md (D16 named built-in HTTPS as a later spec) · away-connection-spike.md

Locked by Shy 2026-12-03 (answers 183 agreed, 184B). It is the first half of "port first" (decision Q179A, 2026-12-03). It has no dependency on Tuvima's address service, so it can be built now with a test certificate; it becomes useful to people when the away spec adds the Tuvima certificate.

## Version 2 amendments (Shy, 2026-12-03; from the certificate handoff, answers Q185A, Q186A, Q188A)
Where these differ from Version 1, these win. Version 1's body is not rewritten.
- **B1. Certificate source (replaces the certificate line in section 2).** The Engine makes its own private key at home and a certificate signing request (CSR), asks Tuvima to order the certificate, and installs the chain Tuvima returns. Library carries no certificate-ordering code of its own. This spec builds key and CSR creation, the store, reload on replacement, and a stand-in certificate source that hands back a generated test certificate.
- **B2. Key never backed up (replaces D4 and "included in backup" in section 2).** The certificate and its private key are never put in any backup. After a restore Library asks Tuvima for a new certificate (about a minute). The Tuvima ID server key keeps its own rule (sign-in A13).
- **B3. Wording.** Where the Remote access card speaks of the address, it says it is "unlisted, not secret": public certificate logs list every name.
- **WP1 done-when adds:** a CSR is produced and the key never leaves the protected folder; a guardrail test proves the key and certificate are excluded from every backup.
- **B4. No home HTTPS from Tuvima (Q187).** The certificate covers the outside address only; home-network HTTPS stays the owner's own route.

## 1. Goal

The Engine can serve its own secure (HTTPS) connection on one outside port, and it can open that port on the home router by itself, telling the owner plainly whether it worked. No relay and no content ever leaves the home.

## 2. Scope

**In scope**
- HTTPS on a chosen outside port using a certificate the Engine holds. The certificate comes from Tuvima: the Engine gets its own free certificate through Tuvima ID's DNS record (away-connection-port-first.md WP2). This spec builds the secure connection with a replaceable certificate source, tested with a generated test certificate.
- Certificate store in the protected data folder, included in backup, reloaded when replaced without a restart.
- Router door: automatic port opening (UPnP, NAT-PMP, PCP) using the router mapping the Engine already has, a fixed high default port (Q177A) changeable in Advanced, next free port if refused, manual steps with live ticks, and the shared-address warning shown before any step.
- Settings > Network > Remote access shows the result in plain words.

**Out of scope**
- Owner-uploaded certificates (Q184B: Tuvima provides the certificate; people with their own domain keep using a proxy or tunnel as today), getting certificates automatically, the Tuvima address, the outside check (all in away-connection-port-first.md).
- Any relay, any media through Tuvima.

## 3. Decisions made

- **D1.** One fixed high default port (number chosen at lock after a clash check against common software), changeable in Advanced (Q177A).
- **D2.** Opening the door is never automatic at install; the owner turns it on from the Remote access guide (contract P1).
- **D3.** Traffic arriving on this port is outside traffic: sign-in on every route, no-password profiles refused (existing ingress rules; verified in the away spec WP5).
- **D4.** The private key never leaves the server and is part of backup.
- **D5.** Security-sensitive: Shy reviews before merge (Q181A).

## 4. UI behaviour

| Situation | What the person sees |
|---|---|
| Normal | Card "Open the door" with ticking steps: Router answered, Port opened, Secure connection ready |
| Router opened it itself | One sentence "Library opened port N on your router" |
| Router refuses | Plain steps to forward by hand, address and port ready to copy, Check again |
| Shared-address provider | Warning first: a door cannot work, try Tailscale or a tunnel |
| No certificate yet | "Waiting for your Tuvima address and certificate" (until the away spec ships, the card says secure connection is not available yet) |
| Port already in use | Library says so and offers the next free port |
| Phone | One step per screen; steps that must run on the server computer are tagged |
| TV | Not shown |

## 5. Data / model changes

`network.json` gains outside port, automatic-or-manual flag and last result. Certificates and key in the Engine's protected data folder. Pre-release: reset acceptable.

## 6. Work packets

### WP1 — Built-in HTTPS
- **What it does:** Serve HTTPS on the outside port with a stored certificate; reload on change.
- **Files likely touched:** Engine hosting and certificate store (to be confirmed), tests
- **Depends on:** none
- **Size:** Complex (security review)
- **Done when:** a test connects over HTTPS with a test certificate and a replaced certificate is picked up without a restart.

### WP2 — Router door
- **What it does:** Opens and keeps the port automatically; manual path; shared-address warning; next-free-port on clash.
- **Files likely touched:** existing router-mapping provider and Remote access pages (to be confirmed)
- **Depends on:** none
- **Size:** Standard
- **Done when:** a spy router reaches "Port opened", a refusing spy reaches the manual steps, and the shared-address warning shows before any step.

### WP3 — Guide card and phone layout
- **What it does:** The "Open the door" card inside the Remote access guide, all rows of section 4, phone layout.
- **Depends on:** WP1, WP2
- **Size:** Standard
- **Done when:** every row of section 4 renders at phone and desktop width in a component test.

### WP4 — Public documentation
- **What it does:** tuvima-docs page on the router door and own-certificate HTTPS.
- **Depends on:** WP3
- **Size:** Standard
- **Done when:** the docs build passes with the page listed in its manifest.

## 7. Local checks

- **L1.** On SHY-DESKTOP, press Open the door on the real router; record whether the port opened by itself.
- **L2.** From a phone on mobile data, open the address with a test certificate and sign in.
- **L3.** Block the port on purpose and confirm the manual steps and next-free-port behave.
- **L4.** Behind a shared-address provider (if available) confirm the warning appears first.

## 8. Risks and open questions

- **Risks:** some routers and providers cannot open a port (fall back to Tailscale or a tunnel); opening a port exposes sign-in to the internet, so rate limits and sign-in strength matter (reviewed by Shy).
- **Q183. ANSWERED 2026-12-03 (agreed):** exact default port number picked from the unassigned high range after a clash check, confirmed by Shy at the build's review.
- **Q184. ANSWERED 2026-12-03 (B):** Tuvima provides the certificate; no owner upload now.

## 9. Plain English summary

The Engine learns to serve a secure connection by itself and to open one door in your router, telling you plainly if it worked. This is the groundwork for reaching your Library from anywhere without Tailscale.
