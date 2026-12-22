# One film, many stories · World scope and continuity

**Design proposal before M8B** · [Foundation decisions](world-foundations.md) · [Connected artwork study](../design/mockups/world-foundations.html) · [Library walkthrough](../design/mockups/world-scope.html) · [Enrichment and shared entry types](world-drafts-m8a.md#shared-world-model) · [World Builder](universe-detail-and-phone-companion.md) · [Verification](#verification)

## Product walkthrough

A **World** is a guide. A **continuity** is a version of the story in which particular facts hold. A **setting** is a place or period inside that version. A **franchise** helps find related works. These are four different questions. Most people should never need to choose among them.

The existing plan already permits one title, an enabled collection or a verified setting as an anchor. Keep **Explore world** on a title, **Collections → Worlds** for discovery and **Build world** in the authorized editor. One bookmark can start a useful guide. Credits alone never mass-create guides. No minimum title count, public ID, subscription or AI is required. These examples propose what readers see. The [offline study](../design/mockups/world-scope.html) uses illustrative holdings and already visible sample facts. It simulates no real playback, rights or inference.

### 1. A film based on real events · S1, S3, S5

Open [Ferrari](../design/mockups/world-scope.html#ferrari). With one movie, show **In this film** by default. Who is Enzo, who plays him, which race is this? The film, Enzo Ferrari, the portrayal, Adam Driver, the business and a particular car must all be distinguishable. “Ferrari” alone cannot identify any of them. A vehicle design is distinct from an individual chassis.

Offer **Historical context** only where separately sourced information exists. A recurring race and one running of it also have different identities. The distributor describes the 1957 Mille Miglia. A Le Mans reference in a driver's biography can be useful context without establishing a scene, a particular race year or two drivers competing together. An interview and a fictionalized conversation require different treatment. A second documentary can reference the same real person without inheriting dialogue, motives or timestamps.

**Pass when** someone owning just the movie can use the guide. Opening a related biography never adds a scene to the movie or writes a claim about the historical person from scripted dialogue.

### 2. A standalone story that gains an adaptation · S1–S3, S6

Open [The Shawshank Redemption](../design/mockups/world-scope.html#shawshank). At first there is one film, a small guide and no version picker. Find Andy and Red, their connection, and the prison. Keep the fictional prison separate from a real filming location. A person page can show Morgan Freeman’s credit without equating him to Red.

Now add *Different Seasons*. If the specific novella is identified and the adaptation link reviewed, show **Other versions → Rita Hayworth and Shawshank Redemption**. Compare Red in the two versions. The written character has no movie cast or film timecode. The anthology is a container. It confers neither the prison setting nor its cast on the other stories. A new edition of the same novella adds a way to read, while a dramatization requires evaluation as a distinct work.

**Pass when** the original guide, URL, notes and playback positions survive. The novella can be opened independently. A shared author, publisher, prison name or anthology never binds every work into a Stephen King continuity.

### 3. One brand with several story histories · S1–S5

[Open Marvel](../design/mockups/world-scope.html#marvel) from a movie. Start in the version that belongs to that movie. From the broader World, offer **All versions** with clearly labeled results and a way to narrow them. No combined biography, universal character count or interleaved chronology. Collapse the selector when only one version is visible. A reader can pin a preferred starting version for this guide. A direct title always wins.

| Reader choice | What they see | What remains separate |
|---|---|---|
| Marvel Cinematic Universe | Relevant films and television episodes, with the applicable portrayals | Comic issue history and unrelated screen versions |
| Comics · Main | Verified runs, issues and appearances in that history | A second comics continuity, even if it uses the same names |
| Comics · Ultimate, original run | The applicable publication run and versions of characters | Other lines marketed as Ultimate. Match by verified lineage, never by the marketing label |
| Other screen stories | Each verified film or animation history as its own choice | The animation technique or live-action format cannot decide membership |

“Spider-Man” can be a mantle. Peter Parker and Miles Morales can each hold it. Two Peters can be counterparts, and one Peter can have multiple performers. Search by the name or mantle, then show who, which story and which title supports the match. A generic concept page may list versions without becoming another person. Even an official-looking Earth number is a source-qualified label. Never equate two histories because a number matches.

**Pass when** switching versions changes appearances, credits, sources, relationships and spoiler boundaries together. Choosing **All versions** gives comparison and navigation only. A comics entry cannot silently acquire a film actor.

### 4. Crossovers, places and branches · S2–S5

Use [the crossover case](../design/mockups/world-scope.html#crossover) to test *Spider-Man: No Way Home*. It can be one owned movie while people from different histories appear together. One visit does not import a visitor’s entire home history. Keep the host work, the visitor’s identity, the encounter and its reveal separate. Hide the visitor, the existence of a surprise and even the count until allowed.

Changing planets, cities or countries generally changes **where**, not **which history**. A journey from Earth to Mars changes place. Parallel New Yorks may need counterpart places. A portal can connect two settings inside one continuity or connect separate continuities. Demand evidence for which occurred. A flashback changes the point in story time. Neither a flashback nor time travel proves a branch.

**Pass when** the movie counts once. An exposed scene can connect visitors without joining their biographies. Rewinding restores the previous visibility, including in search, the map and Companion.

### 5. A shared story told across media · S1–S6

The reverse case matters just as much. [The High Republic](../design/mockups/world-scope.html#republic) can bring novels and comics together around one publishing era. A reader can follow an evidenced connection across formats. A title’s place in the same initiative never proves a particular character appeared. Publication order, recommended order, story chronology and the reader’s own progress remain separate.

**Pass when** a reader can move from a book to a comic with an explicit link, keep each position and see no future information. A reader with just one of them still gets a useful guide. No purchase prompt or fabricated ownership.

### 6. Keep the editor simple · S4–S6

Use the existing library’s Lookup policy. No new global AI choice. At creation default to **This title only**. Offer **Connect to an existing World** if there is a supported candidate. The editor sees the title, target version, evidence and consequences. Typical choices are **Same story history**, **Another version**, **Related subject only** and **Keep separate**. A crossover belongs on the affected appearance, never on a blanket merge. Advanced editing handles split points, alternate accounts and corrected mappings.

**Pass when** accepting an adaptation adds a link and zero imported facts. Editors can undo it without losing title notes. Unresolved cases remain useful standalone and do not block ingestion. Readers see none of this machinery.

## Technical design

### S1 · Keep the guide independent of identity (WP6–7, WP13)

Use a graph of explicit links. A strict franchise → medium → universe → title tree fails for anthologies, crossovers and factual subjects.

| Record | Scope and invariant |
|---|---|
| Guide | Stable local ID, anchor, audience, curated memberships and preferred view. Several guides can reference one work. A guide never owns all underlying identities |
| Story context | Immutable ID for a supported continuity or isolated work account. A shared historical subject index holds sourced references, never a universal “real life” timeline |
| Work, part, rendition | Work ID, optional episode, story, issue or segment ID, edition, cut or recording. Parts can override a container's context. Ownership attaches to the actual asset |
| Membership | Guide, work or part, context, purpose, evidence, provenance, revision, approval. Allow multiple explicit contexts. Require a primary view or ask when ambiguous |
| Entry | Reuse the [seven editor kinds](world-drafts-m8a.md#shared-world-model) for story entries. Reference existing person, work, credit and external authority IDs for real entities. A contextual label such as People never creates a duplicate character or a new global kind |
| Appearance | Scoped participant, work or part, story context, optional portrayal and reveal. Distinguish mentioned, depicted, credited and physically present |
| Claim | Typed endpoints or value, assertion domain, applicable context, works, validity, perspective, evidence, source revision, local overrides and spoiler gates. Source and target may have different origins only under an approved bridge |
| Placement | A reviewed evidence anchor in one edition or recording. Moving a fact between guides never moves this anchor |

Deduplicate tiles by guide ID and owned counts by distinct accessible work in the selected scope. A crossover listed in two contexts contributes once to the aggregate. Count variants separately only under a clearly labeled version view. An authorized historical figure can appear in several guides without creating several person records.

### S2 · Decide what is shared (WP10, WP13)

| Evidence | Proposed operation | Inheritance |
|---|---|---|
| Verified unaltered reading, translation or reissue | Link rendition to work | Applicable approved story claims only. No positions, performance, translation-specific wording or omitted scenes |
| Sequel, prequel, companion story or spin-off with explicit shared continuity | Add work membership | Reuse independently resolved identities. No automatic appearance, current role or reveal |
| Adaptation, remake, retelling, alternate history or reboot | Separate account, link works and reviewed counterparts | No fact copying |
| Crossover, dream or story within a story | Scope the encounter or embedded part. Distinguish a dream from a visit | Only the reviewed depiction, with its own reveal |
| Edited cut, adaptation of part, radio play or conflicting ending | Preserve a common work where justified, scope changed segments to variant accounts. Split materially different retellings | Share only verified common material |
| Same subject, author, place, studio, label, actor, name or genre | Candidate or contextual navigation | No story inheritance |
| Uncertain or conflicting classification | Preserve local title account and queue one comparison | No implicit union, model retry or paid request |

For a genuine divergence, record a **reviewed boundary** with source and target contexts, a specific event and explicit shared claims or a frozen manifest revision. Branches may have several influences. Prevent cyclic inheritance. Prefer references to approved common evidence over copying every ancestor claim. Missing boundary means no inheritance. A shared past can refer to one pre-split participant. After divergence use branch-specific versions for differing states. A retcon can supersede an earlier interpretation while preserving source, revision and the original publication view. A fan reading or disputed claim stays attributed. A rights holder's canon policy applies within its own namespace and version.

### S3 · Distinguish actors, versions and roles (WP10, WP13)

- **Same person, new portrayal** uses one person reference and separate credit records. Recasting alone never splits a character. Playing two roles never merges the characters.
- **Counterpart** connects two scoped individuals. It is symmetric for display but never transitive identity. **Holds mantle** has a role, period and supporting work. An alias is for a specific identity and scope. Expose a secret identity only after its own reveal.
- **Real subject** links a portrayal to an authority record. Mark a claim as production credit, in-story depiction, historical account or interpretation. Never promote dramatization to biography. A reported claim from an interview can remain disputed without erasing the original account.
- **Place** uses separate setting and production-location predicates. Containment and coordinates are scoped and time-aware. A real city can be a reference for a fictional setting, with no cross-version residents. Use separate fictional and real maps.
- **Travel versus counterpart** requires an explicit decision. A verified visitor keeps an origin identity and gains an appearance in the host. A newly invented alternate version gets a new identity. A reference, archive clip or logo alone establishes neither.

### S4 · Eligibility and resolution (WP12–14, M8.1–8)

1. Resolve actor, profile, audience, permitted libraries and source grants before collecting candidates. Resolve selected asset → edition → work → part. Prefer exact part mappings and approved redirects, then compatible authority IDs with namespace and scope. Treat brand, series and model resemblance as suggestions only.
2. Select explicit title context, then a validated profile preference for that guide, then a sole eligible choice. Otherwise show labeled choices. Never pick the largest universe by default. If no reliable mapping exists use the isolated title. A generic entry may offer links without exposing a restricted target.
3. Intersect applicable claims with allowed contexts, works, rights, local locks, domain, effective story interval and safe reveal state. Construct reverse edges, search hits, counts, imagery, recommended links and Companion answers **after** filtering. A bridging edge grants no access to adjacent facts. No transitive expansion from a shared person, mantle, setting or encounter.
4. Keep M8A’s [single-context request](../../src/MediaEngine.Application/Enrichment/WorldDrafts/DraftContract.cs) bounded. A packet contains one approved gap set in one work, edition and context. No entire franchise prompt. A model cannot choose canon, create a bridge, infer historical truth, publish or authorize another call. A multiverse case becomes an editor decision. A household profile can browse with AI off.
5. On save revalidate revision, source rights, context, audience and eligibility. Apply mapping and inverse navigation atomically. A scope change invalidates open previews and scheduled grants. Reapproval is required for a wider request. Preserve M6 payer isolation and spend ceilings, M7 spoiler limits and independent opt-ins for downloads and contributions.

### S5 · Keep time and knowledge independent (WP10, WP24, M7)

Record four separate dimensions. Story time determines when a role held. Publication order determines what a release originally said. Audience reveal controls disclosure inside each work. Recording time or page location belongs to one rendition. A prequel can reveal a sequel spoiler. Completing a comic never silently completes a film. A reveal from another title may count only under an explicit approved equivalence and profile policy. Unknown progress or uncertain timing yields the safe introduction only. Suppress even a selector, result count or “hidden visitor” label if it would leak a surprise.

Key projections by access revision, profile, guide, version, part, edition, source revision, spoiler policy and visible progress boundary. Invalidate on rewind, profile change, corrected mapping, revoked rights or removed access. No stale cross-profile autocomplete, cached thumbnails, aggregates or snippets.

### S6 · Grow and recover without breaking old links (WP7, WP13, M8.5–7)

Keep a single-title guide's ID when expanding it. If two guides already exist, link their contexts and offer comparison first. Consolidation requires a preview, explicit editor approval and durable redirects. Preserve private notes, dismissals, locks, authorship, placement IDs and revision history in their own scope. Never widen the audience. Do not merge two owners' Worlds. When a title leaves, remove access and refresh counts. Retain entitled local notes under existing retention policy. Restore links on reimport only after verified identity.

Backfill legacy records as title-scoped when safe. Treat ambiguous existing universe associations as unresolved candidates. Never reinterpret every row under one franchise ID as a single continuity. Provide a dry-run report of additions, unchanged facts, conflicts and detached placements. Undo a bridge independently of subsequent work, require review for affected dependent links, and never discard original evidence.

## Wider media cases

| Example | Same mechanism | Additional guard |
|---|---|---|
| Episodic TV anthology | Episode-scoped work or part within the show | Common host, cast or title sequence conveys no shared plot |
| Crossover episode in two series | One work, two curated memberships, explicit encounter | No series-wide merge or double ownership |
| Comic volume collecting multiple runs | Map the contained issues and stories individually | Issue #1 needs run and publisher identity. A cover variant alone creates no new story |
| Novel, unabridged reading and dramatized audio | Verify shared text first, map the drama separately | Narrator, actor and character differ. No inherited timecodes |
| Documentary, sports replay and biopic | Link the same independently identified event and real subjects | Distinguish event edition, footage, retrospective account, dramatization and claims of motive |
| Music album, soundtrack, concert film and stage cast recording | Link compositions, performances, credits and the relevant production | A song in a film grants no appearance by the performer. Separate playback and attribution |
| Podcast, lecture series and nonfiction course | Scope episodes, speakers, cases and concepts to sources | Keep differing opinions attributed. A shared topic never turns every lecture into one account |
| Myth cycles, oral histories and competing translations | Link versions of an account with documented sources | No single default “true” telling. Keep interpretation, translation and tradition distinct |
| Interactive or branching stories | Reuse a verified branch and reveal model if an adapter ever exists | No game support implied. Never expose unchosen paths by default |
| Personal thematic collection | Curated links among unrelated works | Collection membership conveys no shared lore, profile access, publication or external inference rights |

## Verification

These are proposed integration tests. The offline study demonstrates screen behavior only.

| Case | Must observe |
|---|---|
| S1 · One film, no IDs, AI off | One enabled guide, no artificial series, no empty version selector. A second guide can refer to the work without duplicate ownership |
| S2 · Grow Shawshank and detach novella | Stable movie URL, one adaptation link, no imported film credit or timestamp in the text, sibling stories untouched, reversible detach |
| S3 · Ferrari homonyms | Person, brand, portrayal, movie, vehicle and race edition remain distinct. A biography cannot manufacture a scene |
| S3 · Two Peters and Miles | Exact-name search returns scoped choices. Switching from MCU to comics removes screen credits. Sharing a mantle never merges identities |
| S4 · Crossover and split | A visitor is one person with two contexts, a counterpart is separate, one film counts once. A post-split death cannot propagate. Reject cycles and stale decisions |
| S4 · Cross-media positive case | Verify one shared character across two authorized formats. No third appearance from the same campaign alone. Isolation across libraries and profiles survives a cache hit |
| S5 · Spoiler challenge | Compare before, after, rewind, unknown progress and restricted profile. No leaked names, counts, auto-complete, artwork or Companion hints. No transferred timing |
| S6 · Recovery | Reimport a corrected ID, undo consolidation and restart with missing media. Preserve annotations, redirects and independent citations. No orphaned or silently reassigned bookmarks |
| M8 · Billing and privacy | Different version or owner invalidates a pending grant. Zero cross-version input, automatic backfill, paid retry, upload or model download |

## Reference cases

Official descriptions inform the examples. The proposed relationships, UI, holdings and visibility rules are Library design choices. These links do not grant extraction or redistribution rights.

- [NEON · Ferrari](https://www.neonrated.com/film/ferrari) identifies the film, year, principal cast and Mille Miglia. The Le Mans illustration is the separate historical question in the [World Builder walkthrough](universe-detail-and-phone-companion.md).
- [Stephen King · Film](https://stephenking.com/works/movie/shawshank-redemption.html) and [novella](https://stephenking.com/works/novella/rita-hayworth-and-shawshank-redemption.html) distinguish screen credits and the component of *Different Seasons*.
- [Sony · No Way Home](https://www.sonypictures.com/movies/spidermannowayhome) and [Into the Spider-Verse](https://www.sonypictures.com/movies/spidermanintothespiderverse) give examples of encounters across realities. [Marvel’s Spider-Man reading list](https://share.marvel.com/comics/discover/1130/start-here-spider-man) includes different leads and publication runs. [Marvel’s Captain America list](https://share.marvel.com/comics/discover/2376/captain-americas-of-the-multiverse) illustrates shared mantles.
- [Star Wars · The High Republic](https://www.starwars.com/news/what-is-star-wars-the-high-republic) describes stories across formats in a shared initiative.

## Completion summary

A single title can stand alone forever. A larger guide can bring related accounts together without combining their facts. Make the simple path automatic only where evidence supports it. Reserve version decisions for genuine ambiguity. Agree the membership, identity and reveal rules before M8B. No production or World Builder implementation is included.
