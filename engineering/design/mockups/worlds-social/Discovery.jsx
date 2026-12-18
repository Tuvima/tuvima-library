import React, { useState } from "react";
import { worlds, formats, refs, graph } from "./catalog.js";
import * as glyphs from "@social/Icons";
const ico = (key, size = 20) =>
    React.createElement(glyphs[key + "Icon"], { size });
const categories = {
    Characters: "People",
    Factions: "Shield",
    Ships: "Beacon",
    Places: "Pin",
};
const tabs = [
    "Expanse",
    ...Object.keys(categories),
    "Relationships",
    "Coverage",
];
const title = (p) =>
    p === "Expanse" ? "Overview" : p === "Coverage" ? "Media coverage" : p;
export const inside = (p) => tabs.includes(p) || p.startsWith("Map-");
export const discoveryPage = (p) =>
    inside(p) ||
    ["Explore", "Search", "Saved", "Tolkien", "Ferrari"].includes(p);
const href = (id) => "#" + id;
const initialNames = [
    "James Holden",
    "Naomi Nagata",
    "Amos Burton",
    "Alex Kamal",
    "Shed Garvey",
    "Joe Miller",
];
export function Portrait({ index, name = initialNames[index] }) {
    return (
        <span
            aria-hidden="true"
            className="portrait23"
            style={{
                backgroundPosition:
                    (index % 3) * 50 + "% " + Math.floor(index / 3) * 100 + "%",
            }}
        >
            <i>
                {name
                    .split(" ")
                    .map((w) => w[0])
                    .join("")}
            </i>
        </span>
    );
}
function Mark({ node }) {
    if (node.portrait != null) return <Portrait index={node.portrait} />;
    return (
        <span aria-hidden="true" className={"sigil23 " + node.id}>
            {node.id !== "Crew" && ico(categories[node.kind], 25)}
        </span>
    );
}
function Row({ node, detail }) {
    return (
        <a className="wrow" href={href(node.id)}>
            <Mark node={node} />
            <span>
                {node.name}
                <small>{detail || node.role}</small>
            </span>
            {ico("ChevronRight", 17)}
        </a>
    );
}
function Section({ children, label, route, action = "View all" }) {
    return (
        <section className="dsection">
            <div className="dhead">
                <h2>{label}</h2>
                {route && (
                    <a href={href(route)}>
                        {action} {ico("ChevronRight", 16)}
                    </a>
                )}
            </div>
            {children}
        </section>
    );
}
function Save({ world, saved, toggle }) {
    return (
        <button
            aria-label={(saved ? "Unsave " : "Save ") + world.title}
            aria-pressed={saved}
            className="save23"
            onClick={() => toggle(world.id)}
        >
            {ico(saved ? "Check" : "Bookmark", 20)}
        </button>
    );
}
function Banner({ world, home, saved, toggle }) {
    return (
        <section className={"banner23 " + world.art}>
            <div className="art23">{ico("Globe", 90)}</div>
            <div className="bcopy">
                <span>
                    {ico(home ? "Star" : "Globe", 17)}
                    {home
                        ? "Featured World"
                        : world.id === "Expanse"
                          ? "James S. A. Corey"
                          : "World preview"}
                </span>
                {home ? (
                    <h2>
                        <a href={href(world.id)}>{world.title}</a>
                    </h2>
                ) : (
                    <h1>{world.title}</h1>
                )}
                <p>{world.sub}</p>
                {home ? (
                    <a className="btn" href={href(world.id)}>
                        Explore World {ico("ChevronRight", 18)}
                    </a>
                ) : (
                    <div className="tags23">
                        {world.tags.map((t) => (
                            <span key={t}>{t}</span>
                        ))}
                    </div>
                )}
            </div>
            <Save world={world} saved={saved} toggle={toggle} />
        </section>
    );
}
function Cover({ world, saved, toggle }) {
    return (
        <article className={"cover23 " + world.art}>
            <a href={href(world.id)}>
                <div className="dimage">
                    <div className="art23">{ico("Globe", 48)}</div>
                </div>
                <div className="covertext">
                    <b>{world.title}</b>
                    <small>{world.tags.join(" · ")}</small>
                </div>
            </a>
            <Save world={world} saved={saved} toggle={toggle} />
        </article>
    );
}
function People({ list }) {
    return (
        <div className="people23">
            {list.map((n) => (
                <a key={n.id} href={href(n.id)}>
                    <Mark node={n} />
                    <b>{n.name}</b>
                    <small>{n.role}</small>
                </a>
            ))}
        </div>
    );
}
function Citation({ id }) {
    const [label, url] = refs[id];
    return (
        <a href={url} rel="noreferrer" target="_blank">
            {label} ↗
        </a>
    );
}
export function Neighbors({ node, model }) {
    return (
        <Section
            label="Relationships"
            route={"Map-" + node.id}
            action="Explore map"
        >
            <div className="wbox">
                {model.links(node.id).map((l) => (
                    <Row
                        key={l.node.id}
                        node={l.node}
                        detail={l.verb + " · " + l.scope}
                    />
                ))}
            </div>
        </Section>
    );
}
function Relationships({ model, focus }) {
    const [scope, set] = useState("All");
    const list = model
        .links(focus.id)
        .filter((l) => scope === "All" || scope === l.scope);
    return (
        <Section
            label="Relationship map"
            route={focus.id}
            action={"Open " + focus.name}
        >
            <div className="wbox">
                <div className="dtools">
                    <label>
                        Start with{" "}
                        <select
                            value={focus.id}
                            onChange={(e) =>
                                (location.hash = "Map-" + e.target.value)
                            }
                        >
                            {model.nodes.map((n) => (
                                <option key={n.id} value={n.id}>
                                    {n.name}
                                </option>
                            ))}
                        </select>
                    </label>
                    <label>
                        Story{" "}
                        <select
                            value={scope}
                            onChange={(e) => set(e.target.value)}
                        >
                            {["All", "Novels", "TV"].map((s) => (
                                <option key={s}>{s}</option>
                            ))}
                        </select>
                    </label>
                </div>
                <p>
                    Select a connection to follow it. Open the entry to see its
                    story and sources.
                </p>
                <div className="dmap">
                    <a className="focus23" href={href(focus.id)}>
                        <Mark node={focus} />
                        <b>{focus.name}</b>
                        <small>{focus.role}</small>
                    </a>
                    <div className="branches23">
                        {list.map(({ node, verb, scope }) => (
                            <a
                                className="branch23"
                                key={node.id}
                                href={"#Map-" + node.id}
                            >
                                <span>
                                    {verb}
                                    <small>{scope}</small>
                                </span>
                                <Mark node={node} />
                                <b>{node.name}</b>
                                {ico("ChevronRight", 16)}
                            </a>
                        ))}
                        {!list.length && (
                            <p>
                                No verified links here for this version. Select
                                All to see more.
                            </p>
                        )}
                    </div>
                </div>
            </div>
        </Section>
    );
}
function Coverage() {
    const [only, set] = useState(false);
    return (
        <Section label="Media coverage">
            <p className="muted23">
                Each row represents an example work or edition. Open a row to
                see its evidence, the next missing detail and how to mark a
                moment.
            </p>
            <label className="gap23">
                <input
                    type="checkbox"
                    checked={only}
                    onChange={(e) => set(e.target.checked)}
                />
                Show reference gaps only
            </label>
            <div className="wbox coverage23">
                {formats
                    .filter((f) => !only || f.source)
                    .map((f) => (
                        <details key={f.type}>
                            <summary>
                                <b>{f.type}</b>
                                <span>
                                    {f.title}
                                    <small>{f.scope}</small>
                                </span>
                                <em>{f.status}</em>
                                {ico("ChevronDown", 16)}
                            </summary>
                            <div>
                                <p>{f.note}</p>
                                <dl>
                                    {[
                                        ["Match by", f.identity],
                                        ["Check credits", f.credits],
                                        ["Place a bookmark", f.anchor],
                                    ].map(([k, v]) => (
                                        <React.Fragment key={k}>
                                            <dt>{k}</dt>
                                            <dd>{v}</dd>
                                        </React.Fragment>
                                    ))}
                                </dl>
                                <div className="wbuttons">
                                    {f.target && (
                                        <a href={href(f.target)}>
                                            Open{" "}
                                            {f.target === "Crew"
                                                ? "Canterbury"
                                                : f.title}{" "}
                                            →
                                        </a>
                                    )}
                                    {f.source && <Citation id={f.source} />}
                                </div>
                            </div>
                        </details>
                    ))}
            </div>
        </Section>
    );
}
export function Discovery({
    page,
    model,
    query,
    S,
    art,
    saved,
    toggle,
    Panel,
    rev,
}) {
    const [filter, set] = useState("All");
    const featured = worlds[0];
    const selected = worlds.find((w) => w.id === page);

    const covers = (list) => (
        <div className="covers23">
            {list.map((w) => (
                <Cover
                    key={w.id}
                    world={w}
                    saved={saved.includes(w.id)}
                    toggle={toggle}
                />
            ))}
        </div>
    );
    const by = (kind) => model.nodes.filter((n) => n.kind === kind);
    const filtered = worlds.filter(
        (w) => filter === "All" || w.tags.includes(filter),
    );
    if (page === "Explore")
        return (
            <div className="discovery23">
                <div className="dhead">
                    <h1>Discover Worlds</h1>
                    <a href="#Saved">
                        {ico("Bookmark", 18)}Saved ({saved.length})
                    </a>
                </div>
                <Banner
                    world={featured}
                    home
                    saved={saved.includes(featured.id)}
                    toggle={toggle}
                />
                <Section label="Browse by media">
                    <div className="dchips">
                        {["All", ...formats.map((f) => f.type)].map((t) => (
                            <button
                                key={t}
                                aria-pressed={filter === t}
                                onClick={() => set(t)}
                            >
                                {t}
                            </button>
                        ))}
                    </div>
                    {filter === "All" ? (
                        covers(worlds.slice(1))
                    ) : filtered.length ? (
                        covers(filtered)
                    ) : (
                        <div className="wbox">
                            <b>Personal videos stay in Library</b>
                            <p>
                                Add chapters and bookmarks locally. Your private
                                videos never appear in community Worlds.
                            </p>
                        </div>
                    )}
                </Section>
                <Section
                    label="Community activity"
                    route="Review"
                    action="Review changes"
                >
                    <div className="wbox">
                        <Row
                            node={model.find("Crew")}
                            detail={"The Expanse · Crew list · Revision " + rev}
                        />
                        <Row
                            node={model.find("Person1")}
                            detail="The Expanse · Chief engineer aboard the Canterbury"
                        />
                    </div>
                </Section>
            </div>
        );
    if (page === "Saved")
        return (
            <Section label="Saved Worlds" route="Explore" action="Discover">
                {saved.length ? (
                    covers(worlds.filter((w) => saved.includes(w.id)))
                ) : (
                    <p>
                        Use the bookmark on a World to keep it here for this
                        session.
                    </p>
                )}
            </Section>
        );
    if (page === "Search") {
        const q = query.toLowerCase().trim(),
            match = (s) => s.toLowerCase().includes(q);
        const entries = model.nodes.filter((n) =>
            match(
                n.name +
                    " " +
                    n.role +
                    (n.id === "OPA" ? " OPA" : "") +
                    (n.id === "Person0" ? " Jim Holden" : ""),
            ),
        );
        const matches = worlds.filter((w) =>
            match(w.title + " " + w.tags.join(" ")),
        );
        const works = formats.filter((f) => f.source && match(f.title));
        return (
            <>
                <h1>Search Worlds</h1>
                <input
                    type="search"
                    value={query}
                    onChange={(e) => S(e.target.value)}
                    aria-label="Find a World or entry"
                    placeholder="Try Naomi, OPA or Canterbury"
                />
                {matches.length > 0 && (
                    <Section label="Worlds">{covers(matches)}</Section>
                )}
                {entries.length > 0 && (
                    <Section label="Entries in The Expanse">
                        <div className="wbox">
                            {entries.map((n) => (
                                <Row key={n.id} node={n} />
                            ))}
                        </div>
                    </Section>
                )}
                {works.length > 0 && (
                    <Section label="Media">
                        <div className="wbox">
                            {works.map((f) => (
                                <a
                                    className="wrow"
                                    key={f.type}
                                    href="#Coverage"
                                >
                                    {f.title} · {f.type} →
                                </a>
                            ))}
                        </div>
                    </Section>
                )}
                {!works.length && !matches.length && !entries.length && (
                    <p>No matching entries in the preview.</p>
                )}
            </>
        );
    }
    if (selected?.sample)
        return (
            <>
                <Banner
                    world={selected}
                    saved={saved.includes(page)}
                    toggle={toggle}
                />
                <Section label="Sample relationship">
                    <div className="wbox">
                        <h2>{selected.sample[0]}</h2>
                        <p>
                            {selected.sample[1]} · {selected.sample[2]}
                        </p>
                        <p>{selected.sample[3]}</p>
                        <a href="#Explore">Back to discovery</a>
                    </div>
                </Section>
            </>
        );
    const node = model.find(page),
        map = page.startsWith("Map-");
    const current = map ? "Relationships" : node?.kind || page;
    return (
        <div className="discovery23">
            {page === "Expanse" ? (
                <Banner
                    world={featured}
                    saved={saved.includes(featured.id)}
                    toggle={toggle}
                />
            ) : (
                <h1>The Expanse</h1>
            )}
            <nav className="wtabs dnav" aria-label="Explore The Expanse">
                {tabs.map((t) => (
                    <a
                        href={href(t)}
                        aria-current={current === t ? "page" : undefined}
                        key={t}
                    >
                        {title(t)}
                    </a>
                ))}
            </nav>
            {page === "Expanse" ? (
                <>
                    <Section label="Characters" route="Characters">
                        <People list={by("Characters").slice(0, 6)} />
                    </Section>
                    <div className="dhalves">
                        <Section label="Ships" route="Ships">
                            <a className="dship" href="#Crew">
                                <small>Ice hauler</small>
                                <b>{model.find("Crew").name}</b>
                                <span>Meet the crew →</span>
                            </a>
                        </Section>
                        <Section label="Factions" route="Factions">
                            <div className="wbox">
                                {by("Factions").map((n) => (
                                    <Row key={n.id} node={n} />
                                ))}
                            </div>
                        </Section>
                    </div>
                    <Section
                        label="Connected stories"
                        route="Relationships"
                        action="All relationships"
                    >
                        <div className="wbox">
                            <a href="#Map-Miller">
                                Follow Joe Miller’s investigation →
                            </a>
                            <p>
                                Trace the path from Star Helix to the Scopuli
                                and the Canterbury.
                            </p>
                            <a href="#Coverage">
                                Compare the novel, audio recording and TV
                                adaptation →
                            </a>
                        </div>
                    </Section>
                </>
            ) : current === "Relationships" ? (
                <Relationships
                    model={model}
                    focus={model.find(page.slice(4)) || model.find("Crew")}
                />
            ) : page === "Coverage" ? (
                <Coverage />
            ) : node ? (
                <div className="wcols">
                    <div>
                        <Panel>
                            <div className="wrow profile23">
                                <Mark node={node} />
                                <span>
                                    <h2>{node.name}</h2>
                                    <small>
                                        {node.role} ·{" "}
                                        {node.ref === "factions"
                                            ? "TV"
                                            : "Novels"}
                                    </small>
                                </span>
                            </div>
                            <p>{node.bio}</p>
                            {node.id === "Person0" && (
                                <p>
                                    {art === "withart"
                                        ? "Concept illustration · Novel. "
                                        : ""}
                                    TV · Played by{" "}
                                    <a
                                        href="https://www.syfy.com/the-expanse/season-1/blogs/the-expanse-from-where-do-i-know-these-people"
                                        target="_blank"
                                        rel="noreferrer"
                                    >
                                        Steven Strait ↗
                                    </a>
                                    . No local portrait available.{" "}
                                    <span>
                                        Cast photos identify the performer.
                                        Concept art is an interpretation.
                                    </span>
                                </p>
                            )}
                            {node.kind === "Characters" &&
                                node.portrait < 5 && (
                                    <a href="#Edit">Edit crew assignment →</a>
                                )}
                        </Panel>
                        <Neighbors node={node} model={model} />
                    </div>
                    <aside>
                        <Panel title="Evidence">
                            <Citation id={node.ref} />
                            {node.id === "Person0" && (
                                <p>
                                    In the TV pilot, Holden is second officer.{" "}
                                    <a href="#TV">Compare the adaptation →</a>
                                </p>
                            )}
                            <a href="#Coverage">Media coverage →</a>
                        </Panel>
                    </aside>
                </div>
            ) : (
                <Section
                    label={page}
                    route="Relationships"
                    action="Relationship map"
                >
                    {page === "Characters" ? (
                        <People list={by(page)} />
                    ) : (
                        <div className="wbox">
                            {by(page).map((n) => (
                                <Row key={n.id} node={n} />
                            ))}
                        </div>
                    )}
                </Section>
            )}
        </div>
    );
}
