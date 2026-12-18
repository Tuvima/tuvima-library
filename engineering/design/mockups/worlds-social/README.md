# Worlds community preview

An offline React mockup of a signed-in Worlds community inside Tuvima Social. [Product walkthrough](../../../handoffs/world-social-app.md) · [Review policy](../../../handoffs/world-community-review.md)

## Open the preview

From the Library repository root with a sibling Social checkout and its web dependencies installed, run `node engineering/design/mockups/worlds-social/build.cjs`. Optional arguments are the Social web directory and output HTML path. Open `.tmp/worlds/Worlds.html` in a browser. Keep the compiled file local because it embeds Social assets and styles. Only the reference links intentionally open external sites.

The generator uses Social’s React runtime, icons, Wordmark, design tokens, global styles, theme, strip styles, fonts and logo. The local frame mirrors the community layout with preview controls in place of live account menus. It does not start Next.js or call Social, ID or Library. The wide ship illustration is original generated concept art. Character initials stand in for unavailable portraits.

## Try the Canterbury

1. Start on the ship. Follow a character and return through their crew relationship. Choose The Expanse in the breadcrumb to explore the novel and pilot.
2. As Mira, edit a crew role or add a member, cite a section and preview the proposal. Open the submitted item under My contributions. Try the two seeded review examples for an ambiguous job title and a television reference applied to the novel.
3. In the review pane switch to Owen and support the edit. Switch to Leah for a second vote and simulate the waiting period. Check History and Crew. Alternatively request evidence and switch to the author to revise the reference.
4. Use Leah to download sample JSON or Ravi to simulate a server connection. A newly approved contributor can download too. Use You on a phone for the menu and theme switch.

The preview uses in-memory fixtures, invented personas, independent votes and a simulated release clock. Reloading resets the session. It does not verify evidence, cryptographically sign releases, authorize real servers, or produce import-ready data. The sample JSON is for inspection only.

## Ownership

Keep the hosted app inside Social, with Library owning the portable format and local experience and ID handling sign-in and eligibility. This design fixture accompanies Library’s plans. It is not a new runtime. A future gateway for provider credentials, licensing, quotas and caching is a [separate decision](../../../handoffs/library-services-provider-access.md).
