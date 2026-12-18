import React, { useState, useEffect } from "react";
import { createRoot } from "react-dom/client";
import { Wordmark } from "@social/Wordmark";
import * as glyphs from "@social/Icons";

const book = "Leviathan Wakes";
const initial = [
    [
        "James Holden",
        "Executive officer",
        "Helps run the ship and leads the team sent to investigate a distress signal.",
    ],
    [
        "Naomi Nagata",
        "Chief engineer",
        "Oversees engineering aboard the Canterbury and works closely with Amos.",
    ],
    [
        "Amos Burton",
        "Crew member",
        "Works alongside Naomi on the ship’s equipment. His precise job title is under review.",
    ],
    [
        "Alex Kamal",
        "Pilot",
        "Flies the shuttle that takes the team to investigate the signal.",
    ],
    [
        "Shed Garvey",
        "Medic",
        "Cares for the crew and joins the team sent out in the Knight.",
    ],
].map(([name, role, bio], id) => ({
    id,
    name,
    role,
    bio,
    source: "Chapter 1 · Holden",
}));
const people = ["Mira Chen", "Owen Bell", "Leah Kim", "Ravi Shah"];
const colors = [
    "#3e6994",
    "#77539a",
    "#377968",
    "#995630",
    "#58649d",
    "#994364",
];
const tabs = ["Crew", "Overview", "Sources", "History", "Discussion"];
const fixture = (id, author, field, before, after, source, note) => ({
    id,
    author,
    field,
    before,
    after,
    source,
    note,
    votes: [],
    status: "In review",
});
const seed = [
    fixture(
        2,
        2,
        "role",
        "Crew member",
        "Mechanic",
        "Chapter 1 · Holden",
        "Check whether the novel establishes his job title or just the work he does.",
    ),
    fixture(
        0,
        3,
        "role",
        "Executive officer",
        "Second officer",
        "Dulcinea · S1 E1",
        "The pilot describes Holden as second officer. Check the continuity before accepting this change.",
    ),
];
const icon = (key, size = 20) =>
    React.createElement(glyphs[key + "Icon"], { size });
const face = (name, i = 0) => (
    <span className="face" style={{ background: colors[i % 6] }}>
        {name
            .split(" ")
            .map((w) => w[0])
            .join("")
            .slice(0, 2)}
    </span>
);
const initials = {
    name: "Canterbury",
    type: "Ice hauler",
    about: "The Canterbury hauls ice from Saturn’s rings to the Belt. On a routine run, its crew picks up a distress signal from the Scopuli.",
};
function Btn({ children, primary, ico, onClick, disabled = false }) {
    return (
        <button
            className={"btn btn-small " + (primary ? "btn-primary" : "")}
            onClick={onClick}
            disabled={disabled}
        >
            {ico && icon(ico, 17)}
            {children}
        </button>
    );
}
function Panel({ title, action, children }) {
    return (
        <section className="wbox">
            {title && (
                <div className="whead">
                    <h2>{title}</h2>
                    {action}
                </div>
            )}
            {children}
        </section>
    );
}
function App() {
    const [page, setPage] = useState(location.hash.slice(1) || "Crew");
    const [crew, setCrew] = useState(initial),
        [ship, setShip] = useState(initials);
    const [user, U] = useState(0),
        [theme, T] = useState("dark");
    const [items, Q] = useState(seed),
        [draft, D] = useState(null),
        [changes, C] = useState([]);
    const [reason, R] = useState(""),
        [query, S] = useState("");
    const [follows, F] = useState({}),
        follow = follows[user],
        [linked, L] = useState(false),
        [notice, N] = useState("");
    const [posts, P] = useState([
        { u: 1, text: "Should we list Holden’s TV assignment here?" },
        {
            u: 2,
            text: "Keep this page scoped to the novel. The TV pilot has its own entry.",
        },
    ]);
    const [reply, B] = useState(""),
        [joined, J] = useState(false),
        [pendingName, A] = useState(""),
        [pendingRole, H] = useState("");
    useEffect(() => {
        const change = () => {
            setPage(location.hash.slice(1) || "Crew");
            N("");
            R("");
            window.scrollTo(0, 0);
        };
        window.addEventListener("hashchange", change);
        return () => window.removeEventListener("hashchange", change);
    }, []);
    useEffect(() => {
        document.documentElement.style.colorScheme = theme;
    }, [theme]);
    const go = (p) => {
        if (page !== p) location.hash = p;
    };
    const nav = (p, t, ico) => (
        <a
            href={"#" + p}
            className="side-link"
            aria-current={page === p ? "page" : undefined}
        >
            {icon(ico)}
            {t}
            {p === "Review" && (
                <span className="wbubble">
                    {items.filter((x) => x.status === "In review").length}
                </span>
            )}
        </a>
    );
    const accepted = items.filter((x) => x.status === "Released"),
        rev = 12 + accepted.length;
    const earned = user === 2 || accepted.some((x) => x.author === user);
    const plus = user === 3;
    const label = (x) =>
        x.id === -1
            ? "Ship · " + x.field
            : x.field === "add"
              ? x.after
              : x.person || crew.find((c) => c.id === x.id)?.name || "Crew";
    const start = (toCrew = false) => {
        if (!draft) {
            D({
                ship: { ...ship },
                crew: crew.map((c) => ({ ...c })),
                source: "Chapter 1 · Holden",
                base: rev,
            });
        }
        go("Edit");
        if (toCrew === true)
            setTimeout(
                () =>
                    document
                        .getElementById("roster")
                        ?.scrollIntoView({ block: "start" }),
                80,
            );
    };
    const review = () => {
        const result = [];
        const add = (id, field, before, after, person = "") => {
            if (before !== after.trim())
                result.push({
                    ...fixture(
                        id,
                        user,
                        field,
                        before,
                        after.trim(),
                        draft.source.trim(),
                        "",
                    ),
                    person,
                });
        };
        if (draft.base !== rev) {
            N(
                "The approved version changed. Discard this draft and reopen the editor to compare.",
            );
            return;
        }
        for (const field of ["name", "type", "about"])
            add(-1, field, ship[field], draft.ship[field]);
        draft.crew.forEach((c) => {
            if (c.id >= crew.length) add(c.id, "add", "", c.name, c.name);
            else add(c.id, "role", crew[c.id].role, c.role, c.name);
        });
        result
            .filter((x) => x.field === "add")
            .forEach(
                (x) => (x.role = draft.crew.find((c) => c.id === x.id).role),
            );
        if (!result.length) {
            N("Make a change before previewing.");
            return;
        }
        if (!draft.source.trim() || result.some((x) => !x.after)) {
            N("Complete the changed fields and reference.");
            return;
        }
        C(result);
        go("Preview");
    };
    function submit() {
        const next = items.slice();
        const fresh = changes.filter(
            (c) =>
                !next.some(
                    (x) =>
                        x.id === c.id &&
                        x.field === c.field &&
                        x.after === c.after &&
                        x.source === c.source &&
                        x.status !== "Released",
                ),
        );
        if (!fresh.length) {
            N("This exact change is already awaiting review.");
            return;
        }
        Q([...fresh, ...next]);
        D(null);
        go("Mine");
    }
    function decide(index, action) {
        const x = { ...items[index] };
        if (action === "Support") {
            if (
                x.author === user ||
                x.votes.includes(user) ||
                x.status !== "In review"
            )
                return;
            x.votes = [...x.votes, user];
            if (x.votes.length === 2) x.status = "Waiting period";
        } else if (action === "Publish") {
            if (x.status !== "Waiting period") return;
            const old =
                x.id < 0
                    ? ship[x.field]
                    : crew.find((c) => c.id === x.id)?.role;
            if (
                x.field === "add"
                    ? crew.some(
                          (c) => c.name.toLowerCase() === x.after.toLowerCase(),
                      )
                    : old !== x.before
            )
                x.status = "Needs evidence";
            else {
                x.status = "Released";
                x.rev = rev + 1;
                if (x.field === "add")
                    setCrew([
                        ...crew,
                        {
                            id: crew.length,
                            name: x.after,
                            role: x.role,
                            bio: "Added by the Worlds community.",
                            source: x.source,
                        },
                    ]);
                else if (x.id < 0) setShip({ ...ship, [x.field]: x.after });
                else
                    setCrew(
                        crew.map((c) =>
                            c.id === x.id
                                ? {
                                      ...c,
                                      role: x.after,
                                      source: x.source,
                                      bio:
                                          "Crew assignment updated in revision " +
                                          x.rev +
                                          ".",
                                  }
                                : c,
                        ),
                    );
            }
        } else {
            x.status = action;
            x.reason = reason;
            x.votes = [];
        }
        Q(items.map((q, j) => (j === index ? x : q)));
        R("");
        N(
            x.status === "Released"
                ? "Published in the mock community. Open Crew to see the update."
                : x.status === "In review"
                  ? "Support recorded. Switch to another reviewer for the second vote."
                  : x.status,
        );
    }
    function persona(id) {
        if (draft && user !== id) {
            N("Finish or discard your draft before switching personas.");
            return;
        }
        U(id);
        R("");
        N("Previewing as " + people[id]);
    }
    function download() {
        if (!earned) return;
        const obj = {
            preview: true,
            world: "The Expanse",
            continuity: "Novels",
            work: book,
            revision: rev,
            ship,
            crew: crew.map(({ id, name, role, source }) => ({
                id,
                name,
                role,
                source,
            })),
        };
        const link = document.createElement("a");
        link.href = URL.createObjectURL(
            new Blob([JSON.stringify(obj, null, 2)], {
                type: "application/json",
            }),
        );
        link.download = "expanse-preview-r" + rev + ".json";
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 2000);
    }
    useEffect(() => {
        if (!notice) return;
        const id = setTimeout(() => N(""), 3500);
        return () => clearTimeout(id);
    }, [notice]);
    const who = (
        <button className="wperson" onClick={() => go("Persona")}>
            {face(people[user], user)}
            <span>
                <b>{people[user]}</b>
                <small>
                    {plus
                        ? "Tuvima+"
                        : earned
                          ? "Contributor"
                          : "Community member"}
                </small>
            </span>
            {icon("Swap")}
        </button>
    );
    const links = (
        <>
            <div className="wcommunity">
                <span>{icon("Globe", 26)}</span>Worlds
            </div>
            {nav("Explore", "Explore Worlds", "Explore")}
            {nav("Discussion", "Discussions", "Message")}
            {nav("Review", "Review changes", "Scales")}
            {nav("Mine", "My contributions", "Pen")}
            <hr />
            <div className="label">The Expanse</div>
            {nav("Expanse", "World overview", "Globe")}
            {nav("Crew", ship.name, "Beacon")}
            {nav("Characters", "Characters", "People")}
            {nav("Sources", "Sources", "Book")}
            {nav("History", "History", "Clock")}
            <hr />
            {nav("Export", "Download JSON", "ArrowDown")}
            {nav("Library", "Connect Library", "Link")}
            <hr />
            <div className="label">Preview</div>
            {who}
            <button
                className="side-link"
                onClick={() => T(theme === "dark" ? "light" : "dark")}
            >
                {icon("Eye")}Use {theme === "dark" ? "light" : "dark"} theme
            </button>
        </>
    );
    const crumbs = (
        <nav className="wcrumb">
            <a href="#Explore">Worlds</a>
            {icon("ChevronRight", 16)}
            <a href="#Expanse">The Expanse</a>
            {![
                "Explore",
                "Expanse",
                "Search",
                "Export",
                "Library",
                "TV",
            ].includes(page) && (
                <>
                    {icon("ChevronRight", 16)}
                    <a href="#Crew">{ship.name}</a>
                </>
            )}
        </nav>
    );
    const overview = (
        <Panel
            title="Ship details"
            action={
                <Btn ico="Pen" onClick={start}>
                    Edit ship
                </Btn>
            }
        >
            <p>{ship.about}</p>
            <dl>
                <dt>Type</dt>
                <dd>{ship.type}</dd>
                <dt>Continuity</dt>
                <dd>Novels</dd>
                <dt>Source</dt>
                <dd>
                    <a href="#Sources">{book}</a>
                </dd>
            </dl>
            <a href="#Crew">View crew →</a>
        </Panel>
    );
    const roster = (
        <Panel
            title={
                <>
                    Crew <small>{crew.length}</small>
                </>
            }
            action={
                <Btn ico="Pen" onClick={() => start(true)}>
                    Edit crew
                </Btn>
            }
        >
            {crew.map((c, j) => (
                <a key={c.id} className="wrow" href={"#Person" + j}>
                    {face(c.name, j)}
                    <span>
                        {c.name}
                        <small>{c.role}</small>
                    </span>
                    {icon("ChevronRight", 18)}
                </a>
            ))}
        </Panel>
    );
    const side = (
        <aside className="wstack">
            <Panel title="About this ship">
                <p>{ship.about}</p>
                <a href="#Sources" className="wref">
                    {icon("Book", 18)}
                    {book}
                </a>
            </Panel>
            <Panel title="Community review">
                {items.filter((x) => x.status === "In review").length ? (
                    <>
                        <p>
                            {
                                items.filter((x) => x.status === "In review")
                                    .length
                            }{" "}
                            proposed changes to this ship need a second look.
                        </p>
                        <Btn onClick={() => go("Review")} ico="Scales">
                            Review changes
                        </Btn>
                    </>
                ) : (
                    <a href="#History">View revision history</a>
                )}
            </Panel>
            <div className="wfoot">
                Revision {rev} · <a href="#History">View history</a>
            </div>
        </aside>
    );
    const personaList = (
        <Panel title="Switch preview persona">
            {people.map((n, j) => (
                <button key={n} className="wrow" onClick={() => persona(j)}>
                    {face(n, j)}
                    <span>
                        {n}
                        <small>
                            {
                                [
                                    "Member · Edit and review",
                                    "Reviewer · Independent vote",
                                    "Contributor · JSON access",
                                    "Tuvima+ · Server access",
                                ][j]
                            }
                        </small>
                    </span>
                    {user === j && icon("Check")}
                </button>
            ))}
            <small>
                Switching simulates different members. Changes last until
                reload.
            </small>
        </Panel>
    );
    const diff = (x) => (
        <div className="wdiff">
            <b>{label(x)}</b>
            <div className="wcompare">
                <div>
                    <small>Published</small>
                    {x.before || "No entry"}
                </div>
                <div>
                    <small>Proposed</small>
                    {x.after}
                    {x.role && " · " + x.role}
                </div>
            </div>
            <small>Reference · {x.source}</small>
        </div>
    );
    const activity = (
        <Panel title="Revision history">
            {accepted
                .sort((a, b) => b.rev - a.rev)
                .map((x) => (
                    <div key={x.rev}>
                        <h3>Revision {x.rev}</h3>
                        {diff(x)}
                    </div>
                ))}
            <h3>Revision 12</h3>
            <p>
                Added Shed Garvey as medic and verified the source for the crew
                list.
            </p>
            <h3>Revision 11</h3>
            <p>Separated the novel’s assignments from the television pilot.</p>
        </Panel>
    );
    const sources = (
        <Panel title="Sources">
            <h3>{book} · Chapter 1</h3>
            <p>
                Check the opening assignment and engineering roles in the novel.
                The ship and crew in this preview follow the book continuity.
            </p>
            <a
                href="https://www.supersummary.com/leviathan-wakes/prologue-chapter-11-summary/"
                target="_blank"
                rel="noreferrer"
            >
                Opening chapter summary ↗
            </a>
            <hr />
            <h3>Dulcinea · TV pilot</h3>
            <p>
                The pilot introduces Holden as second officer and shows him
                being considered for XO. The novel opens with Holden already
                serving as XO.
            </p>
            <a
                href="https://www.syfy.com/the-expanse/photos/dulcinea-season-1-episode-1"
                target="_blank"
                rel="noreferrer"
            >
                SYFY episode guide ↗
            </a>
            {accepted.map((x) => (
                <p key={x.rev}>
                    {label(x)} · {x.source}
                </p>
            ))}
        </Panel>
    );
    const thread = (
        <Panel title="Discussion">
            {posts.map((x, j) => (
                <div className="wpost" key={j}>
                    {face(people[x.u], x.u)}
                    <div>
                        <b>{people[x.u]}</b>
                        <p>{x.text}</p>
                    </div>
                </div>
            ))}
            <form
                onSubmit={(e) => {
                    e.preventDefault();
                    if (reply.trim()) {
                        P([...posts, { u: user, text: reply }]);
                        B("");
                    }
                }}
            >
                <label>
                    Reply as {people[user]}
                    <textarea
                        value={reply}
                        onChange={(e) => B(e.target.value)}
                        maxLength="600"
                    />
                </label>
                <Btn primary ico="Send">
                    Post reply
                </Btn>
            </form>
        </Panel>
    );
    useEffect(() => {
        if (page === "Edit" && !draft) start();
        if (page === "Preview" && !draft) go("Crew");
    }, [page]);
    let content;
    if (tabs.includes(page))
        content = (
            <>
                <section className="whero">
                    <div className="wheroInner">
                        <div className="wtag">
                            {icon("Book", 16)}Novel continuity
                        </div>
                        <h1>{ship.name}</h1>
                        <div className="wsub">
                            {ship.type} <span>·</span> {book}
                        </div>
                        <div className="wbuttons">
                            <Btn primary ico="Pen" onClick={start}>
                                {draft ? "Resume draft" : "Edit ship"}
                            </Btn>
                            <Btn
                                ico={follow ? "Check" : "Bookmark"}
                                onClick={() =>
                                    F({ ...follows, [user]: !follow })
                                }
                            >
                                {follow ? "Following" : "Follow"}
                            </Btn>
                        </div>
                    </div>
                </section>
                <nav className="wtabs">
                    {tabs.map((t) => (
                        <a
                            key={t}
                            href={"#" + t}
                            aria-current={page === t ? "page" : undefined}
                        >
                            {t}
                        </a>
                    ))}
                </nav>
                <div className="wcols">
                    <div>
                        {
                            {
                                Crew: roster,
                                Overview: overview,
                                Discussion: thread,
                                History: activity,
                                Sources: sources,
                            }[page]
                        }
                    </div>
                    {page === "Overview" ? <aside>{roster}</aside> : side}
                </div>
            </>
        );
    else if (
        ["Explore", "Expanse", "Characters", "TV", "Search"].includes(page)
    ) {
        const hits = [
            ["The Expanse", "World · Novels and television", "Expanse"],
            [ship.name, ship.type + " · Novels", "Crew"],
            [book, "Book · Novel continuity", "Sources"],
            ["Dulcinea", "Television · Season 1", "TV"],
            ...crew.map((c, j) => [c.name, c.role, "Person" + j]),
        ].filter((x) =>
            x.slice(0, 2).join(" ").toLowerCase().includes(query.toLowerCase()),
        );
        content = (
            <>
                <h1>
                    {
                        {
                            Explore: "Explore Worlds",
                            Expanse: "The Expanse",
                            Characters: "Characters",
                            TV: "The television pilot",
                            Search: "Search Worlds",
                        }[page]
                    }
                </h1>
                {page === "Search" ? (
                    <Panel title="Search results">
                        <input
                            aria-label="Search entries"
                            placeholder="Search ships, characters and titles"
                            type="search"
                            value={query}
                            onChange={(e) => S(e.target.value)}
                        />
                        {hits.length === 0 && (
                            <p>No match in this example World.</p>
                        )}
                        {hits.map(([n, t, p]) => (
                            <a key={n} className="wrow" href={"#" + p}>
                                <span>
                                    {n}
                                    <small>{t}</small>
                                </span>
                                {icon("ChevronRight")}
                            </a>
                        ))}
                    </Panel>
                ) : page === "TV" ? (
                    sources
                ) : page === "Characters" ? (
                    roster
                ) : (
                    <>
                        <a
                            className="whero"
                            href={page === "Explore" ? "#Expanse" : "#Crew"}
                        >
                            <div className="wheroInner">
                                <span className="wtag">
                                    {page === "Explore"
                                        ? "Featured world"
                                        : "Featured ship · Novels"}
                                </span>
                                <h2>
                                    {page === "Explore"
                                        ? "The Expanse"
                                        : ship.name}
                                </h2>
                                <span className="wsub">
                                    {page === "Explore"
                                        ? "James S. A. Corey"
                                        : ship.type}
                                </span>
                                <b className="wref">
                                    {page === "Explore"
                                        ? "Explore World"
                                        : "Meet the crew"}{" "}
                                    →
                                </b>
                            </div>
                        </a>
                        <div className="wcols" style={{ marginTop: 20 }}>
                            <div className="wstack">
                                <Panel title="Explore this World">
                                    {[
                                        [
                                            "Crew",
                                            ship.name,
                                            "Ships · " + ship.type,
                                        ],
                                        [
                                            "Characters",
                                            "Characters",
                                            crew.length + " crew profiles",
                                        ],
                                        ["Sources", book, "Novels"],
                                        [
                                            "TV",
                                            "Dulcinea",
                                            "Television adaptation",
                                        ],
                                    ].map(([p, n, t]) => (
                                        <a
                                            key={p}
                                            className="wrow"
                                            href={"#" + p}
                                        >
                                            <span>
                                                {n}
                                                <small>{t}</small>
                                            </span>
                                            {icon("ChevronRight")}
                                        </a>
                                    ))}
                                </Panel>
                                {page === "Expanse" && roster}
                            </div>
                            <aside className="wstack">
                                <Panel title="Take it home">
                                    <p>
                                        Import a snapshot by hand or connect a
                                        Library with Tuvima+.
                                    </p>
                                    <div className="wbuttons">
                                        <Btn
                                            ico="ArrowDown"
                                            onClick={() => go("Export")}
                                        >
                                            Download JSON
                                        </Btn>
                                        <Btn onClick={() => go("Library")}>
                                            Connect Library
                                        </Btn>
                                    </div>
                                </Panel>
                            </aside>
                        </div>
                    </>
                )}
            </>
        );
    } else if (/^Person\d+$/.test(page) && crew[+page.slice(6)]) {
        const c = crew[+page.slice(6)];
        content = (
            <div className="wcols">
                <Panel>
                    <h1>{c.name}</h1>
                    <p>{c.bio}</p>
                    <h3>Relationships</h3>
                    <a className="wrow" href="#Crew">
                        {icon("Globe")}
                        <span>
                            {ship.name}
                            <small>{c.role} · Novels</small>
                        </span>
                        {icon("ChevronRight")}
                    </a>
                    <p>Evidence · {c.source}</p>
                    <Btn onClick={() => start(true)} ico="Pen">
                        Edit crew assignment
                    </Btn>
                </Panel>
                {side}
            </div>
        );
    } else if (page === "Edit" && draft) {
        const field = (obj, key, text, save, multi = false) => (
            <label>
                {text}
                {multi ? (
                    <textarea
                        maxLength="350"
                        value={obj[key]}
                        onChange={(e) => save(e.target.value)}
                    />
                ) : (
                    <input
                        maxLength="75"
                        value={obj[key]}
                        onChange={(e) => save(e.target.value)}
                    />
                )}
            </label>
        );
        const shipField = (k, t, m) =>
            field(
                draft.ship,
                k,
                t,
                (v) => D({ ...draft, ship: { ...draft.ship, [k]: v } }),
                m,
            );
        const update = (j, key, v) =>
            D({
                ...draft,
                crew: draft.crew.map((c, i) =>
                    i === j ? { ...c, [key]: v } : c,
                ),
            });
        content = (
            <>
                <h1>Edit {ship.name}</h1>
                <div className="wcols">
                    <div className="wstack">
                        <Panel title="Ship details">
                            {shipField("name", "Name")}
                            {shipField("type", "Ship type")}
                            {shipField("about", "Overview", true)}
                        </Panel>
                        <div id="roster">
                            <Panel title="Crew assignments">
                                {draft.crew.map((c, j) => (
                                    <div key={j} className="wedit">
                                        {face(c.name, j)}
                                        {field(c, "role", c.name, (v) =>
                                            update(j, "role", v),
                                        )}
                                        {j >= crew.length && (
                                            <Btn
                                                onClick={() =>
                                                    D({
                                                        ...draft,
                                                        crew: draft.crew
                                                            .filter(
                                                                (_, i) =>
                                                                    i !== j,
                                                            )
                                                            .map((c, id) => ({
                                                                ...c,
                                                                id,
                                                            })),
                                                    })
                                                }
                                            >
                                                Remove
                                            </Btn>
                                        )}
                                    </div>
                                ))}
                                <hr />
                                <h3>Add a crew member</h3>
                                <label>
                                    Character
                                    <input
                                        value={pendingName}
                                        maxLength="60"
                                        placeholder="Name"
                                        onChange={(e) => A(e.target.value)}
                                    />
                                </label>
                                <label>
                                    Role
                                    <input
                                        value={pendingRole}
                                        maxLength="60"
                                        placeholder="Crew member"
                                        onChange={(e) => H(e.target.value)}
                                    />
                                </label>
                                <Btn
                                    ico="Plus"
                                    disabled={!pendingName.trim()}
                                    onClick={() => {
                                        if (
                                            draft.crew.some(
                                                (c) =>
                                                    c.name.toLowerCase() ===
                                                    pendingName
                                                        .trim()
                                                        .toLowerCase(),
                                            )
                                        ) {
                                            N("Already in this crew.");
                                            return;
                                        }
                                        D({
                                            ...draft,
                                            crew: [
                                                ...draft.crew,
                                                {
                                                    id: draft.crew.length,
                                                    name: pendingName.trim(),
                                                    role:
                                                        pendingRole.trim() ||
                                                        "Crew member",
                                                },
                                            ],
                                        });
                                        A("");
                                        H("");
                                    }}
                                >
                                    Add to draft
                                </Btn>
                            </Panel>
                        </div>
                    </div>
                    <aside className="wstack wsticky">
                        <Panel title="Evidence">
                            <p>{book} · Novels</p>
                            {field(
                                draft,
                                "source",
                                "Reference for these edits",
                                (v) => D({ ...draft, source: v }),
                            )}
                            <small>
                                Only group changes supported by the same source.
                                Your draft stays private until submission.
                            </small>
                            <div className="wbuttons">
                                <Btn primary onClick={review}>
                                    Preview changes
                                </Btn>
                                <Btn
                                    onClick={() => {
                                        D(null);
                                        A("");
                                        H("");
                                        go("Crew");
                                    }}
                                >
                                    Discard
                                </Btn>
                            </div>
                        </Panel>
                    </aside>
                </div>
            </>
        );
    } else if (page === "Preview" && draft) {
        content = (
            <Panel title="Preview changes">
                {changes.map((x, i) => (
                    <div key={i}>{diff(x)}</div>
                ))}
                <p>
                    Submitting as {people[user]}. Approved changes can appear in
                    contributor JSON and Tuvima+ updates. This preview sends
                    nothing.
                </p>
                <div className="wbuttons">
                    <Btn onClick={() => go("Edit")}>Back to draft</Btn>
                    <Btn primary onClick={submit}>
                        Submit for review
                    </Btn>
                </div>
            </Panel>
        );
    } else if (
        page === "Review" ||
        page === "Mine" ||
        page.startsWith("Case")
    ) {
        const idx = +page.slice(4),
            x = page.startsWith("Case") ? items[idx] : null;
        const list = items
            .map((v, i) => ({ ...v, i }))
            .filter((v) =>
                page === "Mine" ? v.author === user : v.status !== "Released",
            );
        const own = x?.author === user,
            can =
                x &&
                !own &&
                !x.votes.includes(user) &&
                x.status === "In review";
        content = (
            <>
                <h1>
                    {x
                        ? "Review change"
                        : page === "Mine"
                          ? "My contributions"
                          : "Review changes"}
                </h1>
                <div className="wcols">
                    <div className="wstack">
                        {x ? (
                            <Panel title={label(x)}>
                                <small>
                                    Submitted by {people[x.author]} · {x.status}
                                </small>
                                <p>{book} · Novel continuity</p>
                                {diff(x)}
                                <p>
                                    {x.note ||
                                        "Compare the proposed value with the cited section of the novel."}
                                </p>
                                <a href="#Sources">Check sources →</a>
                                {x.reason && (
                                    <p>Reviewer feedback · {x.reason}</p>
                                )}
                                <hr />
                                {can ? (
                                    <>
                                        <label>
                                            Reason for a request or objection
                                            <textarea
                                                maxLength="300"
                                                value={reason}
                                                onChange={(e) =>
                                                    R(e.target.value)
                                                }
                                            />
                                        </label>
                                        <div className="wbuttons">
                                            <Btn
                                                primary
                                                ico="Check"
                                                onClick={() =>
                                                    decide(idx, "Support")
                                                }
                                            >
                                                Support
                                            </Btn>
                                            <Btn
                                                disabled={!reason.trim()}
                                                onClick={() =>
                                                    decide(
                                                        idx,
                                                        "Needs evidence",
                                                    )
                                                }
                                            >
                                                Request evidence
                                            </Btn>
                                            <Btn
                                                disabled={!reason.trim()}
                                                onClick={() =>
                                                    decide(idx, "Disputed")
                                                }
                                            >
                                                Object
                                            </Btn>
                                            <Btn onClick={() => go("Review")}>
                                                Skip
                                            </Btn>
                                        </div>
                                    </>
                                ) : (
                                    <p>
                                        {own
                                            ? "You cannot approve your own proposal. "
                                            : ""}
                                        {x.votes.length} of 2 independent
                                        approvals.
                                    </p>
                                )}
                                {x.status === "Waiting period" && (
                                    <Btn
                                        primary
                                        onClick={() => decide(idx, "Publish")}
                                    >
                                        Simulate 24 hours and publish
                                    </Btn>
                                )}
                                {x.status === "Needs evidence" && own && (
                                    <form
                                        onSubmit={(e) => {
                                            e.preventDefault();
                                            Q(
                                                items.map((v, i) =>
                                                    i === idx
                                                        ? {
                                                              ...x,
                                                              source: reason.trim(),
                                                              reason: "",
                                                              votes: [],
                                                              status: "In review",
                                                          }
                                                        : v,
                                                ),
                                            );
                                            R("");
                                            N(
                                                "Evidence revised. Approval count reset.",
                                            );
                                        }}
                                    >
                                        <label>
                                            Replacement reference
                                            <input
                                                value={reason}
                                                onChange={(e) =>
                                                    R(e.target.value)
                                                }
                                            />
                                        </label>
                                        <Btn
                                            primary
                                            disabled={
                                                !reason.trim() ||
                                                reason.trim() === x.source
                                            }
                                        >
                                            Resubmit
                                        </Btn>
                                    </form>
                                )}
                                {x.status === "Disputed" && (
                                    <p>
                                        Held for independent stewards. The
                                        published value stays unchanged.
                                    </p>
                                )}
                                <p>
                                    <a href="#Review">All changes</a>
                                </p>
                            </Panel>
                        ) : (
                            <Panel
                                title={
                                    page === "Mine"
                                        ? people[user]
                                        : "Canterbury · Novels"
                                }
                            >
                                {!list.length && (
                                    <p>
                                        No changes here yet.{" "}
                                        <a href="#Crew">Explore the ship</a>
                                    </p>
                                )}
                                {list.map((v) => (
                                    <a
                                        className="wrow"
                                        key={v.i}
                                        href={"#Case" + v.i}
                                    >
                                        {face(people[v.author], v.author)}
                                        <span>
                                            {label(v)}
                                            <small>
                                                {v.before || "Add"} → {v.after}
                                            </small>
                                            <small>
                                                {v.status} · {people[v.author]}
                                            </small>
                                        </span>
                                        {icon("ChevronRight")}
                                    </a>
                                ))}
                            </Panel>
                        )}
                    </div>
                    {personaList}
                </div>
            </>
        );
    } else if (page === "Export" || page === "Library") {
        content = (
            <>
                <h1>
                    {page === "Export" ? "Download JSON" : "Connect Library"}
                </h1>
                <div className="wcols">
                    <Panel title="The Expanse">
                        {page === "Export" ? (
                            <>
                                <p>
                                    Revision {rev} · Novels · {crew.length} crew
                                    entries
                                </p>
                                {earned ? (
                                    <>
                                        <p>
                                            Your contribution qualifies for this
                                            World. This sample is unsigned and
                                            for inspection only.
                                        </p>
                                        <Btn
                                            primary
                                            ico="ArrowDown"
                                            onClick={download}
                                        >
                                            Download sample JSON
                                        </Btn>
                                    </>
                                ) : (
                                    <>
                                        <p>
                                            Earn a manual download by
                                            contributing an accepted edit to
                                            this World. Reviews alone do not
                                            qualify.
                                        </p>
                                        <Btn onClick={start}>
                                            Edit {ship.name}
                                        </Btn>
                                    </>
                                )}
                            </>
                        ) : plus ? (
                            <>
                                <h3>Home Library</h3>
                                <p>
                                    {linked
                                        ? "Connected · Revision " +
                                          rev +
                                          " · One book and one audiobook matched."
                                        : "Allow this simulated server to match public title identifiers and receive approved revisions."}
                                </p>
                                <Btn primary onClick={() => L(!linked)}>
                                    {linked
                                        ? "Disconnect preview"
                                        : "Authorize preview server"}
                                </Btn>
                            </>
                        ) : (
                            <p>
                                Tuvima+ lets a linked server automatically match
                                and update your titles. Try Ravi’s persona to
                                preview it.
                            </p>
                        )}
                    </Panel>
                    {personaList}
                </div>
            </>
        );
    } else
        content = (
            <div className="wstack">
                {personaList}
                <Panel title="Community menu">{links}</Panel>
            </div>
        );

    return (
        <>
            <header className="site-header">
                <div className="site-header-inner">
                    <a className="brand" href="#Explore">
                        <Wordmark />
                    </a>
                    <a className="header-crumb" href="#Explore">
                        Worlds
                    </a>
                    <form
                        className="header-search"
                        onSubmit={(e) => {
                            e.preventDefault();
                            go("Search");
                        }}
                    >
                        <span className="header-search-field">
                            {React.createElement(glyphs.SearchIcon, {
                                size: 16,
                                className: "header-search-icon",
                            })}
                            <input
                                type="search"
                                aria-label="Search Worlds"
                                value={query}
                                onChange={(e) => S(e.target.value)}
                                placeholder="Search Worlds"
                            />
                        </span>
                    </form>
                    <a
                        className="icon-button header-search-link"
                        href="#Search"
                        aria-label="Search"
                    >
                        {icon("Search")}
                    </a>
                    <div className="header-actions">
                        <button
                            className="icon-button"
                            aria-label="Edit ship"
                            onClick={start}
                        >
                            {icon("Plus", 23)}
                        </button>
                        <a
                            href="#Discussion"
                            className="icon-button"
                            aria-label="Discussion"
                        >
                            {icon("Message", 22)}
                        </a>
                        <a
                            href="#Review"
                            className="icon-button"
                            aria-label="Review changes"
                        >
                            {icon("Bell", 22)}
                        </a>
                        <a
                            className="icon-button"
                            href="#Persona"
                            aria-label="Switch persona"
                        >
                            {face(people[user], user)}
                        </a>
                    </div>
                </div>
            </header>
            <div className="app-body community-body community-body-strip">
                <aside className="community-strip">
                    {["Home", "Explore", "Globe", "Book"].map((key, j) => (
                        <a
                            key={key}
                            title={
                                [
                                    "Worlds home",
                                    "The Expanse",
                                    "Canterbury",
                                    "Library",
                                ][j]
                            }
                            className={
                                "icon-button " + (j === 2 ? "wsphere" : "")
                            }
                            href={
                                "#" +
                                ["Explore", "Expanse", "Crew", "Library"][j]
                            }
                        >
                            {icon(key, 23)}
                        </a>
                    ))}
                </aside>
                <aside className="side-nav community-nav">{links}</aside>
                <main className="page page-wide worlds">
                    <div className="wbread">
                        {crumbs}
                        <a className="preview" href="#Persona">
                            Preview · {people[user].split(" ")[0]}{" "}
                            {icon("ChevronDown", 16)}
                        </a>
                    </div>
                    {content}
                </main>
            </div>
            {notice && (
                <div className="wtoast" role="status">
                    {notice}
                </div>
            )}
            <nav className="bottom-bar">
                <ul>
                    {["Explore", "Crew", "Edit", "Review", "Persona"].map(
                        (p, j) => (
                            <li key={p}>
                                <a
                                    className="bottom-item"
                                    href={"#" + p}
                                    aria-current={
                                        p === page ? "page" : undefined
                                    }
                                    onClick={(e) => {
                                        if (j === 2) {
                                            e.preventDefault();
                                            start();
                                        }
                                    }}
                                >
                                    {icon(
                                        [
                                            "Explore",
                                            "People",
                                            "Pen",
                                            "Scales",
                                            "Person",
                                        ][j],
                                        22,
                                    )}
                                    <span className="bottom-label">
                                        {
                                            [
                                                "Worlds",
                                                "Crew",
                                                "Edit",
                                                "Review",
                                                "You",
                                            ][j]
                                        }
                                    </span>
                                </a>
                            </li>
                        ),
                    )}
                </ul>
            </nav>
        </>
    );
}
createRoot(document.getElementById("root")).render(<App />);
