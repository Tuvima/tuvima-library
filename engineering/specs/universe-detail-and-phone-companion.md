# World Builder, collections and the phone companion

Local guides, Universe Explorer, Lens and Companion

**Start with a question someone would ask while watching, reading or listening.** Who is this? Where did we meet them? Why does this place matter? How did these two end up on opposite sides? Use the credits and relationships already in the library for the first answer. Use bookmarks to take someone back to the evidence. Let a guide author connect those moments into a story.

## Product walkthrough

Library uses the active profile, edition and playback position. A viewer can pause, inspect a person or place and open Universe Explorer. A reader can return to a verified passage. Private corrections stay local and household sharing requires an explicit recipient.

### Scene context and playback

Music and audiobook players use the cover to tint Now playing. Close the desktop view with the X to keep listening. The phone shows an output picker when the browser and current item support remote playback. Universe Explorer sits with the secondary title actions. A standalone film can show its cast even when it has no universe link. Connections show known links between entries and do not imply geographic coordinates.

In Lens, use **Find earlier encounters** to search for a name, place or phrase heard in a movie or episode, even if it has no catalog entry. Results include the first and latest mentions and a history with links back to the dialogue. A phrase spanning two consecutive captions links to the first caption once both have finished. Search stays within the current cut and subtitle track. A text match alone establishes only a mention.

**Find earlier encounters** also searches words in visible event names and bookmark labels. In Library, **Catch me up** includes labeled Notebook references to pages, panels and playback moments. Select the page or time to return to it. A saved range appears only after its end and links to its start. Searching or opening a recap leaves progress unchanged.

In Notebook, choose another edition of the work and select **Find the same EPUB passage**. Library checks the same location and uniquely moved chapters first. A highlight can span paragraphs and chapters, even if the new edition splits or joins them. Notebook and Lens show both chapter numbers and open the first point. For a rewrite, Library looks for unchanged words at both boundaries and checks how much of the passage remains in order. For heavier edits it needs matching context before and after the selection and at least four distinct words that occur once in each passage, in order from the first third to the last. It stops at hidden or unsupported content. If the text differs, compare the proposed excerpt with the original before selecting **Save**. Lens waits until you reach the end of the new range before including it in a recap. The original highlight stays in Notebook. Place the reference manually if Library cannot distinguish repeated passages or verify the selection.

If the wording has changed completely, Library can suggest a passage for review using the local Lens vocabulary. It compares one to four complete sentences or paragraph segments, including across chapter breaks. The text can be in English, Spanish, French, German, Italian or Portuguese. Library reads the language from the text or the EPUB package and uses English clues for untagged prose. For a scene in the vocabulary, Library needs at least five distinct clues including an action, a time or place and two concrete details. It checks their order, keeps numbers and rejects recognized negations and ambiguous matches in either edition. It never sends passages to a translation service. An imported quote without a verified position still requires matching words.

When those clues are too sparse, Library can compare distinctive names and numbers in the highlighted passage. It can also use other sentences in the two books to recognize terms specific to that story. For example, if two different words consistently appear in the same three or more independently matched sentences, they can count toward a suggestion. This requires at least six pairs of sentences identified by unique combinations of capitalized words and numbers or multiple capitalized words. At least three distinct terms must have unambiguous counterparts in the same order. Library discards this temporary vocabulary after the comparison. Review the wording before saving, since a pattern of occurrences can suggest a correspondence without proving what the words mean.

For differently tagged languages, Library also checks distinctive names and longer words that survive translation. Accents and line wrapping can differ. A sentence can split or merge if each part has independent support and the reverse search recovers the original range. The preview retains the target edition’s spelling and punctuation. Unsupported clauses and competing matches can leave a passage for manual placement. See the [published EPUB comparisons](../validation/notebook-translations.md).

For a device highlight without a usable position, open the entry in Notebook and choose **Attach to a place in this or another edition**. Select the EPUB and use **Find the same EPUB passage**. Library looks for the complete quote once in the visible text, allowing differences in punctuation and formatting. Short, repeated or rewritten quotes without a known source location still need manual placement. A proposed match leaves the device record and reading progress unchanged.

A personal correction to another edition of the same work moves the reference in Lens once both files are accessible and the destination still matches. Notebook keeps the original. Personal Notebook entries stay out of Companion and followed-device requests. Private notes are never used as labels.

Desktop pause and seek show a compact Lens card. Following in Companion adds Profile, Connections and Earlier. A scene uses one current subtitle track, preferring embedded English when present. Only completed cues count. A matching name is a mention. Identifying a speaker requires a label and an earlier introduction. An uncredited speaker needs two labels. A family link requires a unique matching Wikidata edge and explicit English dialogue naming the relationship. Seeking back removes later evidence. No speech analysis, image matching or provider requests run during playback.

### What works locally through [#1751](https://github.com/Tuvima/tuvima-library/pull/1751)

This closes the local adaptation and Companion work. The examples below separate a private correction, a personal bookmark and a reviewed passage. Each has its own lifetime. None publishes anything. Ordinary collections, provider metadata, playback controls and resume points keep their existing behavior.

1. **Build a private guide (WP3, WP7, WP10, WP21).** As a server administrator with metadata access, pick the owned source for *The Expanse*. Add the Canterbury and a crew member, cite the assignment and set when it becomes visible. Open either end to see the same connection. Correct or undo it and reopen the guide. Other profiles should see none of this private history. Local illustrations, merge and separate, and bounded path search are covered in [the editor record](world-builder-m8b.md#checkpoint-a-implementation).
2. **Switch formats (A2).** Add *Leviathan Wakes* in EPUB and audio in either order. At a checked sentence, switch both ways using the saved match. When only a chapter is known, keep that distinction visible. Replacing the recording must invalidate the old timing. Speech is optional and checked locations remain useful offline.
3. **Connect personal moments (WP4–5, WP8, A2).** Follow the audiobook on the same profile. Find “Canterbury” or request suggestions, preview a checked sentence and save a timed bookmark. Link an episode bookmark to it and compare versions. Unlinking keeps both marks. A mention alone establishes neither an appearance nor a World fact. [Story bookmark behavior](world-builder-m8b.md#personal-story-bookmarks-in-companion)
4. **Compare a scene (WP5, WP8, WP24, A2).** On an episode or film with indexed subtitles, choose **Edit → Bookmarks → Compare with a book** and an owned EPUB. Play the scene, correct the passage if needed and choose **Keep match**. Under the same administrator profile, follow that file on the phone and choose **Compare with the book → Reveal kept passage** within 45 seconds of the cue. Rewind or leave the window to clear it. Pending, related-only, rejected, conflicting or stale links must never reveal a passage. This temporary preview leaves progress and bookmarks alone. [Review and playback guide](../../tools/Compare-Adaptation.md)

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

### 5. Improve a guide (WP7–WP10)

Start with local evidence. Add an attributed correction in the editor. Preview the change and share only selected entries with a household profile that can access the title.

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

### 21. Build the Canterbury in the existing editor (WP21)

Open **Collections → Worlds → The Expanse → Edit**, or choose **Build world** on a title without a guide. Both enter the existing editor with the same World selected. A media editor still opens on its media fields. A World uses six sections within that editor.

| Section | What you do |
|---|---|
| Overview | Name the World, choose artwork, inspect the source and see specific gaps such as missing portraits and unmatched books |
| Media | Verify works, recordings and editions. Separate novels from the TV adaptation. Match a recording without adding a second copy of the story |
| World | Find or add characters, factions, places, objects, events, species and concepts. Edit identity, aliases, history, portrayals, relationships and appearances |
| Stories | Select bookmarks, record what changed, order events, choose spoiler rules and match the same event to other editions |
| Sources | Compare the approved record with local changes, resolve duplicates, inspect citations and review suggestions |
| History | See authorized revisions by audience, restore an earlier value, and inspect the effect of a shared correction |

**First open with AI off.** Start with the permitted details already in Library, then show the approved material available from an imported snapshot or a previously synchronized revision. In the sparse Expanse example, six linked characters have short descriptions. The synopsis names the Canterbury crew. It does not automatically turn that text into verified relationships. Show **Review crew references**, **Match recordings** and **Find portrayals** only where there is actionable evidence. Never score a World as a percentage complete.

1. Select **Characters → Jim Holden**. Compare the stored name and introduction, add “James Holden” as an alias, and keep the TV portrait labeled with its adaptation when a verified credit and permitted image are available. The actor and character retain separate pages.
2. In **Relationships**, choose **Crew member of**. Search for Canterbury. Compare possible matches by type and continuity before choosing **Create object → Spacecraft**. Enter “Canterbury”, the role “Executive officer”, the novels as the continuity and *Leviathan Wakes* as the supporting work. Return to Holden with the unsaved relationship intact.
3. Open the new ship from that relationship. Add Naomi as chief engineer, Alex as pilot and Amos as engineer. Create Shed Garvey inline if needed and give him the medic role. Attach the supporting reference once to the selected rows, then review each claim. The reverse crew list and map come from those same five links.
4. From the reader, save an ordinary bookmark. Choose **Add to World → Significant event** and describe the distress signal. Select the vessel and participants separately. Preview immediately before and after the reveal. The corresponding audio position stays unmatched until someone confirms it in this recording.
5. Review the staged ship, crew, event and affected pages together. Preview as another permitted viewer. Choose an audience in change 22. **Cancel** discards the staged World edits and leaves the ordinary bookmark untouched. On a phone, navigate category → entry → section and return to the same draft, selection and scroll position.

**Pass when** saving once creates one ship and five assignments. Editing a role from either end updates both pages. A spoiler-hidden event has no visible participant links before its reveal. The walkthrough works without model calls, a TV copy or an external ID for the ship.

### 24. Build locally at launch (WP24)

Open *Leviathan Wakes* in the existing editor and choose **Build locally**. With AI off, inspect names, chapter markers and existing links. Add the Canterbury manually or select **Suggest connections** for this title. See the installed model, scope, estimated work and a separate **Use local speech recognition** switch before starting. A missing pack offers an explicit download. Skip it and keep editing.

Review a proposed Naomi Nagata → crew member of → Canterbury link beside the passage that supports it. Accept the link, leave her exact role unresolved if needed, and save a bookmark answering “Who works on this ship?” Choose **Find matching moments** for the audiobook. If the prologue occupies track 001, preview track 002 for chapter one. Listen, adjust and confirm the actual passage before the phone uses it. A TV adaptation gets its own scene and reveal point.

**Pass when** an offline household can stop and resume the search, reject a mistaken name, accept one connection and see it on the same profile’s phone at the confirmed moment. With AI off, the same result is possible manually. Playback and reading remain usable throughout.

## Implementation record and handoffs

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
8. Regression coverage includes PrivateWorldTests, DetailArtworkPickerPageTests, CompanionScreenTests, BeaconDeviceTest and BeaconTests. The iOS simulator and Android unit tests exercise the client contracts. A physical phone following a separate player still needs a hardware check. Keep general drafting disabled.

#### Local walkthrough audit after #1759

| Journey | Local check |
|---|---|
| 1–4, 11 | With AI off, start with title credits, then add Holden and the Canterbury from the editor. Mark Naomi's assignment as safe later. Compare Quick view, Explore this moment and Explore the World. A single reveal opens the next detail without listing how many follow. Rewinding drops the later link and its reverse. Check the existing source, story and bookmark controls separately. |
| 5–8 | Use local file preview and import. Verify positions for the destination edition. On the Worlds shelf use See all, search for a title and choose a copy. Copies group by work ID. Test aliases, Family tree, World map and source history from the same permitted links. |
| 9–10 | Save a collection with two members. Reopen membership, enable World guide, pick a source and a recommendation, then save a short spoiler-free personal connection. Start the film from the collection and follow its player on the phone. Lens opens the eligible collection guide, even when another guide also matches. Start the film directly and confirm the phone offers guides without selecting one. Switch guides or choose **Back to live** and check a refresh respects that choice. The suggestion stays out of story links. Turn the guide off and back on. Remove a member and check the note remains available for review only while both titles are accessible. These recommendations belong to one profile. Household copies of World facts remain separate. |
| 12–14, 21, 24 | Keep general AI drafting off. Use the existing credit and evidence checks, local search and review, five-person crew batch, private edits, household copies, independent bookmark labels and verified edition alignment. No remote delivery is required for these checks. |

**Simulated phone check.** Run the API test `BeaconPhoneFollowsAnIndependentPlayerOverHttp`. Two independent HTTP clients connect to a loopback server backed by temporary SQLite. The test supplies signed-in identities. It exercises player heartbeats, delegated client scopes, device discovery, collection recommendations, one-off reveal, pause, rewind, loss of contact, reconnection and stop. The phone never controls playback. Remove the launch guide, unshare the collection or revoke access to the recommended title. The next read must drop its recommendation without selecting a replacement or moving the player. Test the native screens separately. With nothing playing, use Find a title for untimed context. A physical device run is deferred.

### Local delivery

Keep private edits separate from household delivery. Verify access, edition and spoiler boundaries on every read. Test the [reading and listening handoff](reading-listening-alignment.md) with local titles.

#### Local World Builder handoff for assisted features

**Assigned to Library workstream 1. AI stays off.** The [offline comparison is closed](world-c2-evaluation.md#cpu-cross-encoders). This handoff covers rights and playback integration only. It does not authorize inference, a pilot or another model experiment. Continue to support manual corrections, credit lookup, bookmarks and guide selection independently.

| Owner and task | Evidence to return to [Library release](world-release-rehearsal.md#release-handoff) |
|---|---|
| World Builder editor and source rights · private drafting | Bind the exact work, edition, continuity, asset hash, source revision and permitted paragraph or cue. Prove display, retention and destination rights, confirmed progress and alignment. Exercise `BindPassage` → `SelectPassage` with a signed-in owner. A changed edition, withdrawn passage or lost right must cancel the pending operation and leave prior edits intact. |
| World Builder guide and Companion · reference selection | Use `PublishGuide` → `Attach` independently. Project only reviewed, visible, shareable facts with live citations for the current profile, device, guide, session and playback position. Verify a different profile cannot see the answer. Withdraw the guide or citation during a pending question and reject the late reply. |
| Playback and client QA · both paths | Record signed-in results for pause, seek, rewind, mismatched cuts, device handoff, disconnect, reconnect and revocation. Check Strict, Balanced and Unrestricted with Lens, Beacon and bookmark callers. A one-off reveal must never enter a question. Preserve manual guide choice and drop stale recommendations without moving playback. |

Use the [server handoff](../../src/MediaEngine.Application/Enrichment/WorldDrafts/WorldBuilderHandoff.cs) and [synthetic contract tests](../../tests/MediaEngine.Api.Tests/WorldRuntimeHostTests.cs) as the starting point. A private or imported guide, kept scene link, or adaptation classifier grants neither permission. Return separate redacted results for each path with the build, client, scope changes, observed cancellations and any failures. Keep the [release checklist](world-delivery.md#release-checklist) open until the release operator verifies the evidence.

## Technical implementation and evidence

Retain the [Universe rules](universe.md), [entry points](universe-entry-points.md), [contents](universe-contents.md) and [shared series decisions](universe-v6-shared-series.md) for evidence, access and sequence semantics. This proposal replaces separate collection and universe presentation and editing flows where they conflict with the shared design. The walkthrough headings map each numbered change to its work packages below.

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

- Show local guides to [Collections](../../src/MediaEngine.Web/Components/Collections/CollectionsPage.razor). Use the same authorized, identity-deduplicated results for search, the full list and the bounded Discovery preview. Preserve the existing Automatic filter route. Fetch beyond the first 12, sort by display name with stable identity as a tie-breaker, and test a restricted profile and more than 12 worlds. Derive the tile motif from stable identity. This outer tile is specific to worlds. Keep ordinary collection cards and the member grid unchanged.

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

**Three independent views.** Apply to movies, episodes, live TV where supported, recordings, music, audiobooks, EPUB, PDFs and comics. Reuse existing bookmark commands and locators. Add stable bookmark ID, category, author, audience, work and edition reference, locator or range, revision, visibility and optional source revision. Use independent profile filters. Never deduplicate across audiences, even at identical positions. Keep the v5 Global store as the migration source for Library. Preserve private records and do not backfill Shared from pooled lists.

| View | Creation and access |
|---|---|
| Personal | Free, private by default. Preserve local notes and position independently of every copy. |
| Shared | Free, explicit recipients. Household sharing needs no ID. Across servers use ID, Social and Beacon. Recipients may save a personal copy, dismiss or block. Omit notes by default. Require access to their own copy before opening. |
| Library | Free, administrator-managed, visible only to viewers authorized for that title. |

**Edition resolver.** Check work, continuity, edition, cut, recording, track and offset before using a time, chapter, passage or page. Prefer exact verified anchors. For another server or edition, map stable public references to a local asset. Apply reliable equivalent positions or reviewed adaptation links. Never transfer a raw clock, page number or percentage between versions. Keep unresolved placements visible as safe context without a jump. Record private corrections as revisions with undo. Keep corrections scoped to the authorized edition.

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

### WP9 — Portable local guides

Preview a user-selected local file, validate the edition and require explicit confirmation. Preserve private changes and progress.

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

- **Offer focused source review.** Prefer the title’s local synopsis, episode text, character descriptions, cast, named relationships and linked works. Separate verified claims, dated events, adaptation differences and editorial explanations. A short identification, a role in this story and one supported connection are separate editable fields. Source each assertion, including article language, revision, section, author or attribution link, license, review state and earliest safe placement. Preserve overrides and flag changed evidence for review. Keep unclassified text out of spoiler-safe answers.
- **Fandom is an optional enrichment source.** The [existing provider](../../src/MediaEngine.Plugin.FandomLore/FandomUniverseLoreProvider.cs) discovers candidate hosts via Wikidata P6262 and requests page metadata from approved sites. [Current settings](../../src/MediaEngine.Plugin.FandomLore/fandom-lore.settings.json) expose structured-only extraction. It returns no descriptions, mapped QIDs or relationships. Start with an editor-selected article link on an approved host, including Worlds without a provider root. Verify page identity, version and continuity. Only enable automated retrieval where allowed and tested. Use targeted requests with caching, backoff and source limits. Avoid site-wide crawling. Review aliases, infobox fields and short sourced excerpts independently. Plain-text editorial notes and links work when API access is unavailable.
- **Distribution and credentials.** Keep article links as the fallback. Check each community’s terms and content license, carry attribution and applicable share-alike terms through export, and treat image rights separately. Exclude material without a redistribution basis. See [Fandom’s reuse guidance](https://support.fandom.com/hc/en-us/articles/360035075654-I-want-to-reuse-text-or-images-from-a-Fandom-wiki). The current read path uses no embedded key. Never distribute a shared secret in a local Engine, client or guide. If an approved integration requires credentials, use the administrator’s secret store or a separately authorized hosted integration. See [RFC 8252 §8.5](https://www.rfc-editor.org/rfc/rfc8252.html#section-8.5).
- **Verify** one performer in two roles, one role with several performers, a book-only library, a narrator without a role, changed rights, a rejected fan claim, an edition-specific override, missing portraits and a spoiler-sensitive reveal. A rejected source or missing provider must leave local editing and lookup working.

### WP12 — Local discovery

Use authorized relationships and names already present in Library. Keep unresolved editions separate and omit unsupported facts.

### WP13 — One vocabulary and stable identities everywhere

- Define one versioned Library and Tuvima contract for World, continuity, work, adaptation, edition, recording, episode, person, portrayal, character, place, organization, event, object, concept, story and placement. Reuse WP10’s directional assertions and citations in local editing, file exchange, AI drafts and the service. Every transport uses an explicit subset. A local database row is never a network payload.
- Issue immutable local IDs immediately. An unresolved character has a readable label, type, source, work, continuity and optional aliases. Reuse a source-specific stable role ID within that scope. Without one, retain the initial placeholder and its evidence for reconciliation. Different works can use the same name for different characters. A missing QID does not block relationships, bookmarks or local corrections.
- Resolve in order using an existing mapping or redirect, compatible authoritative identifiers in a typed namespace, then work-scoped credit evidence. Names, translation, similarity and model suggestions produce candidates only. A verified same-work match may attach automatically. Keep book and screen portrayals linked through explicit adaptation or counterpart edges. Never treat a narrator as a character by default.
- Store an assertion as subject, controlled predicate, object or typed value, work, continuity, qualifiers, evidence, language where relevant, spoiler classification and revision. Deduplicate the normalized claim separately from its sources. Keep independent citations, editorial interpretations and rejected matches. Repetition of one source by several models is one source. Resolve conflicts per field with locked local overrides first, then explicit edition evidence and reviewed scoped claims. Surface unresolved contradictions without overwriting canonical title metadata.
- When a QID arrives later, attach it to the existing identity. Redirect a confirmed duplicate, preserve old references, reindex reverse links and retain a reversible merge history. A split replays affected assertions and returns ambiguous bookmarks for review. Never orphan an old pack or silently move a story to a different continuity.

#### Reconciliation rules for the Expanse example

| Decision | Rule | Result |
|---|---|---|
| Same entity? | Match verified IDs within type and continuity. Compare aliases only to suggest a candidate. If two unkeyed ships arrive together, serialize candidate review for that World and recheck before assigning a permanent ID | No unconditional name merge. Preserve both if evidence is inconclusive |
| Same assertion? | Resolve redirects, canonicalize direction and role vocabulary, then compare subject, predicate, object or value, continuity, applicable work, period and material qualifiers. Use the novel as scope for a shared story fact. Keep recording positions in the placement layer | One assignment for “XO” and “executive officer” when verified equivalent. Separate assertions for changes over time |
| Same evidence? | Track source authority, work or page, revision and supporting section separately from the assertion. Group repeated references to the same underlying source. Record changed revisions without counting them as independent votes | Repeated AI outputs cannot inflate support |
| Genuine contradiction? | Group by the field’s cardinality rules excluding the disputed value. Compare overlapping scopes and times. An unknown period is ambiguous. Verify against the most specific eligible evidence and record reviewer rationale | Keep valid alternatives, quarantine unresolved claims and publish a superseding revision for a correction |

Check replays, concurrent edits, a later QID, mistaken merge reversal and delivery of the same correction twice. Verify that reverse links, search, story references and both spoiler modes converge.

### WP14 — Structured World enrichment through a selected connection (changes 14 and 16)

Use one capability and policy check for built-in, self-hosted and commercial connections. The AI integration owns transport, capability discovery, credentials, budgets and execution. World Builder owns evidence selection, schema, semantic validation and review. The metadata service reconciles public IDs and publishes revisions. Require an inference-only route with no tools, agent actions or implicit remote fallback. Treat an unverified downstream route as unknown and block local-only jobs. API key rules below apply to connections that require them.

Extend WP6 with a separate background job and consent. Use the existing [credential form](../../src/MediaEngine.Web/Components/Shared/Providers/ProviderCredentialForm.razor) and [Engine secret handling](../../src/MediaEngine.Api/Services/DataProtectionSecretStore.cs). Scope each connection to its authorized owner and selected libraries. An administrator may explicitly fund shared jobs. A personal key cannot fund server-wide ingestion by default. Keep raw secrets out of job records, logs, exports, backups that travel, prompts and Tuvima. Send credentials only to the selected provider over its authenticated API. Revoke queued work when access changes.

Support versioned adapters for [OpenAI Structured Outputs](https://developers.openai.com/api/docs/guides/structured-outputs), [Claude structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs) and [Gemini structured output](https://ai.google.dev/gemini-api/docs/structured-output). [OpenAI API billing is separate from ChatGPT](https://help.openai.com/en/articles/8156019). Negotiate a tested model and schema subset per adapter. Disable incompatible choices. Use the same semantic validator for any capable local model. No free-form fallback.

1. Check permitted local facts and available shared metadata first. Build a bounded evidence packet for one identified work and continuity, with temporary handles for known entries and citations. Include only approved public metadata and excerpts cleared for model input. Never send private writing, local IDs, media, book text, transcripts, personal bookmarks, paths, profile data or viewing history. Source retrieval is an Engine operation. A model has no unrestricted browsing, write or upload tools. Treat retrieved prose as untrusted data.
2. Request only missing fields. A model may reference supplied handles, propose a typed placeholder, provide a short introduction, propose a relationship, an event or an unresolved question. Require evidence handles for each positive assertion. Allow empty arrays or explicit unknowns. Do not let the model issue authoritative IDs, moderation decisions, rights grants, placement times or spoiler permissions.
3. Validate a strict bounded schema, typed references, allowed predicates, scope, language, evidence existence, policy and duplicate claims. Reject extra fields, invented citations and cross-work references. A source handle alone does not prove the statement. Compare against independent structured evidence. Only an exact corroborated fact may auto-fill an empty eligible field. Keep free text, inferred relationships and uncertain identities as attributed drafts. A generated answer to a companion question is never a fact source.
4. Stage a per-title diff in the existing editor. Apply accepted changes atomically with revision checks, history, rejection memory and undo. Preserve the source and generation method. A refusal, truncation, invalid response or timeout leaves the active World intact. Bound retries, reserve a per-job token budget, enforce daily and monthly limits before dispatch, show estimated versus reported costs, and suppress duplicate requests when evidence has not changed. Do not retry uncertain billable work automatically.
5. Test fabricated citations, prompt injection, wrong adaptations, exhausted budgets and revoked keys. Follow [OWASP secret management](https://cheatsheetseries.owasp.org/cheatsheets/Secrets_Management_Cheat_Sheet.html) and [prompt injection guidance](https://cheatsheetseries.owasp.org/cheatsheets/LLM_Prompt_Injection_Prevention_Cheat_Sheet.html). Check each provider’s current retention, region, input and output terms before enabling a connection.

Example model response for one title. The Engine supplied the book, Holden and two evidence handles. The ship has no supplied provider ID. This is a proposed local draft.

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

### WP21 — Local editing

Use the existing editor and shared vocabulary. Keep household selections separate from private edits.

### WP24 — Native local assistance (change 24)

1. Run after normal ingestion, on explicit selection first. Index permitted chapter headings, credit aliases, text and timed captions locally. Compare ordered sections and neighboring anchors, accounting for front matter, split tracks, abridgments and different cuts. Rank moments that answer a question, introduce a person or change a relationship. Merge repeated mentions. Show why each candidate matters. A mention alone proves neither presence nor allegiance.
2. Use existing timings first. Where speech is needed, decode only a chosen window into transient local audio. Connect [the transcription interface](../../src/MediaEngine.AI/Whisper/IAudioTranscriptionService.cs), map segment times back to the recording and compare nearby words and names against the selected passage. Flag homophones, ambiguity and contradictory evidence. A search may miss the passage. Offer manual placement or an explicit wider search. Never align adaptations by percentage.
3. Keep private text and speech inside the Engine. A separate built-in-only path may process short permitted spans with temporary references under WP14 validation. Require human confirmation for facts and separate confirmation for edition anchors. External connections retain the public packet limits. Discard audio and transcript scratch data on completion, cancellation or crash recovery. Remove file paths from Whisper logging before rollout.
4. Start with one background job and a proposed ceiling of three 30-second windows per search. Show processed seconds and allow cancel. Yield to playback, support idle-only work and checkpoint completed sections without retaining raw excerpts. Cache decisions by evidence revision, model and edition. Repeat runs skip unchanged work. Measure memory, elapsed time, playback stalls, false matches and accepted results against the AI-off baseline on modest hardware before enabling unattended batches.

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

12. **Editor and audiences (WP21).** Build the ship, five assignments and distress signal from change 21. Change one role from the ship page. Verify the character page and reverse links. Test two profiles, a restricted profile and a separate server. Check mixed-scope edits, revoked title access, duplicate saves, cancellation, concurrent edits and reset at each scope.

14. **Local sync under load (A2).** Confirm zero speech work on a verified hit or unchanged rescan. Exercise a cache miss, hardware fallback to software, a second conversion, a restart and a seek that restarts conversion. Confirm work resumes exactly once after recovery, including while prepared segments are still playing. Check that no delayed result changes progress.
16. **Bookmarks and Lens (WP4–5, WP8, WP10, A2).** On each applicable surface place all four categories at one position. Hide each independently. Share across servers, deny missing media access, submit only the selected sanitized placement and withdraw it. Check a changed cut, missing chapter, split narration, reflow and repeated dialogue. Test a completed book and unfinished adaptation in all three modes, a single reveal, rewind and a profile switch across Beacon and the player.

Run the collection, universe, companion, authorization, persistence, API contract and Dashboard component suites before sign-off. Verify real devices separately from the offline review. Keep private snapshots, personal annotations and local artwork out of committed fixtures.

## Plain-English completion summary

Users can explore their own titles, keep private corrections, share selected facts at home and follow the current moment on a second screen.