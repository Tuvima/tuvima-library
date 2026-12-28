# World Builder, collections and the phone companion

v19 · [Three workstreams and their handoffs](#three-workstreams-and-their-handoffs) · Local adaptation baseline through #1751

**Start with a question someone would ask while watching, reading or listening.** Who is this? Where did we meet them? Why does this place matter? How did these two end up on opposite sides? Use the credits and relationships already in the library for the first answer. Use bookmarks to take someone back to the evidence. Let a guide author connect those moments into a story.

## Product walkthrough

### Follow one correction across three workstreams

1. **Local World Builder (journeys 1–4, WP1–14, WP21–22, WP24, WP27).** Correct a Canterbury crew role at home. Open the ship on a phone and check what this profile may see. The correction stays local, even if the server subscribes.
2. **Worlds in Social (journey 5, WP15–19, WP22, WP25).** Choose to propose a public version. Preview exactly what will leave Library. If reviewers accept a qualifying correction, earn three manual choices. A member can also submit on the web without running a server.
3. **Tuvima+ distribution (journey 6, WP17–20, WP23, WP26).** Another household can receive the approved correction automatically. Its existing edits survive. A guest can see the permitted result without joining Social. Neither household has to turn on AI.

The first journey can run offline. Community publishing and automatic delivery are planned separately. The [shared acceptance example](#cross-workstream-acceptance) checks that manual and automatic delivery agree.

### What works locally through [#1751](https://github.com/Tuvima/tuvima-library/pull/1751)

This closes the local adaptation and Companion work. The examples below separate a private correction, a personal bookmark and a reviewed passage. Each has its own lifetime. None publishes anything. Ordinary collections, provider metadata, playback controls and resume points keep their existing behavior.

1. **Build a private guide (WP3, WP7, WP10, WP21–22).** As a server administrator with metadata access, pick the owned source for *The Expanse*. Add the Canterbury and a crew member, cite the assignment and set when it becomes visible. Open either end to see the same connection. Correct or undo it and reopen the guide. Other profiles should see none of this private history. Local illustrations, merge and separate, and bounded path search are covered in [the editor record](world-builder-m8b.md#checkpoint-a-implementation).
2. **Switch formats (WP27).** Add *Leviathan Wakes* in EPUB and audio in either order. At a checked sentence, switch both ways using the saved match. When only a chapter is known, keep that distinction visible. Replacing the recording must invalidate the old timing. Speech is optional and checked locations remain useful offline.
3. **Connect personal moments (WP4–5, WP8, WP27).** Follow the audiobook on the same profile. Find “Canterbury” or request suggestions, preview a checked sentence and save a timed bookmark. Link an episode bookmark to it and compare versions. Unlinking keeps both marks. A mention alone establishes neither an appearance nor a World fact. [Story bookmark behavior](world-builder-m8b.md#personal-story-bookmarks-in-companion)
4. **Compare a scene (WP5, WP8, WP24, WP27).** On an episode or film with indexed subtitles, choose **Edit → Bookmarks → Compare with a book** and an owned EPUB. Play the scene, correct the passage if needed and choose **Keep match**. Under the same administrator profile, follow that file on the phone and choose **Compare with the book → Reveal kept passage** within 45 seconds of the cue. Rewind or leave the window to clear it. Pending, related-only, rejected, conflicting or stale links must never reveal a passage. This temporary preview leaves progress and bookmarks alone. [Review and playback guide](../../tools/Compare-Adaptation.md)

### What comes later

5. **Contribute one correction (WP15–16, WP19, WP22, WP25).** A member will preview the public Canterbury assignment, its source and attribution before submitting it. Another reviewer can request changes or approve under community rules. A qualifying acceptance earns three choices once, even on retry. Choosing Tolkien leaves two. Updating Tolkien later costs nothing.
6. **Receive reviewed Worlds automatically (WP17–20, WP23, WP26).** A server owner with Tuvima+ will enable daily updates. A guest with access to the episode can benefit without paying or contributing. With AI off, a correction should arrive without sending the household catalogue or overwriting a local edit. When eligibility ends, permitted downloads and private work remain usable.

**How to read this plan.** The [implementation record](#implementation-record-and-handoffs) distinguishes merged features from future acceptance criteria. A1–A5 and the numbered designs below describe the target experience. Free access defines the product policy, even for capabilities that still need implementation.

### Target experience and access policy

**Reading & Listening Sync is a core Library feature.** A reader with both editions can find their place offline without an account, a shared World or Tuvima+. Library prepares a local map as editions arrive and reuses verified locations for switches, bookmarks and companion links. Speech processing starts off. With permission, Library checks short excerpts to fill gaps when playback allows (change 27). Tuvima+ automates delivery and matching of curated community records.

**A1. Build or bring your own World (WP7–9, WP21–24).** With no account or subscription, create the Canterbury, edit the crew, optionally generate suggestions locally or import an existing World file. Local AI is off by default. Repeat offline with installed resources. Nothing about watching, saving a bookmark or making a correction publishes it.

**A2. Choose what to share (WP8, WP15–16, WP25).** Save a personal note at a scene. Share a separate bookmark with a friend, or choose **Submit to Worlds**, preview the public placement and attribution, and confirm as a Worlds member with a Tuvima ID and Social persona. Only the last action starts community review. A qualifying accepted correction to *The Expanse* earns three manual World choices. Choose Tolkien first, then any two other published Worlds, including *The Expanse* if desired. Nothing is selected for you. At zero balance, all three selections still get free manual updates forever. Another acceptance adds three more. Unused choices have no cap or expiry.

**A3. Follow the story (WP4–5, WP8, WP10, WP27).** Open **Tuvima Lens** on pause or by request. Move from **Quick view** to **Explore this moment** to **Explore the World**. On Beacon, choose the playing session and browse without moving the player. A verified episode cue can lead to a corresponding book passage. A different cut with no verified location still offers safe context without a jump. Hide World bookmarks and leave your own marker at the same time visible.

**A4. Control spoilers (WP4–5, WP8, WP10).** A child starts in **Strict**, seeing only what this work has established so far. An adult starts in **Balanced**, which can also recall what this profile already encountered in related works. Finishing the novel never unlocks unseen changes in the TV adaptation. **Unrestricted** shows all authorized information. Reveal one hidden detail without changing the profile setting.

**A5. Let a server do the work later (WP17–20, WP23, WP26).** After launch, a server owner can enable Tuvima+ updates for selected libraries. Authorized users and guests benefit without buying anything themselves. Add a title or bring an existing collection up to date with AI off. Library finds matches locally. See the last update, pause a World or choose **Update now**. No choices are spent. On cancellation, automatic updates continue through eligible grace, then stop. Keep permitted downloads, edits and manual selections.

**Acceptance for these five journeys.** Demonstrate offline import, a three-choice award applied once, four independently visible bookmarks at one position, a blocked jump on an uncertain edition, one private reveal and a daily update without an inventory upload. Run hosted examples against fixtures only until launch. The numbered examples below retain their existing work-package references.

| Target capabilities | Local access policy | Later with Tuvima+ |
|---|---|---|
| Open media, search, view ordinary cast and creator credits, edit title metadata, use collections, play or read | Available as today | Unchanged |
| Personal, Shared and Library bookmarks | Free with applicable permissions | Same. Approved World bookmarks travel with the World at no extra cost |
| Explore, Family tree, World map, stories and the companion | Use local records and manually imported contributor snapshots | Automatically match reviewed details and keep them current |
| Edit, compare editions, save for yourself or your household, and exchange eligible local files | Available with local permissions | Same editor plus hosted distribution and synchronization |
| AI assistance | Optional local generation or your chosen connection | Also optional. Automatic distribution works with all AI disabled |

A reader can build the Canterbury by hand, add a bookmark and use it on a phone without connecting to Tuvima. A subscriber can open a prepared crew list and a suggested event first, then correct it or add their own context. Neither path requires a personal AI key. A downloaded event becomes a live cue only after verifying its location in that edition.

**Decision basis.** This revises the v8 WP19–20 handoff against the v17 baseline. [Library Services P3](https://github.com/Tuvima/tuvima-library-services/blob/main/provider-access.md#p3--world-distribution-and-sharing-changes-4-15-and-2943), [DEC-501–502 and DEC-504–520](https://github.com/Tuvima/tuvima-arch/blob/main/docs/product/decisions/decision-register.md) and the [PROVIDERS-01 history](https://github.com/Tuvima/tuvima-arch/blob/main/docs/product/delivery/decision-sessions/PROVIDERS-01.md) govern. Follow the register’s linked ADRs for 6A–7H. These decisions supersede older mockups, same-World awards, mandatory inference, binary spoiler controls and hosted metadata routing. Commercial jobs, endpoints, credentials and billing stay disabled pending separate launch approval.

| Start here | Review |
|---|---|
| [Owner experience](#18-add-a-title-and-see-where-each-detail-comes-from-wp17-wp20) | Source controls, conflicting edits and withdrawals |
| [Repository responsibilities](#wp17--deliver-one-experience-across-four-repositories-changes-1820) | Library, Social, Services and ID deliverables |
| [Catalog consistency](#wp18--align-independent-installations-at-scale-change-19) | Identity, source lineage and a 10,000-client rehearsal |
| [Source rights](#wp19--decide-what-the-service-may-keep-changes-1920) | What can be stored, shown, exported and removed |
| [Provider boundary](../handoffs/library-services-provider-access.md) | Direct specialist access and separate World delivery |

**Worlds** is a Tuvima Social community with a built-in World Builder app. Start with [the website experience](../handoffs/world-social-app.md). Library retains its independent editor, stories, relationships and phone companion. Tuvima Library Services owns managed distribution of approved Worlds. Local editing and existing file import work without that service.

**World** is the name people see. A World can explain a single movie such as *Ferrari*, a nonfiction course, a personal selection of books or the whole of Tolkien’s legendarium. **World Builder** is the editing experience inside the existing editor. A collection still organizes titles. A World explains their people, events and ideas. A verified fictional universe remains one possible source of evidence behind a World.

A title with only credits should be useful on day one. A single bookmark can add context to one scene. A collection of linked moments can explain a character’s history across an entire series. Each step works independently, with AI off. Ordinary bookmarks, collection membership, progress and playback controls keep working as they do today.

### 1. Get an answer before anyone has made a guide (WP3, WP5, WP10)

In *Ferrari*, “Alfonso de Portago · 00:07:53” tells the viewer very little. If someone asks **Who is de Portago?**, start with “Gabriel Leone plays Alfonso de Portago in this film.” If they ask **How is he connected to Peter Collins?**, the reviewed records support “Both are linked to the 24 Hours of Le Mans.” Offer the two source records and the event. That evidence alone cannot tell us whether they competed together or why the film mentions him here. Keep historical information separate from what the scene establishes. Apply spoiler rules to each answer.

A subtitle match can help find a name or suggest a moment to an editor. Keep the timestamp as a way to revisit the reference. A repeated name alone should never interrupt the viewer. When there is no useful explanation, keep the companion quiet and leave search, cast and credits available.

| What the library has | What someone can do immediately | What would make the answer richer |
|---|---|---|
| Film or episode cast and role text | Find a performer by role, distinguish the performer’s portrait, browse their other owned work | Confirm which character this role represents in this adaptation |
| Author, coauthor, narrator or other credited contributor | Find other books by the author or recordings by this narrator | Connect a specific performance to a character when the recording credits support it |
| Identified character, place, group or event | Follow sourced links to relatives, homes, affiliations and appearances | Explain when a relationship began, changed or ended |
| Matched article or biography | Read an eligible local description or deliberately open a cited external article with a spoiler warning | Write a shorter, sourced introduction appropriate for this part of the story |
| Only a title, chapters or a personal bookmark | Find the chapter, revisit a saved position or start a private guide | Name a local character or event even if no provider knows about it |

**Pass when** a person can look up a role without a Wikidata match, find another work by a credited creator and distinguish a human performer from a character. Removing all guide downloads, AI and network access leaves these local lookups usable. No unconfirmed scene claim appears.

### 2. Use the same idea in the medium you have (WP4, WP5, WP8, WP10)

Choose **About this moment** from the player, reader or an existing bookmark. Lead with a short explanation, the people or places involved and one useful next step. The position appears beside **Revisit**. If there is no matching annotation, offer title-level lookup and **Add to world guide**. Only offer the action to people who can create or edit a guide.

| While using | Question | What a guide can offer |
|---|---|---|
| Movie | “Why does this driver matter?” | A brief introduction at a reviewed scene, the actor credit and a link to an earlier introduction |
| TV episode | “Where did we last see this person?” | The most recent eligible marked appearance, labeled by episode, with a short recap. Distinguish an appearance from a passing reference |
| Ebook | “Who gave them this object?” | A sourced handoff linked to the earlier passage and the object’s history |
| Audiobook | “Did I miss an introduction?” | A short reminder and the earlier chapter and time in this recording. Offer the corresponding passage only when someone has matched it |
| Comic or fixed-page book | “Why is this insignia familiar?” | A page bookmark with a contributor’s explanation and a link to the faction. Avoid claiming a particular panel without a panel marker |

From the current reader or player, explicitly choosing **Revisit** opens the matched position and offers **Return to where I was**. Previewing an explanation or earlier reference leaves progress alone. From the phone, read the explanation and see where to find it without moving the other device. Missing editions leave readable references without a broken jump.

**Pass when** each supported format can supply its own bookmark, the same explanation can serve a matched book and recording, and an unmatched recording never jumps to a guessed time. A first-time viewer can ask for an earlier connection without revealing a later episode.

### 3. Follow a story through several moments (WP3, WP5, WP7, WP8, WP10)

Consider a guide called **Who lived at Bag-End?** The library already links Bilbo and Frodo to the same home. That gives us a useful starting answer. A contributor can build a story from it by marking a passage introducing the home in *The Hobbit*, a later passage in *The Fellowship of the Ring* that explains what changed, and a scene showing how an adaptation presents the home. These are authoring examples. Their exact positions still need review in each copy.

At the first passage, explain why this place matters to Bilbo. At the second, answer **What changed?** and link back to Bilbo’s introduction. Connect a recording of the same passage to the same explanation. Give the adaptation its own explanation when it differs. A reader can open Bag-End, follow either resident, or read the ordered story without opening a graph. The same moment can also belong to a guide about Frodo.

Show **Earlier in this story** in the guide author’s reading order. Show **When it happened** only when there is evidence for the fictional or historical dates. A flashback can be late in a film and early in the character’s life. Keep the order of discovery safe for this viewer. A person reading a novel has not necessarily seen the film or read a different volume.

**Pass when** two or more bookmarks produce an explanation of a change with a source at each step. Editing a shared explanation updates its linked editions. Editing a film-specific difference leaves the book intact. Hidden steps reveal neither their titles nor their number. The story still reads sensibly when one referenced copy is missing.

### 4. Build the world from a bookmark (WP3, WP7, WP8, WP10)

While watching *Ferrari*, open **Bookmarks**, save the moment and optionally add a private note. That completes an ordinary bookmark. Choose **Add to world guide** on that bookmark now or later. Pick an editable guide or create a private collection with the film already selected. In the existing editor, choose an existing person, place or event, or add one. Explain the connection, cite its source, and preview when someone else should see it. A reader does the same at a passage in a book. An audiobook listener can mark a chapter or range.

A bookmark says **where**. A guide entry explains **why it matters**. One moment can introduce multiple people. One person can have many moments across books and films. The full biography and family tree can reveal more than a scene, so a short explanation for that moment has its own spoiler rule. Leave a general article untimed. Editing the article once updates Explore, Family tree, World map and every eligible companion link.

**Local draft.** From a saved bookmark choose a person, place, group, object or event suggested from the title. Pick what the bookmark proves, such as **Appears here**, **Mentioned here**, **Introduced here**, **Relationship changes** or **Background**. Write one sentence answering “What should the viewer understand here?” Save privately or leave a draft to finish later. An editor can also start from an existing character and select bookmarks from several titles at once.

**Develop the story.** In the same editor, choose two entries and a relationship. For a change, record what was true before and what becomes known here. Attach the supporting bookmarks, credit the source and distinguish personal interpretation. Group selected moments into a named story, drag them into reading order and explain how one leads to the next. Reuse an existing moment across stories. Pick another edition to match its location or create a separate adaptation note. Let a contributor correct the link without renaming the provider’s character everywhere.

**Review before sharing.** Preview just before, at and after each reveal. Try another episode or edition, then check what a viewer without access to that title sees. Flag missing sources, unmatched copies, conflicting claims and incomplete drafts with a direct route back to the field. An editor can fix a batch of placements and save once. Private drafts never appear to other viewers.

**Pass when** ordinary bookmarking takes the same steps, an existing bookmark needs no retyping of time or chapter, and a viewer can follow a moment to an entry and back. A private note, picture or reading history never appears in a shared guide by accident. Removing a guide link leaves the bookmark intact.

### 5. Find, improve and share a world (WP7–WP10)

Start with local Wikidata names and relationships. From Collections or a title choose **Browse Tuvima guides**. Preview an authored guide like *A guide to Bag-End*. See the author, sources, version, matching titles, coverage and a spoiler-safe sample. Compare its bookmarks with this edition using the usual bookmark comparison. Choose an eligible manual download or open a file already held. Install a private copy, skip unmatched positions and still read the relevant articles. Follow links between Bilbo, Bag-End and Frodo even when nothing is playing.

Choose **Export** from a story or guide. Default to the current story, with options for selected moments or the whole guide. Show a short list of included titles, explanations, relationships and bookmark positions. Save one file. The recipient opens it, reviews matches and chooses **Add private copy**. A missing title can be matched later. Existing **Export bookmarks** remains available for someone who wants only the positions.

Build on a downloaded guide privately. **Submit to Tuvima** is a separate, deliberate step for people who want to publish a credited, reviewed version. Recipients can review updates, keep their own edits or return to an earlier version. Downloads are optional. Local guides work offline. Shared material follows its distribution and retention terms.

**Pass when** installing preserves local corrections, personal bookmarks and collection order. A second install shows changes or reports an identical copy. Someone without the movie can read permitted general articles without gaining a playable title. Neither importing nor exporting publishes anything.

### 6. Follow the story as it happens (WP4, WP5, WP8–WP10)

On the same profile, choose the active session and a guide. Open **Tuvima Lens** on the phone or the player’s bookmark panel. A confirmed scene bookmark can say who is present, connect them to their actor and explain an event. A full name in a subtitle earns only **Mentioned in dialogue**. An unmarked stretch can show earlier mentions and film credits. In a reader the same guide can introduce a place at a chapter or passage. Select a detail to explore at your own pace, then return to the current moment. The phone never seeks the movie.

**Pass when** pausing freezes the feed, rewinding hides later details, a different cut requires a match, and an unsupported edition keeps general articles available. With AI off and no internet, verified cached guide material works within its access and rights deadlines. No image, label, alert or link gives away an upcoming reveal.

### 7. Open the same page from a title or Collections (WP1, WP2, WP7)

**Collections → Worlds** lists every world the active profile can open, including personal worlds with an enabled guide. Keep a short preview on Discovery and point **See all** to this complete, searchable list. An ordinary series or a collection of films does not become a world simply by having credits. Show one tile per world even when several shelves lead there.

Give each world a wide tile with a distinct color and orbit motif, its name, accessible title count and library or personal label. No cover is required. Open the tile to see the shared detail page. In **Edit**, preview a new name and choose an existing landscape or a local image as a custom background. Apply the edit to the tile and detail page together. Clearing the override restores the default tile and usual detail artwork. A rename preserves links and the default tile design.

On desktop and phone, place **Explore world** and the world’s name beneath the cover, aligned with its right edge. On a phone the link stays with the artwork above the title. For titles with only a landscape backdrop, use the bottom right of the hero above navigation. Keep the galaxy as a supporting symbol and the label visible without hover. This replaces the isolated upper-right button. Show it only when the viewer can open the destination. Use **Explore film series** for a series guide and **Explore collection** for a personal guide. Keep the tile menu and existing bookmarks working.

**Pass when** loading, showing or hiding the link leaves the artwork, title, actions and navigation in exactly the same positions. An absent link leaves no visible placeholder or keyboard stop.

From the title this action opens **Explore**. From Collections the same page starts on **Overview** with the usual collection actions and owned titles. The name and artwork stay stable. **In your library** jumps to that grid. **Details** explains membership, sources and relevant edits. Characters, places, events and linked works each open a page with its own address. Back restores the previous selection, search, filters and scroll position. Keep dialogs for editing.

A viewer looking for *The Two Towers* finds it between *The Fellowship of the Ring* and *The Return of the King*. The trilogy keeps its three numbered volumes. The wider world includes *The Hobbit* and *The Silmarillion* without giving them trilogy numbers. On *The Expanse*, four titles have both reading and listening editions. The page reports 15 titles across 19 editions and lets the viewer choose either format.

**Pass when** the same members and order yield the same sizes, shapes, captions, sorting, filters, format links and counts as Collections. A phone shows three columns for the ordinary grid. A standalone title stays individually accessible. Existing series pages, missing-title preferences, title actions, Shuffle where supported and playback behavior remain intact.

### 8. Understand the guide and its artwork (WP1, WP2, WP3, WP7, WP11)

When someone opens Jim Holden, distinguish a verified image of Holden in the relevant adaptation from a headshot of Steven Strait. Show a generic portrait beside **Played by Steven Strait · TV adaptation**. Let readers explicitly choose that familiar face for the character, an eligible illustration or no adaptation pictures. Selecting the actor opens his credits. Narration alone never assigns a face. If uncertain, show initials. A performer credit or fanart tag alone cannot verify what a picture depicts.

With several portrayals, prefer the one in the current film or episode. Outside that context use the editor’s preferred portrayal or the single unambiguous match. If a choice would be arbitrary, offer the alternatives. Avoid showing a face or credit that reveals a hidden identity. With no confirmed portrait, keep the name readable and let editors see what is missing.


The label tells the viewer whether they are looking at a series, a shared fictional universe or a personal collection. A guide may be available on any of them. Details answers “Why is this here?” with a specific reason such as a series position, a shared setting, a collection rule or a selection by the owner.

Explore starts with one useful connection. From a film, prefer a verified adaptation of a named book, then a character with supported appearances or another documented relationship. From Collections, use the strongest visible connection. **How we know** shows the source. If only media is available, keep the grid and omit empty guide sections. Show “Finding connections” only while work is running.

Use artwork already available to the library. A chosen image takes priority, then dedicated world art, a suitable linked place image, a labeled owned cover and finally a neutral background. Keep the ordinary collection cover treatment when there is no guide. Tolkien can use the landscape attached to Middle-earth. *The Expanse* can use the intact *Leviathan Wakes* cover against a blurred copy. The label opens the source entry. A character without a picture can still be listed by name.

**Pass when** the portrait follows the verified portrayal, a manual choice survives refresh, switching back to automatic works, and a reader can hide adaptation faces. Confirm that entering from another title does not silently change the artwork, an editor’s choice survives refresh and losing an image leaves a readable page. A missing name never exposes a database code in headings, suggestions, spoken labels or answers.

### 9. Build a personal world in the collection editor (WP1, WP3, WP7, WP11)

From a single title choose **Build world**. Start with that title’s credits, descriptions and named entities. A single film needs no invented franchise or extra collection. From a collection use the same editor. Open **Portrayals** to link an adaptation, resolve a character alias, choose a portrait and scope it to this version or the wider World. Preview the change and reset to automatic at any time.

In **Sources**, compare a local description with a matched article. Pick only the useful information, explain why the entry matters, cite a source, and attach the bookmark where each detail becomes safe. Write a short introduction separately from the full history. For example, explain Holden’s role early in the story, then unlock later affiliations individually. An editor can reject a suggestion without losing their changes on refresh.


1. Choose **New collection** or **Make a copy** on a page you can read. The new collection starts private under **For Me → Your Collections**. Choose a name, description, artwork and either a manual order or the usual dynamic rules.
2. Turn on **World guide** in that same editor. Preview the guides available from the selected titles. Choose which to feature, add a personal connection between two members and explain it in your own words. Optionally attach a personal entry about a person, place, group or event to a title. Keep the author's wording and the reason for each link visible.
3. For example, make *After the Collapse* with *28 Years Later* and *Leviathan Wakes*. Connect the film to the book with “Read this next for another take on survival.” The film credits and the novel’s characters stay in their own stories. The recommendation is labeled **Personal connection**.
4. Preview what another permitted viewer and a spoiler-conscious phone viewer would see. Save. **Edit** reopens the same controls. Turning the guide off hides it on both screens and retains the work. If a member leaves a dynamic collection, its attached notes disappear from browsing and remain available to the editor for review.

A permitted library editor can change a provider-backed page’s presentation and add clearly identified commentary. **Make a copy** is the way to choose different members without rewriting the source. Viewers without edit rights still get the normal read experience. Sharing follows the existing audience rules.

**Pass when** a collection works without a guide, enabling one keeps its identity and order, and copying or editing leaves provider facts and everyone else’s library unchanged. A viewer cannot learn about an inaccessible title through a note, count, image or search result.

### 10. Follow the film and choose a guide (WP4, WP7)

Open the phone Dashboard on the same profile. **Now playing** names the film and device. Tap **Follow on this phone**. With two active devices, choose explicitly. With none, offer manual title lookup without live timing. The phone starts on **In this film**, with credits and safe title facts even if no guide exists.

While *28 Years Later* plays, open **Guides**. Choose the *28 Days Later* film series or *After the Collapse*. The latter shows the personal reading suggestion when cleared for spoilers. Open the book, inspect its own guide and tap **Back to live**. The phone keeps following the same film and device throughout. Personal suggestions stay in the selected guide. A broad collection alone never makes a book character part of the film.

If a viewer follows from a collection, carry that eligible guide into the session. Otherwise start with film facts and offer the available guides by name and owner. With multiple matches, let the viewer choose. Remove the chooser when no guide is available. If the chosen guide is disabled, unshared or loses the film, clear its answers and return to film facts.

Keep the film, device, last confirmed position and the current spoiler mode visible. Following is silent. Browsing and leaving never seek, pause or transfer playback. Hold position on pause. On rewind, recheck the position and remove stale cues. On lost contact show **Updates paused** and fall back to general facts. Offer to follow a different film before switching. On stop, offer the film page or leave. Switching profiles immediately clears the session, guide and answers.

**Pass when** two profiles cannot see each other’s sessions or private guides. Switching guides changes the available personal context while the player and position remain uninterrupted. Revoking access works even with an answer open.

### 11. Explore character history and ask practical questions (WP3, WP4, WP5, WP7, WP10)

Use **Explore** to browse profiles and stories, **Family tree** to follow relatives and **World map** to trace wider connections. Keep the selected entry and spoiler setting when switching views. Open **Family tree** from Explore or a character page on either device. Start with the selected character, their parents, siblings, partner and children where known. Select a relative to center the tree on them. Open their entry or go Back one step. On phones, stack labeled branches vertically when they would otherwise crowd the screen. Provide a keyboard-accessible list of the same relatives. On the map choose a starting point, filter by relationship and pick a destination to see the shortest supported path. Provide pan, zoom, Fit and a readable sequence of steps. A shared title establishes a link through that title only. A viewer can navigate Elrond → Arwen → Aragorn without opening a popup. Never infer ancestry from layout or reveal hidden family members through counts or empty spaces.

Search names and aliases or choose a suggested question. Open a character to see their introduction, performer in this version, verified appearances and available history. Group family, training, home, memberships, allegiances, offices, allies, rivals and conflicts by topic. Link to named people, places and events where permitted. Use a timeline only for reliably dated facts. Omit unsupported sections.

With **Unrestricted** selected, Frodo’s guide can name Drogo Baggins and Primula Brandybuck as his parents, link him to the Fellowship and show his connection to the War of the Ring. Merry’s record explicitly links his allegiance to Rohan. Neither example establishes a teacher. An actor portrait is labeled as the performer.

| Question | Answer when supported | When evidence is missing |
|---|---|---|
| Who plays Spike? | Alfie Williams, with the credit for this film | Offer permitted cast names if roles are hidden |
| Who trained them? | A named teacher from an explicit relationship | Show a known school separately and leave the mentor unknown |
| Who did they fight for? | A documented allegiance with its context | Report membership or participation only as recorded |
| Where have I seen her? | Clarify performer or character, then list accessible credits or appearances | Distinguish owned titles from confirmed viewing history |
| What is this place? | A safe description and link to the place | Show only a permitted association |
| Why did I put these together? | The selected guide’s attributed personal note | Offer the collection’s membership reason if available |
| What did they say about this name? | A short completed subtitle excerpt and time from this copy | Explain when timing or matching subtitles are unavailable |
| Why did they do that? | A sourced explanation already available to this viewer | Offer earlier mentions without guessing motives or hinting at future events |

Use the same profile mode in Worlds, Lens, all bookmark views and Beacon. Withhold uncertain details in protected modes and explain the omission without leaking the answer. A title credit, spoken name and verified appearance have different meanings. **Reveal this detail** affects only the selected fact in this view, never its neighbors, the paired device or another profile.

**Pass when** answers, follow-up links, pictures, search suggestions and source previews all obey the same boundary. The viewer can distinguish a film credit, a fact about the wider world and a personal interpretation.

### 12. Choose whether to use AI for companion answers (WP5, WP6)

**AI is off by default.** The companion still follows playback, shows permitted facts and offers direct lookups. A user who wants generated answers can choose **Local** or **Cloud**. Cloud replaces local generation for that request. It does not require downloading local model weights.

Under **Settings → AI → Companion answers**, choose an allowed provider such as Anthropic Claude, Google Gemini or OpenAI, connect an API key, select a model and test the connection with a sample unrelated to the library. Show which service receives questions and that usage may cost money. Before the first cloud question, preview the question and supporting facts leaving the device. Sharing subtitle excerpts requires a separate choice. Personal guide text stays on the server and is excluded from cloud requests. Opening a page or following a film never triggers a cloud request.

The answer identifies its source and separates generated explanation from library facts. If the provider is unavailable or the evidence is insufficient, return to local lookup. Never switch providers silently. Turning assistance off or disconnecting must be easy.

**Pass when** a new profile can use the companion with no AI requests, selecting Cloud runs no local generation, and changing profiles never carries over another person's consent or answers.

### 13. See what arrives with a title (WP12, WP13)

Add *Leviathan Wakes*. While the book becomes available, Library identifies the edition, preserves the author credit and looks for named characters. A reliable match can give Jim Holden a page even when his description is short. A person without a Wikidata entry gets a working local page as soon as there is a reliable role or an editor creates one. The editor sees **Needs identification**. Readers see a name and the facts we have.

The book summary can tell us that Holden and Naomi serve aboard the Canterbury. A matching phrase is a useful way for an editor to find evidence. Promote crew membership only when a structured source or a reviewer confirms it. Later, adding the series can supply a television portrayal. The portrait can appear on the book page with an adaptation label while the book and television histories remain distinct.

| Example and available material | Automatic with AI off and configured sources | What another source could supply after matching and review | What someone does in World Builder |
|---|---|---|---|
| *The Expanse* · library books and recordings, harness TV pilot | Keep the six linked characters for the first book, index the synopsis, link James S. A. Corey’s credits and Jefferson Mays’s recording | A television credit can supply Steven Strait’s portrayal. A specialist wiki could identify ship aliases, crew positions and factions | Confirm the Canterbury crew, link the portrayal, mark introductions and explain differences between versions |
| Tolkien · library audio, harness books and a second *Hobbit* recording | Link Bilbo and Frodo to Bag-End through known residence claims. Keep Rob Inglis and Andy Serkis as separate recording credits | A matched article could supply history and alternative place names | Build **Who lived at Bag-End?**, choose the reveal order and match the two recordings independently |
| *Ferrari* · library movie | Show Adam Driver’s Enzo credit, verified family links and supported race associations. Index mentions for lookup | Wikipedia could provide historical context for the Mille Miglia. Distinguish a historical person from the film portrayal | Explain the stakes of the race at a reviewed scene. Compare the film with documented events |
| *Dune* · harness novel, two recordings and two films | Group verified formats, keep film identities separate and expose the book premise about Arrakis and spice | A specialist article could support a glossary and faction relationships in a specified continuity | Link a passage to both recordings, compare the films and decide when each clue can appear |
| *Breaking Bad* · harness S1E1, S1E2 and S2E1 | Show episode order, available summaries and confirmed episode credits. Detect the missing stretch | Matched episode sources could identify events and appearances for review | Mark a change in a partnership. Build a recap that omits unverified or unseen events across the gap |
| *Project Hail Mary* · library and harness book and recording | Resolve the seven named IDs when available, retain unresolved names and show Ray Porter’s recording credit | Matched reference pages could explain scientific concepts and distinguish invention from established science | Connect an experiment to a passage and audio bookmark. Keep flashbacks in discovery order |
| Batman · harness issues 404–405 and broader film fixtures | Preserve Frank Miller and David Mazzucchelli’s issue credits, issue numbers and distinct film credits | Continuity-specific articles could identify versions of Jim Gordon and Gotham | Compare a page with a scene and explain a difference without merging the biographies |
| Stephen Curry · library course | Find **Ball Screens** and **Film Session: Ball Screens** by title and lesson descriptions | A reputable reference could explain the technique. A fictional setting is unnecessary | Mark a demonstration, link prerequisite skills and share a practice sequence |

These are review scenarios. Harness files exercise identity and format handling. They do not prove a scene, chapter alignment, rights to redistribute a source or live player behavior. The [baseline selection](../../src/MediaEngine.Api/DevSupport/DevSeedEndpoints.Baseline.cs), [broader fixtures](../../src/MediaEngine.Api/DevSupport/DevSeedEndpoints.cs) and [companion tests](../../tests/MediaEngine.Api.Tests/CompanionContextReadServiceTests.cs) supply repeatable cases. Use synthetic evidence for exact positions in automated tests.

**Pass when** an unlinked local installation can open the identified title, inspect the source of a link and improve a sparse entry. Reimporting the title retains the same page and the owner’s edits. An editor can distinguish an established relationship from a suggested one.

### 14. Let a chosen AI provider fill gaps privately (WP6, WP12–WP14)

Choose a connection once and assign it to the tasks it supports. For example, a server owner can use an existing local model for companion answers and a hosted model for reviewed World drafts. Offer built-in processing, a configured local or network service, and hosted APIs. The separate Library AI connections proposal will assess LM Studio, OpenClaw and Onyx Studio by Tuvima. Show actual tested capabilities and the destination of the data before use. A gateway on the same computer may still forward requests elsewhere. Never assume that a chat endpoint supports structured drafts or that an agent may invoke tools.

In **Settings → AI**, configure **Companion answers** and **Build Worlds** separately. Both start off. Connect an OpenAI API key, Anthropic API key for Claude or Google Gemini API key. Choose a compatible model and test with fictitious data. Explain that API use may incur charges. A ChatGPT subscription does not supply OpenAI API billing. Only an authorized key owner can enable work against that key.

Start with **Build this World** on *Leviathan Wakes*. Choose **People and roles**, **Places and objects**, **Relationships**, **Events** or **Short introductions**. Preview the permitted reference material, destination, estimated usage and spending limit. Results go to the corresponding title and World. For example, a draft could propose a ship entry, two crew assignments and a short explanation of why those people are connected. Inspect the supporting passages, accept one assignment, fix the other and dismiss a duplicate. A later title can reuse the confirmed ship.

After trying one title, optionally enable **Fill missing details on new titles** for selected libraries or run a bounded batch on existing titles. Choose drafts only or automatic use of independently verified facts. Leave uncertain identities, interpretive text, conflicting claims and spoiler decisions for review. A provider outage leaves the book readable. Show what was added, skipped and spent, with undo and a stop control.

**Pass when** the feature populates named fields and navigable links, shows evidence and cost, respects a rejection on the next run and never requires chat. Enabling it neither publishes results nor enables AI for other profiles.

### 15. Let a contribution help a different Library installation (WP9, WP12, WP13, WP15, WP16)

**Use Tuvima+ for automatic delivery.** The eligible owner links the server through Tuvima ID and selects libraries under **Automatically update Worlds**. No Social contribution or personal membership for guests is required. Manual and automatic delivery share approved revisions.

An owner with Support 1 or Support 3 gets the same Library features. A household member using that server needs no separate paid plan. A temporary verification failure respects the last valid permission until expiry. Once access ends, local World editing, personal bookmarks and manual file exchange remain available as described in change 23.

1. On one server, an editor creates a missing ship, links it to the book and verifies a crew assignment. **Contribute facts** shows exactly which public facts, references and attribution would leave the server. Nothing is selected from private notes. Declining leaves the local result intact.
2. Tuvima checks the evidence, rights and identity. If another reader has already contributed the ship under an alias, a reviewer can resolve both to one entry. A disputed television assignment stays separate. A contribution can be corrected or withdrawn using a receipt.
3. On an unrelated installation, someone adds the book with **Automatically update Worlds** enabled and AI off. The approved connection arrives beside their usual title metadata. They can open the ship, see who served there and inspect the evidence. They never see the other reader’s account, library, filenames or activity. Their own picture and corrections take precedence.
4. If that person later adds the series, the same World can show a linked adaptation. They can decline an update, report an error, or use permitted cached details offline within the valid grant. A member who turns downloads off keeps their own work and any previously downloaded material whose terms permit continued use.

**Pass when** two fresh installations with different local IDs converge on one approved public identity without exchanging household data. A third unlinked server can import a permitted file without making a request to Tuvima. No subscription, login or provider key silently enables uploads. A metadata lookup can disclose interest in a title to the service, so explain that before activation.

### 16. Resolve competing Expanse contributions (WP13–WP16)

**Installation A · The novel.** A reader adds *Leviathan Wakes*. The local synopsis identifies Jim Holden as executive officer of the ice hauler Canterbury. A local model could suggest this connection, or the reader could enter it by hand. The editor confirms it locally. To contribute, the reader must supply an eligible public reference. If the only evidence is restricted, the local guide still works. After review, the metadata service assigns the ship a stable public ID even if it has no Wikidata ID.

**Installation B · The audiobook.** A subscriber with World downloads enabled has already created “James Holden”, “the Canterbury” and the role “XO”. They have a personal bookmark near the introduction. Library recognizes the recording as a version of the novel. The editor compares the suggested matches against the ship type, work, character identity, role and source. Once confirmed, the listener sees one ship and one crew assignment. Their preferred spelling and bookmark remain on their server. The duplicate submission adds a citation only if it supplies new evidence. A retry creates nothing.

**Installation C · The television pilot.** A viewer adds *The Expanse* with AI off. A verified credit links Steven Strait to the television portrayal. The viewer can follow the link to Holden in the novel. A difference in how the series introduces him stays attached to the episode. A reader can use the performer portrait without gaining an owned episode or inheriting its spoilers.

**A disagreement.** Suppose an extraction incorrectly labels Holden “captain” at the opening of the novel. The reviewer sees the two claims, the specific ship and period, and the supporting references side by side. “Captain of a different ship” or “captain later” can coexist if proven. If both refer to the same exclusive assignment, retain the last supported version while investigating. Where neither has adequate support, show only the established crew connection. The disputed title never becomes a public fact by popularity.

**Pass when** all three installations can open the same public ship identity where applicable, the novel and recording agree on the reviewed assignment, and the TV portrayal stays scoped. A published correction updates unlocked fields on refresh. A local override survives with a visible difference and the option to adopt the correction. No user has to recreate a bookmark.

### 17. Improve the shared page for a media item (WP13, WP15, WP16)

A reader opens *Leviathan Wakes* and chooses **View shared details**. The page brings together the work, its editions, credited contributors, sources and recent changes. Someone with the audiobook can use the same page to find the right recording. A standalone movie, an episode or a nonfiction lesson can have a page even if nobody builds a World for it.

**Save for me** changes only the current profile. **Contribute to Tuvima** opens the shared record alongside the proposed change. A listener who spots a narrator credited to the wrong recording selects that edition, supplies a permitted public source and previews the change. The submitted correction stays pending. Other readers continue seeing the last approved version.

On the web, a reader proposes one sourced correction. Independent qualified reviewers check the exact version under the approved review policy. A supported objection pauses it for investigation. Reviewers can participate without paying and see private review material only for assigned changes. Once consensus and release checks pass, a new revision reaches eligible matching recordings on refresh. Other recordings and personal edits stay intact. See [community review and the Canterbury example](../handoffs/world-community-review.md).

Worlds add reviewed context beside direct specialist metadata. Approval of a World fact never changes the configured provider, replaces its record or grants rights to its artwork.

**Pass when** two owners of different editions see the correct credits after a review, a third owner keeps a local override, and readers can trace the correction to its source. A private edit stays local. A pending or rejected edit never reaches another installation.

### 18. Add a title and see where each detail comes from (WP17, WP20)

An owner enables **Automatically update Worlds**. Adding *Ferrari* still uses the selected movie provider for the film record. The Worlds app can supply approved links between the drivers and the 24 Hours of Le Mans. The person opening the film sees its usual details and a single **Explore world** action. In **Sources**, each fact identifies its origin, version, last update and whether the owner has changed it. Show only controls that apply to that source.

If the viewer selects **Find subtitles**, their subtitle provider still owns the search and download. Opening a World consumes no subtitle download. The owner may eventually opt into one Library Services connection for supported lookups. Settings must say which requests go through Tuvima, which go directly to a provider, which account pays and what happens if a provider is unavailable. A valid membership alone never switches an existing provider route.

**Pass when** losing the World service leaves the film playable, direct provider settings intact and cached World details readable only while entitlement and rights allow. A failed subtitle search affects only subtitles. An unavailable picture can disappear without deleting the independently sourced driver or race.

### 19. Improve a common record without forcing everyone to agree (WP17–WP19)

Imagine 10,000 independently managed Libraries. One reader calls the ship “Canterbury”, another uses “the Canterbury” and a third has a translated name. A shared record gives them a common destination. Each can keep a preferred display name, cover and private bookmarks. The audiobook and novel can use the same approved crew assignment while the television adaptation has its own evidence.

From the ship, choose **Compare sources**. See the current fact, its scope and the proposed change. **Keep mine** locks a local choice. **Reset my change** removes only the personal override and reveals the next eligible value. **Contribute to Tuvima** previews the eligible fields and requires confirmation before submission. For an unresolved match, choose **Same entry**, **Different entry** or **Decide later**. A local choice never merges public records. A contributor can follow a receipt from pending through a request for evidence to a decision, then submit a correction. A reviewer can group repeated suggestions, inspect their original evidence and undo a mistaken merge.

**Pass when** thousands of identical submissions from one source leave one supported fact. Two identically named ships in different stories stay distinct. After a correction or split, local bookmarks still work, locked wording survives, and uncertain links are flagged for their editor.

### 20. Keep useful knowledge when a source changes (WP17, WP19, WP20)

A community member adds an original explanation and a link to an article. A provider also supplies a portrait. The editor previews **Local only**, **Eligible to share** or **Link only** for each part and sees why. If the image permission expires, the portrait falls back to another allowed rendition or the name. The original explanation can stay if its own permissions allow it. If the referenced article changes, the editor can review the affected claims without replacing the entire guide.

After automatic access ends, editing, local navigation, bookmark use and eligible manual exports continue. Keep independently earned downloads available. Stop direct server delivery and preserve only the external material whose terms allow it. Receipt-based withdrawal remains available.

**Pass when** a restricted excerpt cannot leak through search, a downloaded guide, an AI prompt, a translated variant or an old revision. A backup restore reapplies known withdrawals before displaying content. The owner sees what remains and what needs a fresh connection.

### 21. Build the Canterbury in the existing editor (WP21)

Open **Collections → Worlds → The Expanse → Edit**, or choose **Build world** on a title without a guide. Both enter the existing editor with the same World selected. A media editor still opens on its media fields. A World uses six sections within that editor.

| Section | What you do |
|---|---|
| Overview | Name the World, choose artwork, inspect the source and see specific gaps such as missing portraits and unmatched books |
| Media | Verify works, recordings and editions. Separate novels from the TV adaptation. Match a recording without adding a second copy of the story |
| World | Find or add characters, factions, places, objects, events, species and concepts. Edit identity, aliases, history, portrayals, relationships and appearances |
| Stories | Select bookmarks, record what changed, order events, choose spoiler rules and match the same event to other editions |
| Sources | Compare the approved record with local changes, resolve duplicates, inspect citations and review suggestions |
| History | See authorized revisions by audience, restore an earlier value, follow submission receipts and inspect the effect of a shared correction |

**First open with AI off.** Start with the permitted details already in Library, then show the approved material available from an imported snapshot or a previously synchronized revision. In the sparse Expanse example, six linked characters have short descriptions. The synopsis names the Canterbury crew. It does not automatically turn that text into verified relationships. Show **Review crew references**, **Match recordings** and **Find portrayals** only where there is actionable evidence. Never score a World as a percentage complete.

1. Select **Characters → Jim Holden**. Compare the stored name and introduction, add “James Holden” as an alias, and keep the TV portrait labeled with its adaptation when a verified credit and permitted image are available. The actor and character retain separate pages.
2. In **Relationships**, choose **Crew member of**. Search for Canterbury. Compare possible matches by type and continuity before choosing **Create object → Spacecraft**. Enter “Canterbury”, the role “Executive officer”, the novels as the continuity and *Leviathan Wakes* as the supporting work. Return to Holden with the unsaved relationship intact.
3. Open the new ship from that relationship. Add Naomi as chief engineer, Alex as pilot and Amos as engineer. Create Shed Garvey inline if needed and give him the medic role. Attach the supporting reference once to the selected rows, then review each claim. The reverse crew list and map come from those same five links.
4. From the reader, save an ordinary bookmark. Choose **Add to World → Significant event** and describe the distress signal. Select the vessel and participants separately. Preview immediately before and after the reveal. The corresponding audio position stays unmatched until someone confirms it in this recording.
5. Review the staged ship, crew, event and affected pages together. Preview as another permitted viewer. Choose an audience in change 22. **Cancel** discards the staged World edits and leaves the ordinary bookmark untouched. On a phone, navigate category → entry → section and return to the same draft, selection and scroll position.

**Pass when** saving once creates one ship and five assignments. Editing a role from either end updates both pages. A spoiler-hidden event has no visible participant links before its reveal. The walkthrough works without model calls, a TV copy or an external ID for the ship.

### 22. Choose who sees each change (WP22)

| Choice | Example | Result |
|---|---|---|
| **Save for me** · default | Prefer a different Holden portrait or add a theory | Only this profile sees the change. It never enters a household preview or an upload automatically |
| **Save for my Library** | Give selected household profiles a reading guide | An authorized Library editor previews the audience and saves a server-local revision. Each reader still needs access to the linked titles |
| **Contribute to Tuvima** | Correct the Canterbury crew list for other installations | Review an eligible selection and its sources, then submit deliberately. The community version stays unchanged until approval |

A personal portrait and a factual correction can be staged together. Save the portrait privately. Select just the correction for a household copy or a community submission. Show the exact fields, dependencies and audience before changing scope. If the correction refers to a private ship, offer to match an existing shared ship, prepare a separately reviewed eligible entry or leave the correction private. Never silently include a private dependency.

A second profile sees approved community information plus applicable household changes. Their own choices win where allowed. **Reset my change** reveals the household value, then the approved value if no household change exists. Resetting a household value is a separate operation. A contributor can follow a pending decision, answer a request for evidence or withdraw the submission. Rejection leaves their local work intact. Approval arrives as an ordinary signed update and never automatically removes a local preference.

**Pass when** two profiles on one server and a third on another see the expected variants of one entry. Publishing an eligible crew fact sends no private portrait, theory, position or draft. A household administrator gains no private-draft browsing privilege merely by managing the server.

### 23. Keep your work when access changes (WP23)

- **Connection lost.** Keep local editing, the companion and permitted cached material available. Explain which online actions are paused.
- **Grace.** Continue enabled synchronization through the linked owner’s seven-day grace period with valid authority. An outage never extends a credential. Unlinking or revocation blocks new requests immediately.
- **Access ends.** Stop automation at grace expiry. Keep previously downloaded Worlds and included bookmarks indefinitely wherever licensing permits. Preserve local drafts, personal bookmarks, earned choices, manual updates to selected Worlds and withdrawal access. Never redirect a job to someone else’s key.
- **Return.** Refresh eligible shared revisions, compare with personal changes and resolve conflicts before sharing again. Do not send queued contributions automatically.

**Pass when** an unlinked installation can complete the entire Canterbury exercise, including preview and local save. After lapse, that same work still opens, new paid actions are unavailable and the owner can withdraw an earlier submission.

### 24. Build locally at launch (WP24)

Open *Leviathan Wakes* in the existing editor and choose **Build locally**. With AI off, inspect names, chapter markers and existing links. Add the Canterbury manually or select **Suggest connections** for this title. See the installed model, scope, estimated work and a separate **Use local speech recognition** switch before starting. A missing pack offers an explicit download. Skip it and keep editing.

Review a proposed Naomi Nagata → crew member of → Canterbury link beside the passage that supports it. Accept the link, leave her exact role unresolved if needed, and save a bookmark answering “Who works on this ship?” Choose **Find matching moments** for the audiobook. If the prologue occupies track 001, preview track 002 for chapter one. Listen, adjust and confirm the actual passage before the phone uses it. A TV adaptation gets its own scene and reveal point.

**Pass when** an offline household can stop and resume the search, reject a mistaken name, accept one connection and see it on the same profile’s phone at the confirmed moment. With AI off, the same result is possible manually. Playback and reading remain usable throughout.

### 25. Contribute selected facts before Tuvima+ (WP25)

Join Worlds with a Social persona. Preview a selected fact or bookmark, permitted edition references, attribution and terms. Confirm explicitly. A receipt supports status, corrections and withdrawal. No private notes, history or local bookmark record leave the server.

**Pass when** a qualifying acceptance awards three choices once, a contributor can pick an unrelated World, and a pending receipt, subscription alone or guessed URL grants no manual file. Importing an existing file works offline regardless of balance.

**Launch scope.** Prepare the [community pilot](../handoffs/world-contributor-launch.md) behind a separate release gate. Local use requires no hosted rollout.

### 26. Fill existing titles when Tuvima+ arrives (WP26)

Enable **Automatically update Worlds** for selected libraries. Preview matches locally using the published index. Populate existing and new titles in the background, prioritize active titles and ask for confirmation on ambiguous editions. Show the last update and optional history. Allow pause, resume and **Update now** per World. Keep personal corrections and apply required removals.

**Pass when** a subscriber with no contributions receives the approved ship on an existing book without reimporting. A second server that stays local retains its crew, editor, bookmarks, phone experience and local inference without a service call.

### 27. Prepare switches before someone needs them (WP27)

Add the ebook of *Leviathan Wakes* today and its audiobook next week. Both become available as usual. When Library recognizes the pair, it saves the chapter structure and, with permission, checks the narration in the background. A new recording gets its own map. The original tracks and personal labels stay intact.

While someone watches a film, choose **Continue listening**. If Library has already checked this passage, preview the destination immediately, even with speech processing turned off. If only the chapter is known, offer **Open chapter** separately. When a precise match has to wait, show why and let the reader keep reading. A completed check never moves a reader who has since turned the page.

During software video conversion, background checks wait. A single hardware conversion can share resources if playback stays healthy. Once conversion ends, Library can resume work while the film continues from prepared video. Administrators can see what is waiting and schedule large scans for quiet hours.

**Acceptance.** Import in either order, restart the server and switch both ways at a verified passage without loading a model. Repeat during video conversion. An unchecked passage must never open at a guessed time. After replacing the recording, the old time must no longer be offered.

## Implementation record and handoffs

### Journey 5 · manual Social files

In **Collections → Import World** or the private editor, choose a signed JSON file, find the owned title and confirm the matching copy. Repeat for a second edition. The comparison shows the previous entries being removed, incoming entries and retained local decisions. If the title, continuity, language or edition is uncertain, cancel. The public labels in schema 1 do not identify a local file automatically. Each local profile and file has its own selection. The existing editor requires an effective administrator with metadata permission.

The Canterbury rehearsal starts with the old captain claim. Import revision 3 to see Holden as executive officer aboard Canterbury and the credited chapter-one bookmark. A matching personal crew decision wins. A chapter reference has no seek coordinates. The Companion shows it as a World bookmark without changing playback or creating a personal note. Later spoilers stay hidden unless all spoilers are permitted. Revision 4 withdraws the bookmark and revision 5 withdraws the role. A confirmed rollback can hide the first import or return to the previous retained layer. Withdrawals remain in force. Identical reimports make no change.

The Engine accepts only the [Social schema 1 signer](https://github.com/Tuvima/tuvima-social/blob/e72a608eac16166bbb5cfffa23aa5adb51798171/src/Tuvima.Social.Api/Worlds/WorldRelease.cs) envelope. Provision independently verified P-256 public keys in Engine configuration under `WorldImports:PublicKeys:<keyId>` as base64 DER SubjectPublicKeyInfo. No keys ship enabled. Rotate by adding the new ID before retiring the old ID. Removing a pin hides its layer. Never trust a key from the file. The importer checks the exact signed bytes, digest, publisher, references and evidence expiry at preview and installation. It stores the selected text separately from personal changes, bound to the local asset, edition and content hash. There is no account request, artwork fetch or network lookup.

[The test fixtures](../../tests/MediaEngine.Api.Tests/Fixtures/Canterbury/) are synthetic snapshots produced by that signer with a disposable key. Its public half is test-only. [The offline tests](../../tests/MediaEngine.Api.Tests/SocialImportTests.cs) exercise different local IDs, the novel, an approved audio equivalent, an incompatible TV copy and the withdrawal sequence. [The Dashboard test](../../tests/MediaEngine.Web.Tests/SocialWorldImportTests.cs) checks the explicit review and cancellation controls.

### Local baseline

| Walkthrough | Merged evidence | Limit |
|---|---|---|
| 1 · Private editing | [#1709](https://github.com/Tuvima/tuvima-library/pull/1709) and [#1711](https://github.com/Tuvima/tuvima-library/pull/1711) persist source-bound personal evidence, visibility, reversible edits and relationships | Household publishing, a unified collection editor, full genealogy and map navigation remain separate work |
| 2 · Reading & Listening Sync | [Ingestion](https://github.com/Tuvima/tuvima-library/pull/1696), [switching](https://github.com/Tuvima/tuvima-library/pull/1699), [settings and activity](https://github.com/Tuvima/tuvima-library/pull/1702), [fair progressive and on-demand work](https://github.com/Tuvima/tuvima-library/pull/1715), [adaptive prediction](https://github.com/Tuvima/tuvima-library/pull/1730) and [sentence recovery](https://github.com/Tuvima/tuvima-library/pull/1733) | Cache by edition, defer work around transcoding and reuse verified timings. With speech enabled, prefer Whisper Base English for English audiobooks and Medium for other languages. Coverage varies by edition |
| 3 · Personal links | [#1736](https://github.com/Tuvima/tuvima-library/pull/1736) connects saved episode and narration positions with verified EPUB previews | Keep the timed mark when a sentence cannot be resolved. The manual chooser can expose later labels |
| 4 · Review and reveal | [Alignment and bookmark contracts](https://github.com/Tuvima/tuvima-library/pull/1742), [editor](https://github.com/Tuvima/tuvima-library/pull/1744), [event checks and inline playback](https://github.com/Tuvima/tuvima-library/pull/1747), [optional local actions and participants](https://github.com/Tuvima/tuvima-library/pull/1750) and [Companion](https://github.com/Tuvima/tuvima-library/pull/1751) | Subtitle matching works with AI off. Speech and local model clues require separate opt-ins. Recheck access, edition, revision and current default-track review. A human decides equivalence |

**Stop decision.** Keep guided review. Of 72 reviewed suggestions in the adaptation comparison, 59 were direct matches and 11 more useful context. This measures usefulness among suggestions, without measuring missed scenes or justifying automatic approval. The final reveal had Engine and Dashboard tests with a test EPUB and repository CI. Physical phone playback of that final change was outside that verification. Reopen matching work for a reproducible defect or a new use case.

**Separate AI boundary (WP6, WP12, WP14, WP24).** [D1–D6 and the gated F1–F8 implementation](world-delivery.md) track evidence readers, simulated private review, evaluation controls and disabled drafting and question routes. The [synthetic selection trial](world-c2-evaluation.md#choice-3--first-scored-pass) produced unsupported links. Keep live general drafting, automatic generation and open questions off. The optional scene classifier has a narrower purpose. It grants no approval or publishing authority.

### Local implementation after v19

1. Open **Worlds** on the Collections overview or **Explore world** on a title. Search by name or relationship. Open the Canterbury and follow a crew link. **Family tree** uses only recorded relatives. **World map** uses the same visible links, a relationship filter, a destination picker and a text path. Cytoscape runs locally.
2. In **Build world**, review a crew assignment marked safe from the beginning. **Review another crew member** keeps the ship and citation. Save the last review to commit the group. Correct a role through its evidence on either page. **Local files and household** previews selected facts before replacing one recipient’s Library copy. Personal corrections take precedence.
3. For another installation, open **Stories** and **Local files and household**. Select the connections for one story, arrange them in the order you want and check the visible text. The JSON excludes local IDs, private labels, notes, pictures and media. Timed files carry a comparison key and the checked placements. On another copy, verify a new reveal percentage or leave zero to skip the moment. Original times, pages and EPUB positions never transfer to a different copy. Repeated or conflicting timed entries reject the batch.
4. Open **Tuvima Lens** from paused video, player or reader bookmarks, or the following phone. Quick view shows permitted facts and credits. Explore this moment shows references and current marks. Explore the World opens the graph. Choose a personal mark to separately label a copy or record a significant event. The source note stays private. The four checkboxes control Lens independently.
5. In the collection editor, open the membership section and select a title from the manual list or a rules preview. Choose **Build world** and the exact source. Overview shows gaps, Media lists available copies, World edits entries, Stories handles the file preview, Sources groups citations and History shows active evidence. Keep the collection name, artwork and membership in the existing collection fields. Saving an entry is independent of saving the collection.
6. Under **Biography and aliases**, select James Holden. Add Jim as an alias, a short introduction and the supporting reference. Confirm whether it is safe from the beginning or choose its reveal. Look up Jim in Explore. Check the biography on the person, family and map views. Restore the previous biography and check the original links still exist.
7. On an Android phone or iPhone, use **Now playing** on Home or **Beacon** in Settings. Pick the desired screen with **Follow along**. Follow a pause or rewind, reveal one detail, browse a relationship and return with **Back to live**. Stop playback, change copies or switch profiles and confirm the old context disappears. This read-only flow uses the existing paired account and server heartbeats. It sends no playback commands.
8. Regression coverage includes PrivateWorldTests, DetailArtworkPickerPageTests, CompanionScreenTests, BeaconDeviceTest and BeaconTests. The iOS simulator and Android unit tests exercise the client contracts. A physical phone following a separate player still needs a hardware check. Keep general drafting and hosted delivery disabled.

#### Local walkthrough audit after #1759

| Journey | Local check |
|---|---|
| 1–4, 11 | With AI off, start with title credits, then add Holden and the Canterbury from the editor. Mark Naomi's assignment as safe later. Compare Quick view, Explore this moment and Explore the World. A single reveal opens the next detail without listing how many follow. Rewinding drops the later link and its reverse. Check the existing source, story and bookmark controls separately. |
| 5–8 | Use local file preview and import. Verify positions for the destination edition. On the Worlds shelf use See all, search for a title and choose a copy. Copies group by work ID. Test aliases, Family tree, World map and source history from the same permitted links. |
| 9–10 | Save a collection with two members. Reopen membership, enable World guide, pick a source and a recommendation, then save a short spoiler-free personal connection. Start the film from the collection and follow its player on the phone. Lens opens the eligible collection guide, even when another guide also matches. Start the film directly and confirm the phone offers guides without selecting one. Switch guides or choose **Back to live** and check a refresh respects that choice. The suggestion stays out of story links. Turn the guide off and back on. Remove a member and check the note remains available for review only while both titles are accessible. These recommendations belong to one profile. Household copies of World facts remain separate. |
| 12–14, 21–24, 27 | Keep general AI drafting off. Use the existing credit and evidence checks, local search and review, five-person crew batch, private edits, household copies, independent bookmark labels and verified edition alignment. No online contribution, subscription or delivery is required for these checks. |

**Simulated phone check.** Run the API test `BeaconPhoneFollowsAnIndependentPlayerOverHttp`. Two independent HTTP clients connect to a loopback server backed by temporary SQLite. The test supplies signed-in identities. It exercises player heartbeats, delegated client scopes, device discovery, collection recommendations, one-off reveal, pause, rewind, loss of contact, reconnection and stop. The phone never controls playback. Remove the launch guide, unshare the collection or revoke access to the recommended title. The next read must drop its recommendation without selecting a replacement or moving the player. Test the native screens separately. With nothing playing, use Find a title for untimed context. A physical device run is deferred.

### Remaining delivery by owner

#### Three workstreams and their handoffs

Use these boundaries when a work package spans repositories. Each row assigns one lead for that part of the journey. The [Library record](#local-baseline), [Social plan](https://github.com/Tuvima/tuvima-social/blob/main/docs/worlds-community-plan.md) and [Services plan](https://github.com/Tuvima/tuvima-library-services/blob/main/world-distribution.md) carry implementation detail. Earlier pilots illustrate the experience. Their review numbers and timing remain proposals.

| Workstream | Owns | Completion test |
|---|---|---|
| 1 · Local World Builder in Library · journeys 1–4 · WP1–14, WP21–22, WP24, WP27 | Private and household editing, source rights, collection integration, Explore, Family tree, map, local file exchange, optional inference, alignment, all four bookmark audiences, Lens and Beacon. Library owns the portable schema, importer and local projection for both delivery routes | Disconnect both services. Verify local editing, device access, Strict, Balanced and Unrestricted, one-off reveal, rewind and mismatched editions. Check native clients separately from the web companion |
| 2 · Worlds in Social · journey 5 · WP15–19, WP22, WP25 | One intake for web and Library, membership and persona, public identity and vocabulary, evidence, moderation, attribution, appeals, corrections, withdrawal, publication, reward ledger and manual downloads | Replay a qualifying acceptance and grant exactly three non-expiring choices once. Race two requests for the last choice. Update an unrelated selection for free forever at zero balance. Deny unearned manual selection even to subscribers |
| 3 · Tuvima+ through Library Services · journey 6 · WP17–20, WP23, WP26 | Managed distribution, including the Library sync client, owner controls, delivery grant integration, index, signed changes, retry, monitoring, cost controls and operational stop switch | Rehearse 10,000 synthetic clients. Check existing and newly added titles, daily refresh, pause, renewal, revocation during transfer and the seven-day eligible grace boundary. Require zero inventory uploads, inference calls or choice debits |

**Shared packages split by operation.** For WP17–19, Social decides which claims, identifiers and rights may be published. Services decides how to deliver permitted revisions. Library decides whether they match a local copy. For WP22, Library owns audience changes inside the household and Social owns submitted proposals. The managed client belongs to workstream 3 even though its code lives in Library.

#### Local World Builder handoff for assisted features

**Assigned to Library workstream 1. AI stays off.** The [offline comparison is closed](world-c2-evaluation.md#cpu-cross-encoders). This handoff covers rights and playback integration only. It does not authorize inference, a pilot or another model experiment. Continue to support manual corrections, credit lookup, bookmarks and guide selection independently.

| Owner and task | Evidence to return to [Library release](world-release-rehearsal.md#release-handoff) |
|---|---|
| World Builder editor and source rights · private drafting | Bind the exact work, edition, continuity, asset hash, source revision and permitted paragraph or cue. Prove display, retention and destination rights, confirmed progress and alignment. Exercise `BindPassage` → `SelectPassage` with a signed-in owner. A changed edition, withdrawn passage or lost right must cancel the pending operation and leave prior edits intact. |
| World Builder guide and Companion · reference selection | Use `PublishGuide` → `Attach` independently. Project only reviewed, visible, shareable facts with live citations for the current profile, device, guide, session and playback position. Verify a different profile cannot see the answer. Withdraw the guide or citation during a pending question and reject the late reply. |
| Playback and client QA · both paths | Record signed-in results for pause, seek, rewind, mismatched cuts, device handoff, disconnect, reconnect and revocation. Check Strict, Balanced and Unrestricted with Lens, Beacon and bookmark callers. A one-off reveal must never enter a question. Preserve manual guide choice and drop stale recommendations without moving playback. |

Use the [server handoff](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldBuilderHandoff.cs) and [synthetic contract tests](../../tests/MediaEngine.Api.Tests/WorldRuntimeHostTests.cs) as the starting point. A private or imported guide, kept scene link, adaptation classifier, reviewed Social contribution or Tuvima+ download grants neither permission. Return separate redacted results for each path with the build, client, scope changes, observed cancellations and any failures. Keep the [release checklist](world-delivery.md#release-checklist) open until the release operator verifies the evidence.

#### Contract ownership at the boundaries

1. **Private to public (1 → 2).** Library owns the explicit submission preview and local receipt secret. Send only confirmed, rights-cleared public references, placement, attribution and original description. Exclude private notes, local IDs, history, transcripts and paths. Social validates both clients identically, deduplicates retries, resolves scoped identities and issues a receipt for status, correction or withdrawal independent of subscription. A local save or share never submits.
2. **One publication, two routes (2 → 1 or 2 → 3 → 1).** Social signs the approved public revision, including permitted bookmarks, redirects and rights. It serves earned manual text-only JSON without artwork. Services verifies that publication and signs its delivery index and manifests, preserving public IDs and provenance. It cannot edit canon or award choices. Local exchange files cannot establish a trusted public revision. Provider metadata and subtitles stay direct to specialists.
3. **One import path (1 and 3).** The managed client matches the catalogue locally, fetches permitted changes and hands verified revisions to Library. Library alone reconciles them with manual imports, locks, household overrides and exact edition placements. Preserve the last safe version on failure. Advance the sync cursor only after successful apply. A verified manual update during lapse becomes the renewal baseline after validation. Keep independent edits and permitted downloads on cancellation.
4. **Corrections and removals (2 → 3 and 1).** Social issues a higher corrective revision or withdrawal and blocks obsolete manual releases. Services propagates required removals independently of optional updates. Library checks expiry offline and applies verified removals to imported and synchronized records, indexes and restored copies. Before release, demonstrate how a manual-only or lapsed installation obtains removal notices without a paid grant or inventory disclosure.
5. **Tuvima ID supports two distinct checks.** Social leads membership and reviewer independence with ID. Keep consensus blocked if independence cannot be established without exposing linked personas. Services leads the linked-server exchange with ID. ID issues a short-lived, server-bound delivery grant. Services verifies scope and revocation on every request. Local plan proof alone is insufficient. Library checks each profile’s access, including guests. Never exchange reviewer authority for delivery authority.

#### Cross-workstream acceptance

Library pins one versioned synthetic Canterbury example for all four repositories. Social supplies an approved assignment, separate book and episode anchors, a correction and a withdrawal. ID supplies simulated grants and revocations. Services supplies signed delivery examples and failures. Library checks current and previous readers, rejects unsupported required versions and compares outcomes on two installations with different local IDs.

Import manually on one server and synchronize on the other. Both must show the same permitted fact once. Only a verified edition offers a jump. Preserve a private correction, retry a failed update, renew after manual import and enforce the withdrawal after restore. Neither route may create a personal bookmark or reveal hidden information. Run against fixtures until launch approval.

**Decisions stay with their workstream.** Social owns approval of review thresholds, objection periods, reviewer privacy, contributor terms, retention, rights and screens. Services owns approval of delivery credentials, removal transport, operating budget and launch controls. Library owns device proof, local migration and accessibility. Local delivery can proceed independently. A successful rehearsal grants no commercial activation.

## Scope and review status

The remaining design covers the Dashboard and Engine. Existing collection ownership, manual and dynamic membership, audience controls, shelf identity, My List, episode and audiobook behavior remain in force. Keep playlists, personal media spaces, native app redesigns, remote control, face recognition, unrestricted web searches and open-ended chat outside this work.

The earlier presentation proposal and local mockups informed this revision. This document is the consolidated plan. The offline mock models the editor tabs and bookmark handoff using temporary data. The Ferrari demo distinguishes subtitle mentions from on-screen appearances. Its clock is simulated. Two bundled samples demonstrate catalog preview and private import. The JSON download is a mock-only exchange file. The mock does not establish production readiness. See the local baseline above for persistent editing, personal bookmarks and synchronization already implemented.

Test rich relationship coverage with Tolkien, sparse character portraits with The Expanse and a movie with credits but no indexed dialogue using *28 Years Later*. Keep private sample data outside the repository.

## Technical implementation and evidence

Retain the [Universe rules](universe.md), [entry points](universe-entry-points.md), [contents](universe-contents.md) and [shared series decisions](universe-v6-shared-series.md) for evidence, access and sequence semantics. This proposal replaces separate collection and universe presentation and editing flows where they conflict with the shared design. The walkthrough headings map each numbered change to its work packages below. The entitlement, audience and recovery rules in WP21–WP23 apply to every World surface, including legacy routes.

### WP1 — Separate membership, world identity and authorship (changes 7–9)

| Concept | Identity and evidence | Consequence |
|---|---|---|
| Work and formats | Stable work and edition identities, including verified cross-format keys | A readable book and its audiobook can share one tile with two actions |
| Series | A series identifier, membership evidence such as Wikidata P179, position P1545 in that series, scope and source | Orders members of a particular run. Preserve decimal positions and distinguish component parts |
| Franchise | Provider franchise relationship such as P8345 | Can connect adaptations or continuities. Sharing a brand alone proves no character identity |
| Fictional universe evidence | A verified narrative setting such as P1434, with direct or trusted inherited links to works and scoped world facts | Can span series, standalone works and media types. Membership alone proves no individual appearance |
| Collection | Local collection ID, owner, audience, membership source, rules and positions | Defines a selection. A curated selection needs no external ID or common fictional setting |
| World guide | A stable local identity anchored to one work, an existing collection, or a provider-backed setting. No minimum title count and no QID requirement | Selects accessible source guides, contextual entries, artwork and authored links. Enabling it creates no provider claims |

**Concrete distinction.** Tolkien’s legendarium (Q81738) supplies the setting. The Lord of the Rings (Q15228) supplies the sequence. A personal reading order uses its own collection ID. The Expanse illustrates the converse case where a series and narrative root share an identifier. Offer one destination with a guide when independent visible world evidence exists. Do not duplicate tiles or merge unrelated records because labels or IDs coincide across different roles.

- Inspect [NarrativeRootResolver](../../src/MediaEngine.Providers/Services/NarrativeRootResolver.cs). It can fall back from an explicit universe through franchise, broader series, adaptation and immediate series. Preserve the selected relationship type, direction, provenance and scope. A fallback root is a grouping candidate. Require independent evidence before calling it a shared fictional setting.
- Reuse existing collection identity and access policies. For worlds with no backing collection, resolve the guide against the stable narrative root without manufacturing a second owned collection. Use typed references and keep work, edition, series, root and guide IDs distinct. A personal guide may point to several source worlds. Never merge their graphs.
- Preserve the name and identity repairs through [relationship population](../../src/MediaEngine.Providers/Services/RelationshipPopulationService.cs), [fictional enrichment](../../src/MediaEngine.Providers/Workers/FictionalEntityWorker.cs) and work identity evidence. Resolve multi-file works from consistent work-level evidence. Respect overrides, locks, rejections and edition boundaries. Use stable IDs for joins and routes, never display labels as keys. Prefer an authorized override, localized name and then approved language fallback. Distinguish a missing label from incomplete enrichment.
- Reject identifier-only display values across the API and Dashboard. Preserve known positions with neutral wording. Suppress unnamed connections until resolved. Recover exact-ID labels from valid cached evidence before resumable refresh. Recheck subtitle tags, conflict handling and a second no-change run. Never align a shifted list of names to unrelated IDs.

### WP2 — Share the page and collection grid (changes 7–8)

- Add a Worlds destination to [Collections](../../src/MediaEngine.Web/Components/Collections/CollectionsPage.razor). Use the same authorized, identity-deduplicated results for search, the full list and the bounded Discovery preview. Preserve the existing Automatic filter route. Fetch beyond the first 12, sort by display name with stable identity as a tie-breaker, and test a restricted profile and more than 12 worlds. Derive the tile motif from stable identity. This outer tile is specific to worlds. Keep ordinary collection cards and the member grid unchanged.

- Anchor [UniverseGalaxyLink](../../src/MediaEngine.Web/Components/Details/UniverseGalaxyLink.razor) to a fixed slot under the artwork in the shared title hero. Keep it outside the title and action flow. Reserve the same clearance with and without a guide, including for long names and touch targets. Preserve the existing eligibility check. Use the existing [entry route](../../src/MediaEngine.Web/Components/Pages/UniverseThingPage.razor) for provider entries, stable scoped IDs for personal entries and normal browser history. Restore focus on return and recheck access before restoring content.

- Move [UniversePage](../../src/MediaEngine.Web/Components/Pages/UniversePage.razor) onto the same detail composition as [UnifiedDetailPage](../../src/MediaEngine.Web/Components/Pages/UnifiedDetailPage.razor). Preserve `/universe/{qid}`, collection GUID routes, deep links and return context. Adapt both identities to one authorized view model, with one hero, action menu, editor launcher, Overview grid, optional Explore and Details. Existing title pages gain no extra tab.
- The [view model builder](../../src/MediaEngine.Application/Details/Internals/DetailCompositionOrchestrator.ViewModelBuilder.cs) already selects CollectionItems for both types. [DetailPrimaryModule](../../src/MediaEngine.Web/Components/Details/DetailPrimaryModule.razor) still limits the collection grid by entity type. Use the same grid branch, GroupMemberGrid, GroupMemberCell, GroupPageRules and DetailFilterState for both. Avoid a second template or separate set of sizing constants.
- Preserve explicit collection positions, otherwise the catalog’s resolved order and tie-breaks. Keep series order within the applicable run. Apply existing filters, format grouping, sorting and pagination. Count accessible distinct works and editions separately. Use verified format keys, never title matching. Preserve mixed-lane grouping, square audio, portrait books and movies, positioned sets, standalone titles and show-missing policy. Never count overlapping parts as missing volumes.
- Use DetailHeroContent, HeroBackdrop and SurfaceNavigationBar at the usual desktop and phone sizes. Resolve only authorized artwork. Prefer managed assets, including applicable Wikidata P18 images via Commons and provider art already held for a title. Check suitability, provenance, rights information and focus before promoting a place image. Label a member fallback, preserve pinned edits, use bounded responsive renditions and keep originals out of previews.
- Test 1440×900 and 390×844 at 1× and 2×, narrow layouts, keyboard navigation, reduced motion, long labels, missing artwork and no page overflow. Compare with the ordinary collection using the same members.

### WP3 — Build a sourced world guide (changes 1, 3–4, 8–9 and 11)

- [Chronicle Explorer](../../src/MediaEngine.Web/Components/Pages/ChronicleExplorer.razor) still hosts [FamilyTreeView](../../src/MediaEngine.Web/Components/Universe/FamilyTreeView.razor). The former editor tree was separate. Keep the existing family query for generation discovery. Explicit, directed relationship records are required to draw branches since generation groups alone cannot identify each parent. Filter every endpoint, edge and label on the Engine. Use semantic, focusable HTML cards with decorative SVG connectors for genealogy. Reserve the bundled Cytoscape.js library for the wider relationship map. Compute paths on the authorized graph, including explicit inverse labels and only the selected relationship types. Keep the adaptation tree distinct.
- Use one relationship projection for all three presentations and the companion. Provide direct family and map routes independent of the desktop-only Explorer shortcut. Bound each expansion, deduplicate by entity identity and handle cycles, multiple parents, long names and missing art. Reflow on rotation, preserve a scrollable page outside the graph, offer touch and keyboard controls, and test recentering, history, permission changes and spoiler restrictions on desktop and a physical phone.

- Reuse [UniversePageReadService](../../src/MediaEngine.Application/ReadServices/UniversePageReadService.cs), [entry details](../../src/MediaEngine.Application/ReadServices/UniverseContentsReadService.Thing.cs) and existing graph readers. Compute eligible facts once for the viewer, guide, work, version and spoiler scope. Reuse that decision for summaries, search, suggestions, drill-down and companion lookups.
- Keep subject, predicate, object, direction, source, scope, qualifiers, dates, work context and spoiler boundaries. Require authorized endpoints and meaningful labels. Pair performers to roles by a credit for this version. Require separate evidence to identify the fictional character. Never infer child appearances from a series cast, teachers from schools, allegiance from participation or chronology from ingestion time.
- Select the featured connection deterministically, preferring a direct link to the entry work. Keep adaptations and ambiguous versions separate. Expose searchable populated categories and load deeper lists on demand. Distinguish partial idle coverage from active work. Support isolated retries without losing the page. Test both sparse and rich records, unnamed targets, conflicting evidence and hidden links.

### WP4 — Verify the second screen (changes 2, 6 and 10–11)

- Exercise [CompanionPage](../../src/MediaEngine.Web/Components/Pages/CompanionPage.razor), [CompanionScreen](../../src/MediaEngine.Web/Components/Companion/CompanionScreen.razor) and the existing session service before adding discovery UI. Trace real playback updates through device choice, profile authorization, pause, seek, expiry and reconnect. Verify which clients supply position and playing asset identity.
- [CompanionContextReadService](../../src/MediaEngine.Application/ReadServices/CompanionContextReadService.cs) uses seconds to locate audiobook chapters and labels a movie “Film”. Precise movie context remains unproven. Check synopsis, cast and spoiler filtering before reuse. Apply the profile spoiler policy on the Engine through follow-up requests. Discard stale responses after seek, session, preference or profile changes. Never send hidden facts for client-side masking.

- Resolve guide choices from the authorized playing work, active profile and current membership. Carry the chosen guide ID separately from the playback session and asset. Reauthorize on selection and on every lookup. Key results by profile, session, asset, guide revision, permissions and spoiler boundary. Invalidate stale results on edits, membership changes, expiry or revocation. Manual lookup cannot assert a live position. Use chapter markers from this asset for navigation context only.

### WP5 — Build answers in evidence order (changes 1–3, 6 and 11–12)

**Tuvima Lens contract.** Quick view on pause or request shows a few verified details. Explore this moment expands characters, cast, locations, objects, events, music, connections, trivia and adaptations as available. Explore the World opens maps, timelines, family trees and related titles. Use approved World placements, permitted local metadata, completed subtitle lines, chapters and verified anchors first. Keep title-level context useful without a World. Allow scheduled opt-in local suggestions only as drafts. Defer visual scene analysis, speaker identification and soundtrack recognition. Music credits need independent evidence.

**One Engine policy.** Evaluate profile, title permissions, source rights and current confirmed position before serializing anything to players, readers, Beacon, search or World navigation. Strict uses only the current work through this position. Balanced adds facts already encountered by this profile in related works, respecting continuity and each adaptation’s own progress. Unrestricted still checks permissions. Default children to Strict and adults to Balanced. For migration preserve a known protected choice conservatively and require explicit authorization for any broader exposure. Keep progress on the server. Scope one-detail reveals to the authorized fact and session. Recompute on rewind, stop, source change, revision change or profile switch. Drop stale replies, labels, thumbnails, reverse links and notifications.

**Beacon.** Free second-screen access includes Now playing, Lens, Bookmarks, World and applicable Chat. Require explicit session selection, follow confirmed progress, support independent browsing and reconnect only to a still-authorized session. Remote controls require separate authority. Following alone never changes playback.

- Validate alias lookup, disambiguation, film credits and sourced relationships without a model. Return answer text, source, safe links and a clear unavailable state. Test with local AI and optional lore providers disabled.
- Test the existing subtitle index against two cuts of one movie. Require the playing asset, matching track and time offset, and completed cues at or before the confirmed position. A mismatched cut, stale position or missing track disables timed results. Test just before and after a mention, after rewinding and after switching devices.
- Scope performer selection to the current work. The existing reader groups by character and picks the first performer. Test multiple adaptations and two subtitle tracks with different cue times.

- Answer personal questions only from the selected guide. Return the author label, source kind and safe link separately from provider statements. Treat editor text as data. Never silently substitute another guide for an unavailable answer.

### WP6 — Optional answer providers and shared connection controls (changes 12 and 14)

- Keep retrieval, profile checks and spoiler decisions in the Engine. Default to Off independently of installed models. Offer Local or one explicitly selected Cloud provider behind the same answer interface. Propose administrator-managed provider availability and per-profile opt-in. Keep API credentials in the Engine secret store and out of the Dashboard response, exports and logs. Provide test, rotate and disconnect actions.
- For interactive answers send only the submitted question and minimum authorized facts, plus explicitly permitted completed cues. Exclude personal guide text, file paths, profile and device identifiers, history, full subtitles and the rest of the catalog. Treat retrieved text as evidence only. Disable external tools and reject unsupported claims. With spoilers hidden, prefer deterministic answers when a generated statement cannot be checked against eligible facts. A model may already know future events.
- Test with fake providers and inspect outbound requests. Assert zero AI calls by default, no implicit cloud fallback, no local inference in Cloud mode, and safe handling of timeouts, quota failures, revoked consent, rewind and profile changes. Discard obsolete answers and keep prompts out of routine logs.

### WP7 — Extend the existing editor and persist personal guides (changes 3–5 and 7–11)

- Store the scoped display name and optional managed background independently of provider identity. Use bounded tile and hero renditions, readable contrast and the existing artwork permissions. Refresh collection results, title links and the detail page after save or reset. Verify cancel, rename, replacement and removal on phone and desktop.

- Extend [CollectionEditorShell](../../src/MediaEngine.Web/Components/Collections/CollectionEditorShell.razor) and [its launcher](../../src/MediaEngine.Web/Services/Editing/CollectionEditorLauncherService.cs) with capability-based controls. Reuse desktop tabs, phone steps, artwork picker, validation, audience, preview, save, cancel and history. Offer a **World guide** section for linked sources, featured entries, connections, spoiler previews and visibility. Hide unsupported controls. Keep normal collection creation short.
- Resolve read, edit, publish and copy permissions server-side. Provider membership is read-only here. Save allowed presentation overrides separately. Only administrators manage library-wide presentation and publishing. An authorized copy starts with a new private ID and accessible members in their current order. Do not copy restricted data, another person’s private text, sharing grants or provider ownership. Allow explicit conversion to dynamic membership through the existing rule editor.
- Persist guide settings, source references, local entries and typed personal connections separately from canonical metadata. Store the parent reference, revision, author, endpoints, optional work and asset anchors, source and spoiler rule. Scope personal IDs to their guide. A safe-by-default note needs an explicit spoiler decision before appearing during playback. Hide unclassified narrative text while spoiler protection is active. A timed reveal requires the matching asset and confirmed position. Keep manual notes distinct from provider facts after refresh or export.
- Validate both endpoints and the full audience before publishing. On each read intersect collection access, guide access, title access and spoiler eligibility. Never expand permissions through a linked guide. Reject circular guide references. Resolve referenced guides in their own scope. Remove ineligible results from counts, thumbnails and navigation. Flag detached notes for owners without revealing newly restricted content.
- Save changes atomically with revision checks. Keep guide settings dormant when disabled. Deleting a personal collection removes its authored guide data under existing deletion rules and leaves shared entities untouched. Include persistence, migration, backup and restore tests. Existing ordinary collections retain their current behavior without a guide. Existing verified worlds keep their links and content.

### WP8 — Reuse bookmarks end to end (changes 2–6)

**Four independent views.** Apply to movies, episodes, live TV where supported, recordings, music, audiobooks, EPUB, PDFs and comics. Reuse existing bookmark commands and locators. Add stable bookmark ID, category, author, audience, work and edition reference, locator or range, revision, visibility and optional source revision. Use independent profile filters. Never deduplicate across audiences, even at identical positions. Keep the v5 Global store as the migration source for Library. Preserve private records and do not backfill Shared or World from pooled lists.

| View | Creation and access |
|---|---|
| Personal | Free, private by default. Preserve local notes and position independently of every copy. |
| Shared | Free, explicit recipients. Household sharing needs no ID. Across servers use ID, Social and Beacon. Recipients may save a personal copy, dismiss or block. Omit notes by default. Require access to their own copy before opening. |
| Library | Free, administrator-managed, visible only to viewers authorized for that title. |
| World | Approved community bookmarks included in the applicable World revision. No additional debit or fee. A local draft stays separate. Hide independently of the World itself. |

**Edition resolver.** Check work, continuity, edition, cut, recording, track and offset before using a time, chapter, passage or page. Prefer exact verified anchors. For another server or edition, map stable public references to a local asset. Apply reliable equivalent positions or reviewed adaptation links. Never transfer a raw clock, page number or percentage between versions. Keep unresolved placements visible as safe context without a jump. Record private corrections as revisions with undo. Only explicit submission can propose a public correction. A withdrawal removes the derived placement, never the independent personal copy.

| Existing capture path | Placement checks for a guide |
|---|---|
| [Video](../../src/MediaEngine.Web/Components/Player/VideoPlaybackHost.razor) and [episode sets](../../src/MediaEngine.Application/Playback/BookmarkShowPackArchive.cs) | Preserve exact asset and cut. For TV require the show and episode identity, then verify local numbering, specials and alternate cuts. A show credit cannot establish episode presence |
| [Book reader](../../src/MediaEngine.Web/Components/Pages/BookReader.razor) | Store the reader’s EPUB location and chapter label. Verify that the locator reopens in the matched edition. The zero time field is not a reading position |
| [Page reader](../../src/MediaEngine.Web/Components/Pages/PageReader.razor) | Validate the page locator against this edition and page order. Covers, different pagination and inserted material can require manual remapping |
| [Audiobook](../../src/MediaEngine.Web/Components/Player/ListenNowPlayingBar.Bookmarks.cs) | Retain the exact recording, file and chapter offset with the saved time. Test whole-book and chapter views, split files and abridged editions. Keep narrator identity scoped to the recording |

Use each surface’s existing bookmark list or command. For **Revisit**, preserve a temporary return position and distinguish preview from an explicit local jump. Never send a seek to a followed session. Validate position reporting independently of bookmark support. A reader that supplies only a saved locator supports manual lookup even if it cannot follow continuously.

- Extend [BookmarksPanel](../../src/MediaEngine.Web/Components/Shared/BookmarksPanel.razor) with a secondary action after save and on existing eligible rows. Preserve Personal by default, optional notes, timeline visibility and normal local seek. Keep Library management in the existing administrator [Bookmarks tab](../../src/MediaEngine.Web/Components/Editor/EditorBookmarksPanel.razor). Guide authorship confers no Library permission. Route guide edits through WP7. Reuse [EditorHost](../../src/MediaEngine.Web/Services/Editing/EditorHost.cs), its universe rail and thing editor for sourced entities. Keep the collection editor’s existing Companions feature separate.
- Use the existing bookmark creation, edit, validation, compare and placement services for guide bookmarks. No separate timestamp editor or matching algorithm. Link a guide revision to bookmark references, entry or relationship IDs, short contextual explanation, attribution, evidence type, reveal rule and optional range. Copy the approved location into a guide-owned bookmark at confirmation. Keep the original private bookmark independent. Relinking is explicit. Never expose private bookmark IDs, notes or frames to recipients.
- Carry the [bookmark placement fields](../../src/MediaEngine.Contracts/Playback/BookmarkSetDtos.cs) for time, optional end, chapter and EPUB locator. Match work first and asset or edition second. Reuse the Engine’s SameSpot, Close, Far and New comparisons and Incoming, Yours or Skip choices within the guide. Use AlignByChapter only after review. An ISBN, shared title or chapter number alone cannot prove exact placement. Keep ambiguous rows detached for review. An ebook and audiobook need an explicit mapping. Never infer a passage from percentage alone.
- Subscribe to WP4 confirmed position changes, scoped to session, profile, edition and guide revision. Resolve intervals and completed points locally. Separate appearance, spoken mention, credit and authored interpretation. Filter each article excerpt, relation and destination independently before delivery. Recompute on seeks and expiry, cancel stale requests and keep a reader’s open page stable while still withdrawing ineligible content. No continuous subtitle upload, face identification or AI requirement.

### WP9 — Portable guides and an optional Tuvima catalog (changes 5–6 and 15)

- Keep provider seed, installed edition and private edits as separate layers. Resolve stable scoped entity and relationship IDs with attribution, language, continuity and source revisions. Refresh the seed without replacing human work. Preserve competing interpretations with their provenance. A hosted shared article view and installed Explore pages use the same article, source and link model. A guide can exist without owned copies. Only authorized owned items appear in library grids.
- Register a versioned universe kind through the existing [import handler pattern](../../src/MediaEngine.Application/Import/BookmarkPackImportKindHandler.cs). Compose a manifest, entries, relations and per-title bookmark sets using [BookmarkPackArchive](../../src/MediaEngine.Application/Playback/BookmarkPackArchive.cs) validation and placement. Keep standalone bookmark files compatible and collection rule packs independent. Use portable IDs and edition evidence. Exclude media, subtitle text, local paths, artwork, private notes, profile data and secrets. Validate schema, checksums, sizes, expansion, paths and references before preview. Render text safely. Reject invalid packages without partial writes.
- Preview exact outgoing content and rights to redistribute it. For incoming files or catalog downloads, stage title matches, bookmark comparison and conflicts before atomic private install. Keep reviewed local placements separate from downloaded positions. Deduplicate by package ID, revision and digest. Show a three-way update diff against the prior revision, preserve local changes and support rollback. Never change playback progress, private bookmarks, access grants or canonical identities.
- Tuvima hosts an optional searchable catalog of versioned guides, with credited contributors, language, edition coverage, sources, licensing, moderation, reporting and withdrawal. Verify official package signatures before install. Keep draft, submission, review and publication separate. Match against the library locally. For this guide catalog send only explicit searches, selected download requests or reviewed submissions. Keep specialist lookups direct under WP20. Never send the library inventory, playback positions, questions or history for discovery. Catalog outages do not block ordinary Library use. Local guides require no membership. Respect shared material’s retention terms.

### WP10 — Connect evidence, events and story order (changes 1–6 and 11)

Keep each concept independently editable. Use stable IDs within a guide, with source IDs for verified provider links. One bookmark can support multiple claims, and one claim can cite multiple bookmarks. A guide must work with no provider identity.

| Record | Contents and behavior |
|---|---|
| Entry and credit | Preserve the original role label, work or episode, credited person and contribution. An optional reviewed link resolves the role to a character in a continuity. Support several performers for a role and several roles per performer. Keep author, narrator, actor, historical person and fictional portrayal distinct |
| Relationship | Directed endpoints, predicate, applicable continuity, source, confidence or review status, and optional start and end events. Retain conflicting sources separately. Never promote a contributor’s interpretation to a provider fact |
| Event | A named occurrence with participants and roles, location, explanation, optional date and continuity. A change may end one relationship and start another. Separate the time it happened from the moment the audience learns about it |
| Moment | A brief, independently spoiler-reviewed answer, evidence type, optional event, linked entries or relationships, citations and one or more bookmark placements. A mention, visible appearance, credit, narrative claim and commentary have distinct meanings |
| Placement | Reference the approved guide bookmark with its edition, range or locator. Keep verification status, reveal condition and optional edition-specific wording. Mark the corresponding placements independently when the text, cut, chapter layout or recording changes |
| Story | A title, introduction and ordered references to moments, with a short explanation for each transition. Preserve stable references during reorder. Reuse the moment across stories. A story can span works without changing catalog sequence or collection order |

- **Find what is usable first.** Audit a read-only sample of owned movies, TV episodes, EPUBs, page-based works and recordings. Per format record denominators and counts for usable credits, exact role pairs, confirmed entity links, sourced edges, available descriptions or verified article links, bookmarks that reopen correctly, and sessions reporting precise location. Record unknowns separately. Compare one rich and one sparse title per supported format. Use the existing local samples as examples only. No percentage target or whole-library assumption follows from the Ferrari sample.
- **Seed conservatively.** Use canonical title credits and trusted IDs in the correct work and language. The current [entry reader](../../src/MediaEngine.Application/ReadServices/UniverseContentsReadService.Thing.cs) can return authored, Wikidata or approved lore descriptions. Check separately for a verified Wikipedia sitelink before offering an external article. Never synthesize a URL from a display name or depend on downloading article text. Show uncertain alias, subtitle and identity matches only as review suggestions with evidence and accept, reject or keep separate actions. Keep accepted corrections through refresh.
- **Answer deterministically.** Intersect authorized, reviewed, spoiler-eligible placements with the current edition and position. Prefer an active scene or passage explanation, then an explicitly connected earlier moment, then scoped credits and verified relationships on request. For “last seen” require a marked appearance and trusted sequence. Say “last marked appearance” unless actual viewing is known. Deduplicate repeated cues. Name the source and offer a relevant earlier link. Avoid a stream of uninformative notifications. Returning to the live feed recomputes the answer.
- **Protect continuity and discovery.** A point unlocks only its explicitly reviewed excerpt. Use an interval for a scene, with a separate decision about retaining it in a recap. At a reveal, apply the newly established relationship to the appropriate story context. Before it, hide the change, any revealing reverse edge, explanation, thumbnail or transition. Require separate eligibility for other works and adaptations. When prior exposure is uncertain, use a reviewed standalone recap or omit that step. Never infer permission from ownership or story order. Full biographies and external links require independent spoiler review.
- **Edit in one place.** Reuse WP7’s draft, validation, revision and history mechanisms for single and batch changes. Offer a filtered list of unlinked bookmarks and a reverse list of affected stories before changing a shared moment. Distinguish editing all placements from overriding one. Allow incomplete private drafts. Block publication of dangling references, unreviewed timed claims and inaccessible dependencies. Revalidate a placement when the underlying file changes.
- **Keep the file small and self-contained.** Extend WP9’s manifest with story order, transition text, required moments, events, relationships, citations and portable placement references. Resolve transitive dependencies once and show exactly which ones will travel. Exclude unrelated branches and private or restricted material. Require an explicit fix or omission for a blocked dependency. Keep general content available when a local match is missing. Remap IDs on import without merging characters by name.

### WP11 — Make characters recognizable and deepen the text (changes 8–9)

- **Start with local data.** Join canonical cast to same-version provider credits by stable IDs. Keep unmatched role labels as candidates for new entries. Resolve character IDs already in title arrays before searching by alias. Check canonical person and relationship targets, including creator links to the people table. Never zip unrelated claim lists by ordinal. Keep a reviewed link between the literary character and their portrayal even when the adaptation is not owned. Do not add the adaptation to the library.
- **Resolve artwork at read time.** Apply permissions and spoiler rules first. Respect hidden pictures and scoped manual overrides. Prefer a verified portrayal for the active adaptation. Show performer headshots as labeled cast credits unless the user explicitly chooses them. Distinguish interpretations from verified depictions. Use bounded renditions and retain provenance. **Contributor JSON is text only.** Never include images, image links, asset IDs, model inputs or costs. Resolve permitted pictures separately on the receiving server. Pair member features with [staff controls for artwork and releases](../design/mockups/worlds-social/coverage-and-artwork.md). Only staff may inspect generation budgets or approve paid jobs.
- **Offer focused source review.** Prefer the title’s local synopsis, episode text, character descriptions, cast, named relationships and linked works. Separate verified claims, dated events, adaptation differences and editorial explanations. A short identification, a role in this story and one supported connection are separate editable fields. Source each assertion, including article language, revision, section, author or attribution link, license, review state and earliest safe placement. Preserve overrides and flag changed evidence for review. Keep unclassified text out of spoiler-safe answers.
- **Fandom is an optional enrichment source.** The [existing provider](../../src/MediaEngine.Plugin.FandomLore/FandomUniverseLoreProvider.cs) discovers candidate hosts via Wikidata P6262 and requests page metadata from approved sites. [Current settings](../../src/MediaEngine.Plugin.FandomLore/fandom-lore.settings.json) expose structured-only extraction. It returns no descriptions, mapped QIDs or relationships. Start with an editor-selected article link on an approved host, including Worlds without a provider root. Verify page identity, version and continuity. Only enable automated retrieval where allowed and tested. Use targeted requests with caching, backoff and source limits. Avoid site-wide crawling. Review aliases, infobox fields and short sourced excerpts independently. Plain-text editorial notes and links work when API access is unavailable.
- **Distribution and credentials.** Keep article links as the fallback. Check each community’s terms and content license, carry attribution and applicable share-alike terms through export, and treat image rights separately. Exclude material without a redistribution basis. See [Fandom’s reuse guidance](https://support.fandom.com/hc/en-us/articles/360035075654-I-want-to-reuse-text-or-images-from-a-Fandom-wiki). The current read path uses no embedded key. Never distribute a shared secret in a local Engine, client or guide. If an approved integration requires credentials, use the administrator’s secret store or a separately authorized hosted integration. See [RFC 8252 §8.5](https://www.rfc-editor.org/rfc/rfc8252.html#section-8.5).
- **Verify** one performer in two roles, one role with several performers, a book-only library, a narrator without a role, changed rights, a rejected fan claim, an edition-specific override, missing portraits and a spoiler-sensitive reveal. A rejected source or missing provider must leave local editing and lookup working.

### WP12 — Populate titles with AI off (changes 13–15)

Check service eligibility before scheduling hosted work. Run after identity resolution for new ingestions, repairs and explicitly scoped backfills. Reuse the [World enrichment scheduler](../../src/MediaEngine.Domain/Contracts/IUniverseEnrichmentScheduler.cs) where it accepts the identity. Add a work-scoped path for titles without a universe QID. Keep playback and initial availability independent of enrichment. A server with remote lookups disabled uses existing permitted metadata and cached material. Network access follows each connection’s policy. AI off invokes no model. Eligible World synchronization operates independently. Keep user-initiated offline imports available.

| Input | May populate automatically | Keep for review or exclude |
|---|---|---|
| Local metadata and authorized provider records | Canonical title, version, release, synopsis, contributors, episode order, chapter labels, approved artwork renditions. Generate direct lookup and credit links from typed fields | A synopsis mentioning two people cannot establish their relationship. Never parse a full plot as spoiler-safe |
| TMDB, TVDB and recording credits | Role labels and same-version person links using trusted IDs, confirmed portraits through WP11, explicit episode credits only | Ambiguous actors, recasts, duplicate names and role-to-entity links without evidence. No automatic central copying of descriptions, portraits or provider payloads |
| Wikidata | Resolve missing entity IDs already present in arrays. Read labels, aliases, types, sitelinks, qualified relationships and work links. Preserve direction, dates, rank, source and scope | Conflicting statements, ambiguous continuity and unqualified timing. Retain a readable placeholder on failure |
| Wikipedia | Follow the verified language-specific sitelink, check redirects and disambiguation, store a page reference and revision, optionally cache permitted introductory text with attribution | Long histories, bare name matches, inferred connections and spoiler safety need review. Text on a page does not confer rights to its media |
| Fandom or other specialist wiki | Discover an approved source, match a page ID and collect allowed metadata. Add per-site parsers only for permitted access and known templates | Aliases, affiliations, locations and story events from infoboxes are proposals until verified. Leave link-only when permissions, template semantics or continuity are unclear. Current Fandom support stops at WP11 metadata |
| Bookmarks, chapters and subtitles | Preserve personal positions and support local navigation. A completed cue may support a mention. Offer candidate references for authoring | No silent promotion of personal marks, scene appearance, speaker, motive, exact reveal time or cross-edition mapping |
| Approved World revision | When enabled, apply signed, rights-cleared, versioned fields from WP16 to a distinct source layer. Resolve local art and placement separately | Preserve conflicting local decisions, unresolved target editions and optional authored packs for review |

Use a source policy per field for local display, caching, model input, portable export, commercial redistribution and expiration. Unknown rights block the affected use. Keep license, revision, attribution and transformation lineage. AI paraphrasing does not clear a source restriction. Review provider contracts before a paid launch, including lookup identifiers. [TMDB’s FAQ](https://developer.themoviedb.org/docs/faq) distinguishes commercial use. Check [TVDB’s API terms](https://www.thetvdb.com/api-information) separately. [Wikidata structured data](https://www.wikidata.org/wiki/Wikidata:Licensing) and [Wikimedia text reuse](https://foundation.wikimedia.org/wiki/Policy:Terms_of_Use) have different conditions. [TextExtracts](https://www.mediawiki.org/wiki/Extension:TextExtracts) and [revision queries](https://www.mediawiki.org/wiki/API:Revisions) are potential retrieval mechanisms where supported. Apply WP11 community rules independently.

Deduplicate jobs by resolved work, edition, source revision, policy version and requested fields. Recompute only affected links after an identity change. Use a resumable queue, rate limits, cancellation and bounded retries. A missing optional fact is a gap in World Builder. Only a blocked or uncertain library identity belongs in Needs Review.

### WP13 — One vocabulary and stable identities everywhere (changes 13–17)

- Define one versioned Library and Tuvima contract for World, continuity, work, adaptation, edition, recording, episode, person, portrayal, character, place, organization, event, object, concept, story and placement. Reuse WP10’s directional assertions and citations in local editing, file exchange, AI drafts and the service. Every transport uses an explicit subset. A local database row is never a network payload.
- Issue immutable local IDs immediately. An unresolved character has a readable label, type, source, work, continuity and optional aliases. Reuse a source-specific stable role ID within that scope. Without one, retain the initial placeholder and its evidence for reconciliation. Different works can use the same name for different characters. A missing QID does not block relationships, bookmarks or publication of a reviewed original entity.
- Resolve in order using an existing mapping or redirect, compatible authoritative identifiers in a typed namespace, then work-scoped credit evidence. Names, translation, similarity and model suggestions produce candidates only. A verified same-work match may attach automatically. Keep book and screen portrayals linked through explicit adaptation or counterpart edges. Never treat a narrator as a character by default.
- Worlds in Social issues opaque permanent public IDs for accepted records. Maintain local-to-public mappings on each server, never transmitting local IDs. For new submissions use temporary references inside a single envelope. Normalize language tags, aliases, whitespace and identifier namespaces for comparison while preserving displayed spelling. Enforce uniqueness for authoritative IDs in their valid scope. Resolve concurrent new submissions transactionally. Recheck references, cycles and uniqueness when a mapping changes.
- Store an assertion as subject, controlled predicate, object or typed value, work, continuity, qualifiers, evidence, language where relevant, spoiler classification and revision. Deduplicate the normalized claim separately from its sources. Keep independent citations, editorial interpretations and rejected matches. Repetition of one source by several models is one source. Resolve conflicts per field with locked local overrides first, then explicit edition evidence and reviewed scoped claims. Surface unresolved contradictions without overwriting canonical title metadata.
- When a QID arrives later, attach it to the existing identity. Redirect a confirmed duplicate, preserve old references, reindex reverse links and retain a reversible merge history. A split replays affected assertions and returns ambiguous bookmarks for review. Never orphan an old pack or silently move a story to a different continuity.

#### Reconciliation rules for the Expanse example

| Decision | Rule | Result |
|---|---|---|
| Same submission? | Bind a random submission key to a digest of the authorized payload. Return the receipt on an identical retry. Reject reuse with different content | One review item even after a timeout |
| Same entity? | Match verified IDs within type and continuity. Compare aliases only to suggest a candidate. If two unkeyed ships arrive together, serialize candidate review for that World and recheck before assigning a permanent ID | No unconditional name merge. Preserve both if evidence is inconclusive |
| Same assertion? | Resolve redirects, canonicalize direction and role vocabulary, then compare subject, predicate, object or value, continuity, applicable work, period and material qualifiers. Use the novel as scope for a shared story fact. Keep recording positions in the placement layer | One assignment for “XO” and “executive officer” when verified equivalent. Separate assertions for changes over time |
| Same evidence? | Track source authority, work or page, revision and supporting section separately from the assertion. Group repeated references to the same underlying source. Record changed revisions without counting them as independent votes | Repeated AI outputs cannot inflate support |
| Genuine contradiction? | Group by the field’s cardinality rules excluding the disputed value. Compare overlapping scopes and times. An unknown period is ambiguous. Verify against the most specific eligible evidence and record reviewer rationale | Keep valid alternatives, quarantine unresolved claims and publish a superseding revision for a correction |

Check replays, simultaneous contributions, a later QID, mistaken merge reversal and delivery of the same correction twice. Verify that reverse links, search, story references and both spoiler modes converge. Never count a fact from the shared catalog sent back by another client as independent evidence.

### WP14 — Structured World enrichment through a selected connection (changes 14 and 16)

Use one capability and policy check for built-in, self-hosted and commercial connections. The AI integration owns transport, capability discovery, credentials, budgets and execution. World Builder owns evidence selection, schema, semantic validation and review. The metadata service reconciles public IDs and publishes revisions. Require an inference-only route with no tools, agent actions or implicit remote fallback. Treat an unverified downstream route as unknown and block local-only jobs. API key rules below apply to connections that require them.

Extend WP6 with a separate background job and consent. Use the existing [credential form](../../src/MediaEngine.Web/Components/Shared/Providers/ProviderCredentialForm.razor) and [Engine secret handling](../../src/MediaEngine.Api/Services/DataProtectionSecretStore.cs). Scope each connection to its authorized owner and selected libraries. An administrator may explicitly fund shared jobs. A personal key cannot fund server-wide ingestion by default. Keep raw secrets out of job records, logs, exports, backups that travel, prompts and Tuvima. Send credentials only to the selected provider over its authenticated API. Revoke queued work when access changes.

Support versioned adapters for [OpenAI Structured Outputs](https://developers.openai.com/api/docs/guides/structured-outputs), [Claude structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs) and [Gemini structured output](https://ai.google.dev/gemini-api/docs/structured-output). [OpenAI API billing is separate from ChatGPT](https://help.openai.com/en/articles/8156019). Negotiate a tested model and schema subset per adapter. Disable incompatible choices. Use the same semantic validator for any capable local model. No free-form fallback.

1. Check permitted local facts and available shared metadata first. Build a bounded evidence packet for one identified work and continuity, with temporary handles for known entries and citations. Include only approved public metadata and excerpts cleared for model input. Never send private writing, local IDs, media, book text, transcripts, personal bookmarks, paths, profile data or viewing history. Source retrieval is an Engine operation. A model has no unrestricted browsing, write or upload tools. Treat retrieved prose as untrusted data.
2. Request only missing fields. A model may reference supplied handles, propose a typed placeholder, provide a short introduction, propose a relationship, an event or an unresolved question. Require evidence handles for each positive assertion. Allow empty arrays or explicit unknowns. Do not let the model issue authoritative IDs, moderation decisions, rights grants, placement times or spoiler permissions.
3. Validate a strict bounded schema, typed references, allowed predicates, scope, language, evidence existence, policy and duplicate claims. Reject extra fields, invented citations and cross-work references. A source handle alone does not prove the statement. Compare against independent structured evidence. Only an exact corroborated fact may auto-fill an empty eligible field. Keep free text, inferred relationships and uncertain identities as attributed drafts. A generated answer to a companion question is never a fact source.
4. Stage a per-title diff in the existing editor. Apply accepted changes atomically with revision checks, history, rejection memory and undo. Preserve the source and generation method. A refusal, truncation, invalid response or timeout leaves the active World intact. Bound retries, reserve a per-job token budget, enforce daily and monthly limits before dispatch, show estimated versus reported costs, and suppress duplicate requests when evidence has not changed. Do not retry uncertain billable work automatically.
5. Test fabricated citations, prompt injection, wrong adaptations, exhausted budgets and revoked keys. Follow [OWASP secret management](https://cheatsheetseries.owasp.org/cheatsheets/Secrets_Management_Cheat_Sheet.html) and [prompt injection guidance](https://cheatsheetseries.owasp.org/cheatsheets/LLM_Prompt_Injection_Prevention_Cheat_Sheet.html). Check each provider’s current retention, region, input and output terms before enabling a connection or contributing derived facts.

Example model response for one title. The Engine supplied the book, Holden and two evidence handles. The ship has no supplied provider ID. This is a proposed local draft. Public contribution uses a different, much narrower envelope.

```json
{
  "schemaVersion": 1,
  "workRef": "work1",
  "continuityRef": "novels",
  "entries": [
    {"ref": "new1", "kind": "ship", "name": "Canterbury", "evidence": ["source1"]}
  ],
  "assertions": [
    {"subject": "holden", "predicate": "crew_member_of", "object": "new1",
     "role": "executive_officer", "evidence": ["source1"]}
  ],
  "introductions": [
    {"subject": "new1", "language": "en", "text": "The Canterbury is an ice hauler.",
     "evidence": ["source2"]}
  ],
  "events": [],
  "unresolved": ["Who else is confirmed aboard in this version?"]
}
```

Map ship to the controlled object subtype. Bind the assertion to the supplied work and continuity. On acceptance, show it on Holden’s page, the ship’s crew list, the book’s World section and the map through one stored relationship. No timing or live reveal follows from this response.

### WP15 — Contribute selected public facts safely (changes 15–17)

**Trust boundary.** Tuvima ID handles authentication and plan eligibility. Worlds in Social manages publication and manual selection. Library Services delivers approved revisions to eligible servers. Its write and read paths are separate from sign-in, backup, playback and ordinary Social posting. Reuse the bounded, no-redirect client pattern in [Tuvima ID registration](../../src/MediaEngine.Api/DependencyInjection/TuvimaIdServiceCollectionExtensions.cs). Introduce a dedicated service audience and short-lived, least-privilege tokens for read, submit and receipt management. Verify entitlement and authorization server-side on every operation. Never forward a sign-in assertion or an AI key. Use TLS, encrypt retained data at rest, isolate moderation access and rotate service keys.

**Contribution is off by default.** A completed ingestion, subscription, AI request or saved edit cannot enqueue an upload. Start with explicit per-batch review by the authorized contributor and the applicable server policy. Recheck consent, source rights and current revisions immediately before dispatch. Show the exact outgoing fields and the intended audience. Cancel pending work on withdrawal. Separate a credited guide publication under WP9 from a de-identified metadata contribution.

| Allowed in the first contribution format | Excluded at both ends |
|---|---|
| Contract version, public work and continuity references, approved public IDs, typed entity or temporary references, controlled predicates and qualifiers, language, approved source IDs and revisions, rights basis, AI-assisted flag, random single-submission nonce. For explicit bookmark submissions only, include the permitted edition locator and original public explanation described below | Local work or profile IDs, household or server identifiers, names of contributors, contact details, paths, raw URLs with parameters, credentials, prompts, responses, photos, artwork, titles from private collections, private text, device data, file or content hashes, subtitles, media, exact local timestamps, reading and viewing activity, personal bookmark positions |

- **Submit to Worlds** constructs a new public proposal only after preview and confirmation. Require free Worlds membership, chosen persona and current rights. Include public edition and work references, a cleared time range, chapter, page or passage anchor, evidence, spoiler boundary, original description and base revision. No private notes by default. Never serialize the source bookmark, personal history, inferred tastes, transcript, progress or local identifiers. No automatic promotion from Shared or Library. Keep public persona credit separate from the private receipt. A report can challenge timing, text or spoiler safety.
- Build a fresh allowlisted object locally. Never redact a database dump. Resolve references to approved public sources. Permit a new public label only when matched to a reviewed public source span. Unverified custom names, free text and personally sensitive claims about real people stay local by default. Restrict public person records to supported public credits and approved public evidence. Do not strip the identity of the actor a public credit describes. Treat contributor identity separately. Exclude private people and private media completely.
- Check both client and server for unknown fields, hidden markup, control characters, unsafe identifiers, personal data and embedded secrets. Reject uncertain content before upload. Revalidate without retaining rejected bodies. The first version excludes open-ended prose, raw bookmarks and timings. Longer original articles and edition-specific guide positions require the separately reviewed publishing process. Public summaries can be composed from approved claims with deterministic templates or by a licensed editorial process.
- Authenticate at Social intake and strip account and network metadata before passing the normalized payload to review. Keep operational security records separate, minimized and access-controlled. Never log payloads, query strings or per-account title histories. Define retention, deletion, backup expiry and abuse investigation procedures before the pilot. Propose at most seven days for restricted gateway logs and 30 days for unreviewed submissions, subject to review. Disclosure must acknowledge possible IP, timing and rare-title correlation. Do not promise complete anonymity. Test re-identification risk using [NIST SP 800-188](https://csrc.nist.gov/pubs/sp/800/188/final).
- Return a random receipt with separately stored proof of control for status, correction and withdrawal. Keep receipt secrets outside the public graph. Rate-limit submissions, validate size and schema, reject replay, quarantine conflicts and require evidence and moderation before publication. AI output alone is never evidence. An accepted fact needs a permitted source and a recorded decision under the review policy. Reject unlicensed republication, fabricated biographies and duplicate voting. Initially require human review for every public change.
- Withdrawal removes pending material and the contributor’s evidence from the service. Re-evaluate independently supported facts. Publish a correction or tombstone for unsupported claims. Propagate removals to connected clients on refresh. Explain that independent offline exports cannot be recalled. Provide a public issue and takedown process even without a receipt.

### WP16 — Operate the Worlds app inside Tuvima Social (changes 15–17)

**Service boundary.** Worlds in Social owns the community UI, public graph, contributor attribution, review, signing, publication, withdrawal, choice ledger and manual downloads. Library Services consumes approved releases for managed synchronization. Keep these authorities separate even when serving identical bytes.

**Shared page and review history.** Give every accepted work a stable shared page for eligible readers independent of World membership or local ownership. Attach edition, recording, episode and continuity claims at their correct scope. Render approved revisions with public evidence links and a field-level change log. Keep contributor accounts, private review messages, receipts and individual server activity out of the public history. Route reports and suggested corrections through WP15. Do not accept unrestricted wiki text through the structured contribution endpoint.

Each suggestion references the target record and the revision it was based on. Preserve independent proposals. Require a fresh comparison if the same field changed before approval. Reviewers may request evidence, reject, approve or supersede with a reason. Publish approved changes as signed immutable revisions. Undo by publishing a corrective revision, with redaction of withdrawn or unsafe content in served history. Test concurrent edits, an incorrect edition, a rejected change, a withdrawn citation and a local override.

**Membership and access.** Free community review and earned selection use the contributing persona. Automatic delivery uses the owner’s separate Tuvima+ entitlement. Neither implies the other. A subscriber needs a qualifying acceptance to choose a manual download. A guest needs only ordinary access to the covered server and title. Verify grants under the [linked-server contract](../contracts/self-hosted-apps-contract.md#6-plan-proof).

**Choice ledger.** Record a unique qualifying acceptance ID, persona, source change, revision and +3 grant in one transaction. Count substantive additions, meaningful corrections and new evidence, including approved bookmark submissions. A receipt, pending review, duplicate, minor formatting edit, vote, reputation score or rejected submission grants zero. Merge duplicate evidence before awarding. Show available choices, selected Worlds and attribution history. Never preselect the edited World.

For a first selection, atomically check the persona’s balance and insert a unique (persona, stable World) selection with a single debit and retryable download receipt. Serialize concurrent final-choice requests. Replays, redownloads, renamed Worlds and all later manual revisions of that selection cost zero forever. Keep selections and uncapped unused choices indefinitely through membership changes. Apply ordinary access and required rights removals. A correction or withdrawal updates the publication and records its reason. Preserve attribution history and separate abuse adjudication from good-faith corrections.

These routes are proposals. No live service or entitlement is assumed.

| Operation | Example route | Contract |
|---|---|---|
| Services · capabilities and index | `GET /v1/worlds/index` | Supported versions, public ID mappings, edition coverage, available revision, rights flags, index generation and incremental cursor. No per-household search |
| Services · managed refresh | `GET /v1/worlds/{world}/manifest` | Only for local matches. Scope to authorized server, locale and known revision. Unchanged, updated, withdrawn or denied |
| Services · download | `GET /v1/worlds/{world}/revisions/{revision}` | Signed full package or delta including eligible bookmarks, changes, redirects, removals and rights |
| Social · submit | `POST /v1/worlds/contributions` | WP15 proposal and idempotency key. Return a receipt only |
| Social · status or withdrawal | `GET` or `DELETE /v1/worlds/contributions/{receipt}` | Proof, status, reason, correction history and withdrawal |
| Social · choices | `GET /v1/worlds/choices` and `POST /v1/worlds/choices/{world}` | Persona balance and selections. Select or retrieve a release under one idempotency key. Include all applicable approved bookmarks |

- Store normalized entities, external identity mappings, typed claims, independent evidence rows, licensed text variants and revision history separately. Index by public work and stable World ID. Publish a bounded work-specific selection first, with references to the wider graph. Cross-check claims against the correct film, book, episode or historical context. Never let a new edition overwrite another edition’s explanation.
- Match the signed lightweight index on the Library server after identity resolution. Request only the selected public release references. A request may reveal an individual World. Minimize logs and never assemble household inventories. Keep priority, active-title status, progress, private searches, file hashes and inferred tastes local.
- Verify publisher signatures, key rotation, digest, schema version, base revision, size and references before atomic install. Reject downgrades except explicit rollback. On mismatch fetch a full compatible snapshot. Cache negative lookups briefly. Apply backoff and retry limits. Timeouts, expiry and service outages leave regular ingestion and local editing intact. Never substitute a paid model call on a failed lookup without separate consent.
- Store the received layer separately. Apply local visibility, language, spoiler, profile and title permissions on every read. Honor source withdrawals while retaining independent local edits. An update may propose a better match for a placeholder. Preview conflicts and preserve the previous valid revision for recovery. AI-off clients can use permitted cached or manually imported facts without running a model. Identify assisted contributions and allow exclusion of generated prose.
- **Pilot gate.** Resolve the same work on independent servers with disjoint accounts. Submit competing placeholders, aliases and a disputed link. Approve one identity, publish a correction and verify both installations converge without leaking provenance about contributors. Record duplicate rates, rejected claims, correction latency and coverage on the test corpus. Collect no per-user engagement data to prove usefulness.

<a id="wp17--deliver-one-experience-across-three-repositories-changes-1820"></a>

### WP17 — Deliver one experience across four repositories (changes 18–20)

Pin versioned example messages in Library with synthetic fixtures for all four owners. The operations are design contracts. Do not provision services, enable managed jobs, issue production credentials or turn on commercial access in this phase.

| Repository and responsibility | First deliverables | Evidence for acceptance |
|---|---|---|
| `tuvima-library` · the public client | Engine jobs after trusted ingestion and backfill, public ID mappings, local source layers, permission checks, signed revision validation, pending submissions, receipt store and change history. Dashboard uses the existing editor, Connections, Sources, comparison, rollback and spoiler-aware companion | Ordinary title use needs no Tuvima ID. Automated delivery needs signed eligibility. Free submission needs a distinct contributor grant. A stale response cannot change the active edition. A failed refresh preserves allowable data. A local correction survives an update |
| `tuvima-social` · Worlds | Community identity registry, scoped graph, submissions, attribution, moderation, acceptance ledger, choices and manual delivery | Publish each approved revision once. Issue correction and withdrawal revisions with evidence history |
| `tuvima-library-services` · managed distribution | Signed catalogue index, release distribution, change cursors, entitlement enforcement and retry behavior | Validate the owner grant on every managed request. Reuse immutable releases without storing household inventories or caching specialist data |
| `tuvima-id` · eligibility and credentials | Register the service audience and feature permissions, evaluate the linked owner’s membership, issue a narrowly scoped service credential, publish verification keys, signal entitlement changes and define revocation behavior | Verify both Support plans, a free guest on an eligible server, wrong audience, invalid proof, expiry, suspension, unlinking and unavailable ID. No title identifier reaches ID |

**Proposed ID exchange.** Use the existing [linked-server agreement](../contracts/self-hosted-apps-contract.md#6-plan-proof) for registration, signed plan proof, refresh after plan changes and local eligibility display. A valid local proof alone cannot authorize managed downloads. Add a separately versioned grant for the authenticated linked server. The Engine requests a short-lived credential for the Library Services delivery audience and a minimal set of scopes. ID sees the requested benefit and server binding, never the lookup body. Specify issuer, audience, opaque service-specific subject, expiry, token ID, grant version and allowed operations in the contract. Do not send a long-lived Library credential to a provider.

- Separate member browsing, selection, review, submission, receipt management and managed server delivery. Never exchange a Social persona credential for an owner grant. Tuvima ID verifies identity and entitlement without receiving media IDs, inventories, bookmarks or editorial history.
- Validate the signature, issuer, audience, expiry and operation at Services. Rotate keys with overlap. Refresh once on expiry, stop retrying a denial, and bound offline grant validity. On suspension or unlinking invalidate active grants via a revocation signal and refuse renewal. Require a current grant for writes. When verification is unavailable, pause hosted operations whose authorization cannot be proven. Distinguish temporary failure from loss of eligibility.
- Library checks the acting profile before every local read or mutation. Services rechecks access on every hosted call. Bind a receipt to an independent secret so a person can request withdrawal after lapse without retaining a contributor identity on the public claim. Define the recovery process for lost receipts before launch.
- Contract tests run against synthetic requests and responses in all four repositories. Pin the compatibility version and test the preceding client version. Rehearse additive readers and disabled endpoints with simulated grants. Roll back the capability independently of ordinary provider ingestion. No deployment is part of this plan.

### WP18 — Align independent installations at scale (change 19)

**Canonical records.** Assign a permanent public ID once. Keep the work, adaptation, edition, episode, recording and local file distinct. Store localized labels and aliases separately from identity. Preserve submitted scripts and spellings. Use Unicode normalization, language-aware comparison and whitespace cleanup for candidate search only. Version the controlled type, predicate, direction, inverse, cardinality and qualifier dictionary. Unknown terms remain proposals until reviewed. Use portable source namespaces, explicit ID scope and typed units. Preserve uncertainty in dates and ordering.

**Write path.** Resolve public redirects, validate source permissions and compare candidate IDs in the correct continuity before inserting a claim. Bind retries to an idempotency key and body digest. Enforce database uniqueness for compatible authoritative identifiers and normalized claim keys. Use separate unique keys for evidence. Never use an installation ID, file hash, display title or AI confidence as a public identity. Concurrent writes that lose the insertion race reread the winner. Serialize unkeyed candidate decisions within a bounded work and entity scope. Avoid a global write lock.

| Input | Canonical result | Exception |
|---|---|---|
| “XO” and “executive officer” on the same ship and period | One role assertion, source wording retained where allowed | An unfamiliar abbreviation enters review |
| Repeated quote, copied wiki, AI pass or a downloaded record sent back | Link to the original evidence lineage once | Ten thousand clients do not create ten thousand independent sources |
| Two different assignments | Keep separate when the ship, period, edition or continuity differs | Overlapping mutually exclusive claims enter a dispute. Preserve the supported version or withhold the disputed field |
| A verified external ID appears later | Attach it to the existing public record and publish a redirect if needed | On a collision, compare both records and dependencies before a reversible merge |
| Same episode under different broadcast orders | Map the provider episode identity and preserve each numbering scheme | Never equate episodes by season and number alone |

**Review operations.** Group suggestions by affected identity and claim. For authorized stewards show the material difference, source lineage, rights, continuity, submission count and affected titles. Prioritize safety and removal requests, then identity conflicts, then ordinary improvements. Keep popularity separate from truth. Follow [the web review policy](../handoffs/world-community-review.md) for scoped assignments, independent consensus, AI triage, appeals and audited rules. Require two independent stewards for wide merges and splits. Record reason codes, evidence and the previous revision. Rate-limit abuse at intake and separate contributor reputation from published provenance. Do not route these cases to Library’s ingestion Needs Review queue.

**Read and recovery.** Publish a signed manifest per work, locale and revision, plus bounded changes for affected entities. Include schema and vocabulary versions, base revision, redirect map, deletions, digest and rights deadlines. Exclude user-specific playback and spoilers from shared packages. Library filters before delivery to each profile. Detect out-of-order or missing deltas, reject stale writes, resume from a verified snapshot and atomically rebuild affected search, map and family projections. A split remaps only proven links. Preserve unresolved local bookmarks for review.

**Scale rehearsal.** Simulate 10,000 clients adding the same work, with retries, two concurrent placeholder proposals, translated aliases, revoked rights and an offline client returning after several revisions. Prove one accepted identity per verified scope, one copy of each independent claim, no cross-user data and no failed local playback. Compare resulting public graph digests for clients on the same eligible revision and locale, excluding their private overlays. Measure queue delay, correction propagation, false merges, rejection reasons, release size and origin calls using synthetic traffic. Set service targets from the measured pilot before launch.

### WP19 — Decide what the service may keep (changes 19–20)

**Launch rule.** Start with independently cleared, structured facts and original contributions covered by explicit terms. A license for the self-hosted app does not automatically authorize a paid intermediary, redistribution or permanent storage. This is a product risk assessment. Obtain and record legal review for applicable markets, contributor terms and each provider agreement before enabling the affected operation. No commercial agreements were verified in this review.

**World release contract.** Social publishes the approved World ID, revision, base revision, provenance and per-field distribution rights. Each included bookmark carries its own stable ID, scoped work, edition reference, verified locator, spoiler gate, attribution, revision and correction or withdrawal state. Validate manual export, managed delivery, local display and offline retention separately. Unclear permission excludes a field. An approval never grants media access. A contributor choice covers all applicable approved bookmarks and updates. Cancellation alone does not erase licensed copies.

**Separation and recovery.** Social stores grants and selections independently of the contribution payload. Services stores reusable World revisions and minimal delivery state. Library retains the private source, review decisions and local mappings. Never retain household inventories, taste profiles or playback activity in the community dataset or distribution service. Replay tombstones on restore and on manual import, invalidate stale labels and Lens cues, keep revision history without withdrawn payloads and preserve separately authored records.

| Source | Proposed first release | Retention and release condition |
|---|---|---|
| [Wikidata structured data](https://www.wikidata.org/wiki/Wikidata:Licensing) | Prefer scoped identifiers and structured CC0 claims. Retain revision and references | Eligible for durable reuse after confirming namespace and applicable rights. Do not extend CC0 to linked articles, artwork, third-party payloads or personal data. Observe [API usage rules](https://foundation.wikimedia.org/wiki/Policy:Wikimedia_Foundation_API_Usage_Guidelines) |
| Original community facts and explanations | Accept structured claims under a versioned contributor agreement. Review original prose separately | Require authority to contribute and explicit terms for commercial hosting, modification, attribution, distribution, retention, offline copies and export. Record grant version and withdrawal policy. Until agreed, allow private drafts and exclude submissions from public release |
| [Wikipedia and Wikimedia text](https://foundation.wikimedia.org/wiki/Policy:Terms_of_Use) | Prefer verified article and revision links. Keep imported prose separate | For permitted excerpts or adaptations preserve source, authorship or history link, changes, license and required [share-alike terms](https://creativecommons.org/licenses/by-sa/4.0/). Review imported exceptions and each image separately. Exclude material whose obligations cannot travel with every authorized copy |
| [Fandom communities](https://support.fandom.com/hc/en-us/articles/360035075654-I-want-to-reuse-text-or-images-from-a-Fandom-wiki) | Link to approved pages first. Check site access rules separately from reuse rights | Confirm the specific wiki, page, source history, license and commercial compatibility. No blanket image, automated extraction, AI or redistributable text permission |
| [TMDB](https://developer.themoviedb.org/docs/faq) and [TheTVDB](https://thetvdb.com/tos) | Existing eligible provider integrations stay direct. No hosted relay, shared cache or catalog import assumed | TMDB directs commercial projects to licensing. TheTVDB limits API use to the authorized product and restricts redistribution. Obtain provider-specific authorization for any hosted usage, lookups, pooling, attribution, retention and post-termination handling. Check [TheTVDB attribution](https://thetvdb.com/api-information) too |
| Subtitle providers, including OpenSubtitles | Use only the user’s permitted provider path. Hosted commercial access and reuse remain unverified | No shared subtitle search cache, files, dialogue, translations, download URLs or transcript-derived catalog. Do not treat an individual login or API key as a multi-user grant. Review search and download agreements separately |
| Private files, bookmarks and AI-assisted drafts | Remain local unless a separate, eligible original contribution passes review | Never import raw private material into the catalog. No automatic grant for extracted facts, model output, summaries, translations or embeddings. Check input permissions, provider terms, output rights and provenance independently |

**Rights ledger.** Keep a source policy and version on every claim, label, explanation, translation and image. Record the source revision, allowed operations, territory, audience, attribution, grant evidence, time of retrieval, mandatory refresh, expiry, deletion deadline and expiry behavior. Use separate decisions for direct display, routing, temporary cache, shared cache, permanent catalog, search, AI input, distribution, offline retention and export. Deny unknown uses. Apply the most restrictive applicable obligations across dependencies. A separately sourced replacement must be independently supportable.

**Retention lifecycle.** Check at collection, transformation, approval, release, read and export. Do not put revocable material into an immutable release or unrecallable pack if the agreement requires recall. Serve it separately with a bounded lease only when allowed. Store public identifiers and evidence pointers only where permitted. Refresh does not extend a grant without authority. On notice, expiry or policy change, stop serving affected data, quarantine dependent outputs, remove or rebuild caches, search, previews and current bundles, issue signed withdrawals and collect purge results. Never serve past a hard deadline while offline. Where purge obligations cannot be met, do not ingest that material.

Store a content-free audit record where authorized. Exclude restricted content from backups unless the agreement permits a bounded backup lifecycle. After restore replay withdrawals and validate deadlines before reopening access. Keep personal edits that have independent rights. Distinguish removing a contribution from revoking an already granted license. Explain the limits of recall before submission. Test attribution offline, mandatory refresh, termination, mixed-license exports and removal during an outage.

### WP20 — Keep provider delivery separate from World Builder (changes 18 and 20)

**Direct provider contract.** Library connects directly to specialist metadata, artwork and subtitle providers under their own configuration and policies. No centralized metadata cache, unified provider endpoint, pooled quota, server-side credential forwarding or proxy fallback. Keep World Builder usable with zero providers. A World update cannot trigger a provider search or subtitle download. Keep [the provider handoff](../handoffs/library-services-provider-access.md) aligned with [P3](https://github.com/Tuvima/tuvima-library-services/blob/main/provider-access.md).

**Interface between Library and Services.** Consume only permitted fields and stable public IDs. Preserve origin, credit, policy revision, freshness, expiry and withdrawal state. A downloaded World remains a separate source layer. Services delivers signed World releases, never a response cache for third-party records. Match against the index locally, use the smallest missing delta, and distinguish denied, ambiguous, missing, unchanged, withdrawn and temporarily unavailable outcomes. No silent provider or model substitution.

**Before launch.** Exchange sanitized capability examples, response and error fixtures, withdrawal cases and compatibility results. Test local use with no provider, no network, no entitlement and AI off. Capture simulated requests for existing and newly ingested titles and reject any inventory, playhead, personal IDs, notes, taste signals or provider credentials. Test mismatched audiences and blocked operations. Keep commercial switches off until rights, cost, security and operational reviews explicitly approve rollout.

### WP21 — Extend the editor and keep one shared authority (change 21)

Reuse the [existing editor](../../src/MediaEngine.Web/Components/Editor/EditorPopover.razor), [World navigation](../../src/MediaEngine.Web/Components/Editor/EditorUniverseRail.razor), [entry kinds](../../src/MediaEngine.Contracts/Editing/EditorUniverseThings.cs) and WP7 collection launcher. Keep existing field, picture, matching, validation, history and save behavior. The six sections describe the World context. Do not add six tabs to every title or replace the existing Bookmarks or Companions tools.

| Responsible component | Authoritative data and behavior |
|---|---|
| Tuvima Social · Worlds | Global IDs, scoped external mappings, published vocabulary, approved entities, portrayals, relationships, events, stories, approved edition references, public evidence, licenses, moderation, redirects, splits and signed revisions |
| Library Services | Owner-authorized World index and managed release distribution, staggered refresh and transfer recovery. No community judgments or specialist provider cache |
| Library Engine · private state | Local work and asset mappings, personal and household overrides, unpublished entries, original artwork, drafts, exact bookmark placements, local spoilers, progress, consent, conflict history and receipt secrets. No centralized copy by default |
| Library Engine · replaceable cache | Authorized shared records and media renditions where permitted, revision manifests, expirations and indexes. Discard and rebuild without losing local work. No independent global identity registry or moderation queue |
| Dashboard and phone | Editor navigation, previews, source and audience labels, staged changes, comparison and recovery controls. Render only the projection authorized by the Engine |
| Tuvima ID | Server eligibility, proof lifetime and service authorization. No media identities, draft contents, bookmark positions or contributor history |

Centralize public reconciliation in the Worlds app. Local IDs remain valid for drafts and private entities, including custom Worlds. Only the Worlds app assigns or merges global identities. A downloaded redirect updates local references without replacing private IDs. If an inline creation races a catalog update, show the two records and let the editor rebind all staged references before saving. A missing shared record may remain a private placeholder.

Use one draft across the navigation trail. Track temporary IDs, dependencies, evidence, original revision, changed fields and audience. Validate permissible subject and object types, inverse labels, role, period, continuity, title, source and reveal separately. Save a selected local scope atomically with optimistic concurrency. Return field-level conflicts for comparison. Never leave a partial crew, duplicate reverse edge or orphaned event on retry. Preview with the same permissions and spoiler logic as the live projection.

### WP22 — Isolate personal, household and community edits (change 22)

- **Personal.** Key drafts and overrides by profile, World, entry and field or assertion. Derive the actor from the authenticated profile. A private author can copy eligible selections to a larger audience only with permission. Never let an administrator use a different profile ID to enumerate a private draft through an editor, export, search, history or preview route.
- **Household.** Require Library-level edit authority and current access to every dependency. Record audience, author, revision and target scope. Recheck dynamic membership and title access per reader. Withdraw a dependent field when its source falls out of scope. A personal draft stays separate from the saved household copy.
- **Community.** Require the WP15 submission permission, a confirmed selection and a fresh preview of the allowed envelope. Validate again at dispatch. Stage no automatic sync of local revisions. A batch save never implies a submission. Keep local saves independent of the network result. Use a receipt and idempotency key on retry. Separate credited story publication under WP9 from the structured fact workflow. At launch require independent authorized human approvals for new facts. Later allow separately validated, narrow structured rules. AI has no approval authority.
- **Resolution.** Check entitlement, profile, audience, title, rights and spoilers before projection. Apply eligible personal overrides above household overrides above approved shared fields above permitted local seed values. Preserve explicit suppression separately from inheritance. An override cannot grant access, undo a withdrawal or expose a hidden endpoint. Resolve relationships by stable assertion identity. Build inverse links, counts, search and map paths from the resulting graph. Never let a deleted or hidden value reappear through a weaker source.
- **Updates.** Compare the previous shared base, current revision and local override. Apply unrelated updates, preserve locked fields, show conflicts per audience and let that audience’s editor retain, reconcile or reset. Rebind an approved suggestion to its public ID only after a verified match. Keep independent local work and remove restricted dependencies on withdrawal.

### WP23 — Enforce the Tuvima+ boundary for hosted operations (change 23)

Classify each action by destination, not by screen. Local edits, user-configured inference, stories, graphs, local file exchange and the phone companion use normal profile permissions. Enforce dedicated service permissions for Tuvima-hosted operations. Check the server grant separately from profile access, publication consent and provider billing. No shared repository or service connection is needed to create a local identity.

| State | Authorized behavior |
|---|---|
| No paid access | Local generation, editing and existing file import stay free. Members may submit. Contributors select or update manually. No managed synchronization |
| Active or seven-day grace with valid authority | Owner covers all authorized users, including guests. Honor opt-ins, profile permissions and per-World pauses. AI and contribution stay independently optional |
| Service unreachable with valid proof | Allow authorized local operations on permitted cached material until the earlier applicable deadline. No new remote calls without their own valid authority |
| Proof expired or unverifiable with no valid prior proof | Pause hosted operations and show verification status in Settings. Keep local records active |

Recheck authorization at dispatch, on return and before applying a hosted result. Invalidate stale responses and subscriptions after access loss. Expire restricted fields in every projection without losing independent local work. On renewal refresh rights and compare revisions. Never resume spending or publishing implicitly.

Migrate existing local entries, placements and visibility rules in place. Linking a server neither submits the catalog nor changes its audience. A file can carry permitted original work, never a service credential, rights extension or membership grant.

**Settings.** Explain planned Tuvima+ features before purchase. Keep commercial controls inactive before launch. After activation, unlock eligible owner controls without changing user permissions or enabling AI. Hosted inference remains deferred.

### WP24 — Native local assistance (change 24)

1. Run after normal ingestion, on explicit selection first. Index permitted chapter headings, credit aliases, text and timed captions locally. Compare ordered sections and neighboring anchors, accounting for front matter, split tracks, abridgments and different cuts. Rank moments that answer a question, introduce a person or change a relationship. Merge repeated mentions. Show why each candidate matters. A mention alone proves neither presence nor allegiance.
2. Use existing timings first. Where speech is needed, decode only a chosen window into transient local audio. Connect [the transcription interface](../../src/MediaEngine.AI/Whisper/IAudioTranscriptionService.cs), map segment times back to the recording and compare nearby words and names against the selected passage. Flag homophones, ambiguity and contradictory evidence. A search may miss the passage. Offer manual placement or an explicit wider search. Never align adaptations by percentage.
3. Keep private text and speech inside the Engine. A separate built-in-only path may process short permitted spans with temporary references under WP14 validation. Require human confirmation for facts and separate confirmation for edition anchors. External connections retain the public packet limits. Discard audio and transcript scratch data on completion, cancellation or crash recovery. Remove file paths from Whisper logging before rollout.
4. Start with one background job and a proposed ceiling of three 30-second windows per search. Show processed seconds and allow cancel. Yield to playback, support idle-only work and checkpoint completed sections without retaining raw excerpts. Cache decisions by evidence revision, model and edition. Repeat runs skip unchanged work. Measure memory, elapsed time, playback stalls, false matches and accepted results against the AI-off baseline on modest hardware before enabling unattended batches.

### WP25 — Free contribution pilot (change 25)

Social owns intake, attributed review, signed publication, corrections, withdrawal and the WP16 ledger. Require explicit confirmation for submissions from Library and apply server policy. Web contributors need no server. Free participation requires no paid plan. Commercial synchronization is a separate disabled capability.

Use WP15’s explicit bookmark format and structured claim allowlist. Never upload a local bookmark database. Deduplicate using public work, continuity, evidence, edition and placement. Preserve independent evidence. A qualifying approval earns three choices once. A submission receipt never grants a download. Publish corrections and tombstones with the affected World. A withdrawal does not erase an independently authored personal bookmark.

### WP26 — Deliver accumulated revisions (change 26)

Library Services delivers approved, signed revisions under the linked owner’s grant. Match the index locally for existing and new titles in selected libraries. Prioritize active titles locally and queue bounded, resumable work with no monthly quota. Stagger daily incremental checks, allow **Update now**, pause and resume per World. Skip ambiguous matches. AI is optional. Never debit manual choices.

Verify signatures, rights, base revision and content before atomic apply. Include all applicable approved bookmarks. Advance last-update date, optional history and cursor only on success. No revision transfer when unchanged. Retry interrupted work idempotently. Apply mandatory removals independently of optional refresh. Continue through eligible seven-day grace. At expiry stop automation, retain permitted Worlds and bookmarks, then fetch only missing changes on renewal, respecting pauses and intervening manual imports.

### WP27 — Local alignment during ingestion and playback (change 27)

Library owns the [edition map, local cache and scheduling rules](../design/mockups/worlds-social/alignment-and-demand.md#engineering-handoff). Deliver A2 first for structural indexing and safe lookups, then A5 for resumable verification and playback-aware scheduling. Use WP24 for local speech permission. No community service, provider key or generative model is needed. Share evidence only between authorized uses of the same editions. Keep each profile’s progress, bookmarks and undo history independent.

### Delivery order and review gates

| Stage | Deliverable | Proceed when |
|---|---|---|
| 0 · Service boundary | Separate local and hosted operations before enabling the service (WP17, WP23) | An unlinked server can build and use the ship independently. Denied service access stops hosted work only |
| 1 · Useful without contributions | Coverage audit, common identity contract, AI-off ingestion, credits, portrait fallback and sourced relationships (WP1–WP3, WP5, WP10–WP13) | A sparse title answers a real credit question. A richer one explains a supported connection. Missing facts stay unknown |
| 2 · One complete story | Create and reopen two linked moments from real bookmarks. Use a movie and an EPUB to prove time and passage handling. Export the story and open it in a second unlinked library (WP7–WP10, WP21–WP22) | Another person understands what changed and can inspect the evidence without receiving private data |
| 3 · Other formats and safe playback | Review optional article sources (WP11). Validate episode order, recordings, pages, edition comparison, local revisit and phone follow (WP4, WP5, WP8, WP10) | Test one supported and one mismatched copy per format. Enable live context only for clients that pass position and access tests |
| 4 · Local launch | Ship eligible file exchange, local alignment and native opt-in assistance independently of hosted work (WP9–10, WP14, WP24, WP27) | An offline server passes changes 24 and 27. A second server can import a permitted file and retain its own edits |
| 5 · Launch pilot | Open Worlds in Social after the intake and export checks (WP15–19, WP25) | Demonstrate persona-bound earned downloads, a denied download, manual reimport, withdrawal and rollback |
| 6 · Boundary rehearsal | WP19–20 with synthetic releases and simulated grants | Verify direct provider isolation, minimal requests, required removals and no live commercial traffic |
| 7 · Future Tuvima+ launch | Separate approval for managed distribution (WP23, WP26) | Existing and new titles converge with AI off. Check interruption, owner coverage, local overrides and cancellation |

Keep both AI features independent of the other gates. Defer public hosting until the file exchange proves a guide is useful to someone other than its author. Confirm the World distribution permission contract, licensed inputs, retention and moderation ownership before launch.

## Delivery and acceptance checks

1. **Identity and presentation (WP1–WP2).** Compare the two Tolkien identities, a shared-ID series, a single film and a plain collection. Verify deep links, profile filtering, count and grid parity, artwork fallbacks and accessible names. Confirm no regression in ordinary collection or series editing.
2. **Authoring and exploration (WP3, WP7).** Create *After the Collapse*, add the film and book, save a connection and reopen after restart. Repeat with dynamic membership, conflicting edits, member removal, disable and re-enable, copy, backup and restore. Check the original provider records remain unchanged. Test a second profile with partial access and one with none.
3. **Phone without AI (WP4–WP5, WP7).** Follow the film on a separate phone and player. Switch between two guides and back to film facts. Test two simultaneous players, pause, seek, rewatch, stale responses, a different cut, stop, profile switch, disconnect, rule changes and access revocation while reading a note. Confirm zero unauthorized answers, future cues, player changes or AI calls. Repeat with a film lacking any guide. Record unsupported players and evidence gaps.
4. **Optional assistance (WP6).** Ship independently of the core guide. Verify consent, minimum outbound payloads, refusal of unsafe answers and provider failure handling with test doubles. Repeat the no-AI checks with models installed but disabled.

5. **Bookmark authoring (WP7–WP8).** Save a moment, link it twice, edit the source bookmark, then delete the guide link. Verify independent lifetimes and no private note leakage. Repeat for a film range, audiobook chapter and EPUB location. Test exact and different cuts, a mismatched edition and a spoiler reset.
6. **Distribution (WP8–WP9).** Round-trip a guide into a library with different local IDs. Test skipped placements, missing titles, malformed archives, repeated installs, update conflicts and rollback. Verify no publishing or background catalog traffic on local use.

7. **Story usefulness (WP3, WP5, WP10).** Give someone unfamiliar with the guide two linked moments. Ask who is involved, what changed, how they know and where to revisit it. Repeat before the second reveal, with a missing edition, after a flashback and after exporting only that story. Fail if the interface answers only with a name and position, invents a missing connection or reveals the future.

8. **AI-off ingestion (WP12–WP13).** Run the eight scenarios in change 13 with empty caches, warm caches and disconnected sources. Repeat as a backfill. Validate source attribution, protected text, placeholder stability, conflicting versions and zero inference calls. Compare entity and relationship IDs across reruns.
9. **Structured enrichment (WP6, WP14).** Submit the same permitted packet to provider test doubles. Verify correctly linked fields, partial rejection, provenance, cost ceilings, no cross-profile access, no automatic sharing, cancellation and undo. Validate any live provider only with synthetic input, explicit consent and an approved budget.
10. **Independent installations (WP9, WP13, WP15–WP16).** Test read only, contribution only where permitted, both and neither. Inspect outbound requests, persisted data and logs with seeded fake personal data. Reject leakage, replay, duplicate IDs, a poisoned update and forged signatures. Verify signed correction, withdrawal, changing QIDs, expired permission and offline use. Test both paid plans with and without the signed permission, guests on an eligible server, expiry, unlinking, temporary verification failures and a credential intended for a different product. Neither plan label alone grants access or reviewer rights.
11. **Service boundaries (WP17–WP20).** Demonstrate receipt-based withdrawal after lapse and refusal of a wrong-audience token. Run the 10,000-client conflict rehearsal. Trace one licensed field through expiry, search, export and backup recovery. Verify one provider outage cannot block a different provider or local use.

12. **Editor and audiences (WP21–WP22).** Build the ship, five assignments and distress signal from change 21. Change one role from the ship page. Verify the character page and reverse links. Test two profiles, a restricted profile and a separate server. Check mixed-scope submissions, revoked title access, duplicate saves, cancellation, concurrent edits and reset at each scope.
13. **Subscription lifecycle (WP23).** Compare an unlinked server, an eligible server with AI off, lapse and renewal. Verify local work and ordinary bookmarks survive every transition, no managed cost repeats on a cache hit, and no private activity or contribution is uploaded automatically. Disabling local World AI must leave eligible automatic World sync working. Check reactivation, edition mismatch and preservation of private progress.

14. **Local sync under load (WP27).** Confirm zero speech work on a verified hit or unchanged rescan. Exercise a cache miss, hardware fallback to software, a second conversion, a restart and a seek that restarts conversion. Confirm work resumes exactly once after recovery, including while prepared segments are still playing. Check that no delayed result changes progress.
15. **Choices and delivery (WP16, WP19–20, WP25–26).** Accept the same change twice under one ID and verify three choices. Pick unrelated Worlds and race two requests for the last choice. A retry costs nothing. At zero balance, update a selection twice. Test a second grant, subscription changes, seven-day boundary, renewal after manual import and guest access with AI off.
16. **Bookmarks and Lens (WP4–5, WP8, WP10, WP27).** On each applicable surface place all four categories at one position. Hide each independently. Share across servers, deny missing media access, submit only the selected sanitized placement and withdraw it. Check a changed cut, missing chapter, split narration, reflow and repeated dialogue. Test a completed book and unfinished adaptation in all three modes, a single reveal, rewind and a profile switch across Beacon and the player.


Run the collection, universe, companion, authorization, persistence, API contract and Dashboard component suites before sign-off. Verify real devices separately from the offline review. Keep private snapshots, personal annotations and local artwork out of committed fixtures.

## Plain-English completion summary

Library now prepares reading and listening switches, saves private guide edits and lets an administrator review a scene and reveal the kept passage on a phone. A personal bookmark remains separate. The local adaptation work is complete with human review. General AI drafting stays off.

[Worlds in Social](https://github.com/Tuvima/tuvima-social/blob/main/docs/worlds-community-plan.md) owns community publishing. [Library Services](https://github.com/Tuvima/tuvima-library-services/blob/main/world-distribution.md) owns managed delivery. Both remain future work. Contributors will earn three choices per qualifying acceptance and keep free manual updates for those selections. Tuvima+ will automate delivery for authorized users of an eligible server, even with AI off. Neither path will publish private activity.
