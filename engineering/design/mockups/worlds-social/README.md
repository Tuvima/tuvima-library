# Worlds community preview

An offline React mockup of a signed-in Worlds community inside Tuvima Social. [Product walkthrough](../../../handoffs/world-social-app.md) · [Review policy](../../../handoffs/world-community-review.md)

## Open the preview

From the Library repository root with a sibling Social checkout and its web dependencies installed, run `node engineering/design/mockups/worlds-social/build.cjs`. Optional arguments are the Social web directory and output HTML path. Open `.tmp/worlds/Worlds.html` for the member experience and `.tmp/worlds/Worlds-admin.html` separately for Tuvima staff. Keep the compiled file local because it embeds Social assets and styles. Only the reference links intentionally open external sites.

The generator uses Social’s React runtime, icons, Wordmark, design tokens, global styles, theme, strip styles, fonts and logo. The local frame mirrors the community layout with preview controls in place of live account menus. It does not start Next.js or call Social, ID or Library. The illustrations are generated layout studies. No cast photos are embedded, and the browser never calls an AI service. The default **Concept art** view demonstrates a fully illustrated design. Switch to **Library first** to see character initials where verified portraits are unavailable, or **No artwork** for entirely image-free navigation. These controls are a preview, independent of production entitlements.

## Discover and navigate

1. Discover Worlds opens first. Search by title, ship or alias, filter by medium, or save a World for the selected preview persona. Middle-earth and Ferrari are short contrasts. The Expanse is the worked example.
2. Choose **Explore World**. Browse characters, ships, places and factions. Open the Canterbury from Ships or through James Holden. For a longer route follow Star Helix → Joe Miller → Julie Mao → Scopuli → Canterbury.
3. Choose **Relationships** to move the focus between linked records. Use **Open** to go to a record. This prototype shows the immediate neighborhood using accessible links. It does not implement the full Cytoscape map.
4. Open **Media coverage** and expand a row. Compare book chapters with recording offsets, episode cuts, comic pages, film scenes and music credits. The rows show editorial examples, not a scan of the viewer’s library.
5. Member downloads contain text, credits, sources and relationships only. No images, asset links, prompts or costs are included. [Coverage and artwork guidance](coverage-and-artwork.md) explains the boundaries.

## Staff preview

The separate staff entry point includes aggregate demand thresholds, local chapter triage, the artwork queue, illustration budget, source and rights checks, independent approval simulation, a text-only release inspector and session log. Both previews share the same initial fixtures and export serializer. Changes stay in the active tab. This offline demonstration provides no live authentication or administrative access. Production must authorize staff server-side on each action, separately from subscription status or community reputation.

Run `node engineering/design/mockups/worlds-social/check.mjs` from Library to compare this fixture with MediaType and check both directions of every link.

## Try assisted alignment

Open Connect Library and select Ravi. Enable local World AI and authorize the preview server. Apply or restore suggested labels, confirm the opening passage to switch media and try another recording. Preview a separate contribution. No real media plays. Staff can open Local findings to compare equivalent and mismatched reports, or Demand to change the generation threshold. The numbers are synthetic. See [the sync and demand walkthrough](alignment-and-demand.md).

## Try the Canterbury

1. From The Expanse, open Ships and choose Canterbury. Follow a character and return through their crew relationship. Choose The Expanse in the breadcrumb to explore the novel and pilot.
2. As Mira, edit a crew role or add a member, cite a section and preview the proposal. Open the submitted item under My contributions. Try the two seeded review examples for an ambiguous job title and a television reference applied to the novel.
3. In the review pane switch to Owen and support the edit. Switch to Leah for a second vote and simulate the waiting period. Check History and Crew. Alternatively request evidence and switch to the author to revise the reference.
4. Use Leah to download sample JSON or Ravi to simulate a server connection. A newly approved contributor can download too. Use You on a phone for the menu and theme switch.

The preview uses in-memory fixtures, invented personas, independent votes and a simulated release clock. Reloading resets the session. It does not verify evidence, cryptographically sign releases, authorize real servers, or produce import-ready data. The sample JSON is for inspection only.

## Ownership

Keep the hosted app inside Social, with Library owning the portable format and local experience and ID handling sign-in and eligibility. This design fixture accompanies Library’s plans. It is not a new runtime. A future gateway for provider credentials, licensing, quotas and caching is a [separate decision](../../../handoffs/library-services-provider-access.md).
