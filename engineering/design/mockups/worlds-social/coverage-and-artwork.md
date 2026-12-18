# World discovery, coverage and illustration decisions

Proposal accompanying the [Social prototype](README.md). Examples show approved and missing records side by side. No model runs, publication or subscription charges occur in the preview.

## What a member would experience

1. **Find a World (D1).** Search for The Expanse, filter by a medium or follow the featured World. Browse its characters, organizations, ships and places. Open the Canterbury directly or follow a named relationship from Naomi. Following Star Helix → Joe Miller → Julie Mao → Scopuli → Canterbury should reach the identical ship and editable crew.
2. **See what is known (D2).** On Media coverage, expand the audiobook. A known chapter can suggest where to listen while the precise point remains unverified. Compare Holden’s assignments in the novel and TV pilot. The same role never silently migrates across versions. Local-only videos and inapplicable media never appear as missing community work.
3. **Recognize the subject (D3).** TV viewers see a verified, permitted in-character still when one exists. A photo of Steven Strait belongs to the performer credit. A reader may explicitly choose that familiar face with its label. Respect a personal override. Preserve the character name and initials without images. Artwork never supplies story evidence.
4. **Consider an illustration (D4).** Only an authorized Tuvima administrator can review a suggested Tuvima+ image brief, see unsupported details, examine a budget and decline. If evidence does not support a face, prefer a silhouette, setting or placeholder. Generating art stays optional. Viewing, importing and editing ordinary metadata remain free of image generation charges.

**Pass when** all routes share a single ship identity, a changed crew role updates both directions, a missing anchor never launches playback, and a generic actor photo cannot silently become a character still. A rejected or unavailable image leaves a usable page. Switching artwork cannot start a paid job.

## Engineering and review

### D1 — Shared identity

Use stable World, continuity, work, edition and entity IDs. Keep typed relationships once with inverse labels, qualifiers, source revisions, review state, story scope and reveal point. Render directories, focused maps and profiles from the same permission-filtered records. The sample map uses links for touch, keyboard and history. Do not leak restricted or future facts through search, biographies, thumbnails or reverse links.

### D2 — Coverage contracts

Use [Library MediaType](../../../../src/MediaEngine.Domain/Enums/MediaType.cs) as the checklist. Distinguish work-level information, eligible identity and credits, scoped claims, verified positions and image rights. Evaluate each independently per release. Mark unknown, disputed, not applicable and private separately. The prototype illustrates these states with fixtures. Production should derive them from evidence and scope. Never treat missing art as a missing story.

| Media | Identity and attribution | Optional exact locator |
|---|---|---|
| Books | Work, edition, author and chapter | Edition-specific passage or page |
| Audiobooks | Work, recording, narrator and language | Track and time offset |
| TV | Show, episode, cut and role credit | Episode scene range |
| Movies | Film, cut and cast | Scene range |
| Comics | Run, issue, edition, writer and artist | Page and optional panel |
| Music | Album, recording, track and credited people | Track offset, separate evidence for scene use |
| Videos | Local asset, creator and chapter | Local time only |

Keep unknown types unclassified until resolved. A book and audiobook can share approved narrative facts. Recordings retain separate positions. A companion only reveals verified cues on the matching edition. Use the same schema for single films and broad fictional settings. Run check.mjs when media types change.

### D3 — Rights and attribution

Store the depicted subject separately from cast identity and source. Classify performer headshot, verified portrayal, fan illustration, generated interpretation and personal override. Record origin, identity evidence, adaptation, creator, permission evidence and allowed operations separately for local display, website, model input, commercial delivery, caching and portable distribution. Require independent confirmation of depiction and use rights. Unknown permissions block that operation. A fan upload, image search match or cast credit alone cannot establish both. Keep a local-only image out of cloud prompts and releases.

Generation cannot guarantee clearance of character designs, likenesses or underlying material. Before operating a catalog, obtain a qualified review of intended uses and provider terms. For US context see the [Copyright Office reports on digital replicas and copyrightability](https://www.copyright.gov/ai/) and the applicable [provider agreement](https://openai.com/policies/services-agreement/). Preserve removal and appeal routes. Disable affected deliveries, purge controlled copies and issue replacement manifests. Do not promise recall of offline exports.

### D4 — Bounded illustration trial

Ship a staff workflow alongside each member feature. Keep administrative tools and rates out of the member application. Require independent staff authorization at every administrative endpoint. Review queues, approval history, budget controls and revocation stay private. A contributor JSON release is always text only. Exclude all image bytes, URLs, identifiers, paths, prompts and delivery credentials. Production must validate every exported field. Privately resolve permitted artwork separately at display time.

1. Check the [minimum audience](alignment-and-demand.md) before queuing or retrying any illustration. Below threshold publish approved text without artwork. Start with places, generic objects and ships. Require approved visual facts for a specific continuity and point in the story. Record the source and confidence for every material detail. Flag contradictions. Do not infer identity traits, dress, markings, ethnicity or rank from a name, performer or neighboring adaptation. Request evidence or choose a less specific composition.
2. Build a short text-only brief from cleared structured fields. Exclude actor names, quotations, private images, fanart references, logos and prompts from contributors. Retain a stable editorial style and a negative list. Never silently attach copyrighted reference assets.
3. Deduplicate by subject, continuity, approved visual facts, rights version, art direction and model version. Reserve spend before dispatch. Use one draft and at most one authorized retry. Stop at the shared monthly cap. Never regenerate on a page view, another household import, unrelated vote or routine metadata change. Require a new decision if the appearance or rights change.
4. Check the actual output for unsupported details, misleading resemblance, copied design, symbols and spoilers. Require separate story and rights review. Label accepted art as an interpretation and retain its provenance. Store one approved master and serve bounded renditions where authorized. Generated artwork is never proof for subsequent claims.
5. The [example rate card](https://developers.openai.com/api/docs/models/gpt-image-2.5-sunburst) uses $5 per million text input and $30 per million image output tokens. Assuming 250 input and 2,000 output tokens, each attempt costs $0.06125. At two attempts per subject, 100 initial subjects cost $12.25. Ten new or replaced subjects each month cost about $1.23 monthly. Year one totals $26.95 before storage, delivery, human review and other charges. Usage varies. Measure actual spend per approved illustration before any rollout.

## Completion summary

The website supports discovery even without art. The records explain which relationships belong to each version and where evidence is incomplete. A shared illustration can fill an approved gap once, with explicit review and a spending limit.
