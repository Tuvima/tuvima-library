import { demand, meetsDemand, thresholdFloor } from "./demand.js";
import React, { useState } from "react";
import { createRoot } from "react-dom/client";
import { Wordmark } from "@social/Wordmark";
import * as glyphs from "@social/Icons";
import { snapshot } from "./release.js";
import { refs, formats } from "./catalog.js";

const ico = (key, size = 20) =>
    React.createElement(glyphs[key + "Icon"], { size });
const money = (v) =>
    v.toLocaleString("en-US", { style: "currency", currency: "USD" });
const rate = (250 * 5 + 2000 * 30) / 1e6;
const nav = [
    ["Overview", "Apps"],
    ["Artwork queue", "Image"],
    ["Budget", "Sliders"],
    ["Text release", "Book"],
    ["Coverage", "List"],
    ["Demand", "People"],
    ["Local findings", "Book"],
    ["Decision log", "Clock"],
];
const jobs = [
    {
        name: "James Holden",
        type: "Character",
        reason: "Appearance unverified",
        known: "Executive officer aboard an ice hauler",
        unknown: "Facial features, uniform, insignia",
        prompt: "Illustrate the executive officer at a navigation console aboard an industrial ice hauler, facing away. Conceal facial details. Avoid identifiable performers, logos, lettering and recognizable costumes.",
    },
    {
        name: "Canterbury",
        type: "Ship",
        reason: "New illustration",
        known: "Ice freighter working near Saturn",
        unknown: "Exact hull, markings and dimensions",
        prompt: "Illustrate a working ice freighter near Saturn. An original industrial silhouette against a dark sky. No emblems, lettering or hull numbers.",
    },
];
const data = snapshot();
function Box({ title, children }) {
    return (
        <section className="wbox">
            <h2>{title}</h2>
            {children}
        </section>
    );
}
function Admin() {
    const [tab, set] = useState(0),
        [selected, S] = useState(0),
        [log, record] = useState([]),
        [pause, P] = useState(false);
    const [cap, L] = useState(10),
        [initial, I] = useState(100),
        [monthly, M] = useState(10),
        [attempts, A] = useState(2);
    const [queue, Q] = useState(
        jobs.map(() => ({
            state: "Waiting",
            checks: [false, false, false],
            runs: 0,
        })),
    );
    const [assigned, assign] = useState([]);
    const [text, T] = useState(false),
        [audit, V] = useState(false);
    const [triage, route] = useState("");
    const [minimum, setMin] = useState(100),
        [proposed, propose] = useState(100);
    const countFor = (i) => demand.find((row) => row.job === i)?.servers;
    const eligible = (i) => meetsDemand(countFor(i), minimum);
    const job = jobs[selected],
        item = queue[selected],
        spent = queue.reduce((n, q) => n + q.runs * rate, 0);
    const note = (message) => record([message, ...log]);
    function update(patch) {
        Q(queue.map((q, i) => (i === selected ? { ...q, ...patch } : q)));
    }
    function act(state, extra = {}) {
        if (state === "Draft" && blocked) return;
        update({ state, ...extra });
        note(job.name + " · " + state);
    }
    const blocked =
        !eligible(selected) ||
        pause ||
        spent + rate > cap ||
        item.runs >= attempts ||
        !item.checks[0] ||
        !item.checks[1];
    const open = (i) => {
        S(i);
        set(1);
    };
    const metric = (title, value, sub) => (
        <div className="wbox">
            <small>
                {ico(
                    title === "Artwork queue"
                        ? "Image"
                        : title === "Approved text"
                          ? "Book"
                          : "Sliders",
                    18,
                )}
                {title}
            </small>
            <h2>{value}</h2>
            <small>{sub}</small>
        </div>
    );
    const pending = queue.filter(
        (q, i) =>
            !["Held", "Removed", "Approved"].includes(q.state) &&
            (q.state !== "Waiting" || eligible(i)),
    ).length;
    const list = (
        <Box title="Illustration requests">
            {jobs.map((j, i) => (
                <button key={i} className="wrow" onClick={() => open(i)}>
                    <span className="sigil23">
                        {ico(i ? "Beacon" : "Person")}
                    </span>
                    <span>
                        {j.name}
                        <small>
                            {j.type} · {countFor(i)} servers ·{" "}
                            {queue[i].state === "Waiting" && !eligible(i)
                                ? "Below threshold"
                                : queue[i].state}
                        </small>
                    </span>
                    {ico("ChevronRight")}
                </button>
            ))}
        </Box>
    );
    const controls = (
        <Box title="Generation controls">
            <button className="btn btn-small" onClick={() => set(5)}>
                Demand threshold · {minimum} servers
            </button>
            <p>
                {pause
                    ? "Paused by an administrator"
                    : "Requests require manual clearance"}
            </p>
            <p>
                {money(spent)} simulated usage of {money(cap)} monthly limit
            </p>
            <div className="wbuttons">
                <button
                    className="btn btn-small"
                    onClick={() => {
                        P(!pause);
                        note(pause ? "Queue enabled" : "Queue paused");
                    }}
                >
                    {pause ? "Resume queue" : "Pause queue"}
                </button>
                <button
                    className="btn btn-primary btn-small"
                    onClick={() => set(2)}
                >
                    Manage budget
                </button>
            </div>
        </Box>
    );
    const logList = (
        <Box title="Decision log">
            {log.length ? (
                log.map((msg, i) => (
                    <p key={i}>
                        {log.length - i} · {msg}
                    </p>
                ))
            ) : (
                <p>No actions in this session.</p>
            )}
        </Box>
    );
    return (
        <>
            <header className="site-header">
                <div className="site-header-inner">
                    <span className="brand">
                        <Wordmark />
                    </span>
                    <b>Worlds administration</b>
                    <span
                        style={{
                            marginLeft: "auto",
                            color: "var(--text-muted)",
                        }}
                    >
                        Staff preview
                    </span>
                </div>
            </header>
            <main className="page page-wide worlds">
                <nav className="wtabs dnav">
                    {nav.map(([name, key], i) => (
                        <a
                            key={i}
                            href={"#section" + i}
                            aria-current={i === tab ? "page" : undefined}
                            onClick={(e) => {
                                e.preventDefault();
                                set(i);
                            }}
                        >
                            {ico(key, 16)} {name}
                        </a>
                    ))}
                </nav>
                <div className="wbread">
                    <h1>{nav[tab][0]}</h1>
                    <small>
                        {tab === 5 || tab === 0 ? "All Worlds" : "The Expanse"}{" "}
                        · Simulation
                    </small>
                </div>
                {tab === 0 ? (
                    <div className="wstack">
                        <div className="stats23">
                            {metric(
                                "Artwork queue",
                                pending,
                                "Requests to assess",
                            )}
                            {metric(
                                "Approved text",
                                "Revision " + data.revision,
                                data.entries.length +
                                    " entries · " +
                                    data.relationships.length +
                                    " relationships",
                            )}
                            {metric(
                                "Monthly usage",
                                money(spent),
                                "Limit " + money(cap),
                            )}
                        </div>
                        <div className="wcols">
                            <div className="wstack">
                                {list}
                                <Box title="Contributor download">
                                    <p>
                                        Publish the reviewed facts independently
                                        of artwork approval. Check the exact
                                        member payload before release.
                                    </p>
                                    <button
                                        className="btn btn-small"
                                        onClick={() => set(3)}
                                    >
                                        Inspect release
                                    </button>
                                </Box>
                            </div>
                            <div className="wstack">
                                {controls}
                                {logList}
                            </div>
                        </div>
                    </div>
                ) : tab === 1 ? (
                    <div className="wcols">
                        <div className="wstack">
                            <Box title={job.name}>
                                <small>
                                    {job.type} · Leviathan Wakes · Novel
                                    continuity
                                </small>
                                <p role="status">
                                    {countFor(selected)} distinct servers ·{" "}
                                    {eligible(selected)
                                        ? "Demand threshold met"
                                        : "Below threshold · New generation blocked"}
                                </p>
                                <p>Supported · {job.known}</p>
                                <p>Unknown · {job.unknown}</p>
                                <a
                                    href={refs.novel[1]}
                                    target="_blank"
                                    rel="noreferrer"
                                >
                                    Check the source ↗
                                </a>
                                <h3>Proposed prompt</h3>
                                <p>{job.prompt}</p>
                                <p>
                                    Exclude performer names, private media,
                                    reference photos, fan designs and verbatim
                                    prose. A credited performer is insufficient
                                    to identify an in-character image.
                                </p>
                                {item.state === "Draft" && (
                                    <div>
                                        {selected === 1 ? (
                                            <div className="dship"></div>
                                        ) : (
                                            <p>
                                                Draft placeholder · No model
                                                call
                                            </p>
                                        )}
                                        <small>
                                            Simulation only. Production requires
                                            inspection of the actual output.
                                        </small>
                                    </div>
                                )}
                                {[
                                    "Input, model and intended delivery rights checked",
                                    "Scope and story details supported",
                                    "Output checked for resemblance, copied designs and spoilers",
                                ].map((t, i) => (
                                    <label key={t} className="gap23">
                                        <input
                                            type="checkbox"
                                            checked={item.checks[i]}
                                            disabled={
                                                i === 2
                                                    ? item.state !== "Draft"
                                                    : item.state !== "Waiting"
                                            }
                                            onChange={(e) =>
                                                update({
                                                    checks: item.checks.map(
                                                        (v, j) =>
                                                            i === j
                                                                ? e.target
                                                                      .checked
                                                                : v,
                                                    ),
                                                })
                                            }
                                        />
                                        {t}
                                    </label>
                                ))}
                                <p role="status">
                                    {item.state} · {item.runs} attempts ·{" "}
                                    {money(item.runs * rate)}
                                </p>
                                <div className="wbuttons">
                                    {item.state === "Waiting" && (
                                        <button
                                            className="btn btn-primary btn-small"
                                            disabled={blocked}
                                            onClick={() =>
                                                act("Draft", {
                                                    runs: item.runs + 1,
                                                })
                                            }
                                        >
                                            Simulate draft
                                        </button>
                                    )}
                                    {item.state === "Draft" && (
                                        <button
                                            className="btn btn-primary btn-small"
                                            disabled={!item.checks[2]}
                                            onClick={() =>
                                                act("Independent review")
                                            }
                                        >
                                            Send for review
                                        </button>
                                    )}
                                    {item.state === "Independent review" && (
                                        <button
                                            className="btn btn-primary btn-small"
                                            onClick={() => act("Approved")}
                                        >
                                            Simulate second approval
                                        </button>
                                    )}
                                    {item.state === "Approved" ? (
                                        <button
                                            className="btn btn-small"
                                            onClick={() => act("Removed")}
                                        >
                                            Withdraw illustration
                                        </button>
                                    ) : item.state === "Held" ||
                                      item.state === "Removed" ? (
                                        <button
                                            className="btn btn-small"
                                            onClick={() =>
                                                act("Waiting", {
                                                    checks: [
                                                        false,
                                                        false,
                                                        false,
                                                    ],
                                                })
                                            }
                                        >
                                            Reopen
                                        </button>
                                    ) : (
                                        <button
                                            className="btn btn-small"
                                            onClick={() => act("Held")}
                                        >
                                            Hold
                                        </button>
                                    )}
                                </div>
                                {blocked && item.state === "Waiting" && (
                                    <small>
                                        Confirm source and rights, check the
                                        budget, attempt limit and queue status.
                                    </small>
                                )}
                            </Box>
                        </div>
                        <aside className="wstack">
                            {list}
                            {controls}
                        </aside>
                    </div>
                ) : tab === 2 ? (
                    <div className="wcols">
                        <Box title="Illustration estimate">
                            {[
                                [initial, I, "Initial subjects"],
                                [monthly, M, "New or replaced each month"],
                                [attempts, A, "Maximum attempts per subject"],
                                [cap, L, "Monthly spending limit in USD"],
                            ].map(([v, fn, k]) => (
                                <label key={k}>
                                    {k}
                                    <input
                                        type="number"
                                        value={v}
                                        min={0}
                                        max={1000000}
                                        onChange={(e) =>
                                            fn(
                                                Math.min(
                                                    1e6,
                                                    Math.max(
                                                        0,
                                                        Math.trunc(
                                                            Number(
                                                                e.target.value,
                                                            ),
                                                        ),
                                                    ),
                                                ),
                                            )
                                        }
                                    />
                                </label>
                            ))}
                            <small>
                                Session settings apply to the simulated queue
                                only.
                            </small>
                            <p>
                                Example per attempt · 250 text input tokens at
                                $5 per million and 2,000 image output tokens at
                                $30 per million. Actual usage varies. Excludes
                                storage, delivery, labor and image inputs.
                            </p>
                            <a
                                href="https://developers.openai.com/api/docs/models/gpt-image-2.5-sunburst"
                                target="_blank"
                                rel="noreferrer"
                            >
                                Standard rates ↗
                            </a>
                        </Box>
                        <aside className="wstack">
                            <Box title="Forecast">
                                <dl>
                                    <dt>Initial</dt>
                                    <dd>{money(rate * initial * attempts)}</dd>
                                    <dt>Monthly</dt>
                                    <dd>{money(rate * monthly * attempts)}</dd>
                                    <dt>Year one</dt>
                                    <dd>
                                        {money(
                                            rate *
                                                (initial + 12 * monthly) *
                                                attempts,
                                        )}
                                    </dd>
                                </dl>
                                <p role="status">
                                    {rate * monthly * attempts > cap
                                        ? "Over monthly budget"
                                        : "Within monthly budget"}
                                    . Approve initial work separately.
                                </p>
                            </Box>
                            {controls}
                        </aside>
                    </div>
                ) : tab === 3 ? (
                    <div className="wcols">
                        <Box title="Member JSON · Revision 12">
                            <p>
                                Approved example text only. This is the same
                                serializer as the member download. No image
                                files, image references, prompts or billing
                                details.
                            </p>
                            <pre
                                style={{
                                    maxHeight: 440,
                                    overflow: "auto",
                                    whiteSpace: "pre-wrap",
                                }}
                            >
                                {JSON.stringify(data, null, 2)}
                            </pre>
                        </Box>
                        <Box title="Release checks">
                            <p>
                                {data.entries.length} entries ·{" "}
                                {data.relationships.length} links · No media
                            </p>
                            <label className="gap23">
                                <input
                                    type="checkbox"
                                    checked={audit}
                                    onChange={(e) => V(e.target.checked)}
                                    disabled={text}
                                />
                                Evidence and distribution terms reviewed
                            </label>
                            <button
                                className="btn btn-small btn-primary"
                                disabled={!audit || text}
                                onClick={() => {
                                    T(true);
                                    note("Text release marked ready");
                                }}
                            >
                                {text
                                    ? "Ready for signing"
                                    : "Mark ready for signing"}
                            </button>
                            <small>
                                Preview only. No signing or distribution occurs.
                            </small>
                        </Box>
                    </div>
                ) : tab === 4 ? (
                    <div className="wcols">
                        <Box title="Reference gaps">
                            <p>
                                Send missing evidence to community reviewers.
                                Requests do not change the approved release.
                            </p>
                            {formats
                                .filter((f) => f.source)
                                .map((f) => (
                                    <div key={f.type} className="wrow">
                                        <span>
                                            {f.type} · {f.title}
                                            <small>
                                                {f.anchor} · {f.status}
                                            </small>
                                        </span>
                                        <button
                                            className="btn btn-small"
                                            disabled={assigned.includes(f.type)}
                                            onClick={() => {
                                                assign([...assigned, f.type]);
                                                note(
                                                    f.type +
                                                        " · Evidence requested",
                                                );
                                            }}
                                        >
                                            {assigned.includes(f.type)
                                                ? "Requested"
                                                : "Request check"}
                                        </button>
                                    </div>
                                ))}
                        </Box>
                        <aside className="wstack">
                            <Box title="Outside this release">
                                <p>Movies · No film in this example World.</p>
                                <p>Videos · Private records stay in Library.</p>
                            </Box>
                            {logList}
                        </aside>
                    </div>
                ) : tab === 5 ? (
                    <div className="wcols">
                        <Box title="Artwork demand">
                            <p>
                                Illustrative counts from the last 90 days. Each
                                opted-in Library server counts once per subject,
                                across copies and formats. Text stays available
                                at every level.
                            </p>
                            {demand.map((row) => (
                                <div key={row.name} className="wrow">
                                    <span>
                                        {row.name}
                                        <small>
                                            {row.type} · {row.scope}
                                        </small>
                                        <small>
                                            {row.servers === null
                                                ? "Below reporting floor"
                                                : row.servers + " servers"}{" "}
                                            ·{" "}
                                            {meetsDemand(row.servers, minimum)
                                                ? "Eligible for consideration"
                                                : "Text only"}
                                        </small>
                                    </span>
                                    {row.job !== null && (
                                        <button
                                            className="btn btn-small"
                                            onClick={() => open(row.job)}
                                        >
                                            Inspect
                                        </button>
                                    )}
                                </div>
                            ))}
                        </Box>
                        <aside className="wstack">
                            <Box title="Minimum audience">
                                <label>
                                    Distinct servers
                                    <input
                                        type="number"
                                        min={thresholdFloor}
                                        step="1"
                                        value={proposed}
                                        onChange={(e) =>
                                            propose(Number(e.target.value))
                                        }
                                    />
                                </label>
                                <p>
                                    Current minimum · {minimum}. Changes affect
                                    new attempts and retries. Existing approved
                                    artwork is retained.
                                </p>
                                <button
                                    className="btn btn-primary btn-small"
                                    disabled={
                                        !Number.isSafeInteger(proposed) ||
                                        proposed < thresholdFloor ||
                                        proposed === minimum
                                    }
                                    onClick={() => {
                                        setMin(proposed);
                                        note(
                                            "Threshold changed from " +
                                                minimum +
                                                " to " +
                                                proposed +
                                                " servers",
                                        );
                                    }}
                                >
                                    Apply threshold
                                </button>
                                <small>
                                    Eligibility opens a review. It never
                                    triggers generation.
                                </small>
                            </Box>
                            {logList}
                        </aside>
                    </div>
                ) : tab === 6 ? (
                    <div className="wcols">
                        <Box title="Leviathan Wakes · Chapter 1">
                            <p>
                                Three example submissions, two recordings. The
                                server keeps the private passage match and
                                playback position.
                            </p>
                            <div className="wrow">
                                <span>
                                    Jefferson Mays · Example edition A
                                    <small>
                                        001 · Prologue → 002 · Chapter 1 ·
                                        Holden
                                    </small>
                                    <small>
                                        Two reports · Same source revision · One
                                        evidence record
                                    </small>
                                </span>
                            </div>
                            <div className="wrow">
                                <span>
                                    Other recording · Edition B
                                    <small>001 · Chapter 1 · Holden</small>
                                    <small>
                                        Different chapter layout · Keep separate
                                    </small>
                                </span>
                            </div>
                            <p>
                                Compare the public edition identifiers and
                                chapter list. A matching model prediction is
                                never independent corroboration.
                            </p>
                            <div className="wbuttons">
                                {[
                                    "Request edition proof",
                                    "Route A for review",
                                    "Hold conflict",
                                ].map((option) => (
                                    <button
                                        className="btn btn-small"
                                        key={option}
                                        onClick={() => {
                                            route(option);
                                            note(
                                                "Chapter suggestion · " +
                                                    option,
                                            );
                                        }}
                                    >
                                        {option}
                                    </button>
                                ))}
                            </div>
                            <p role="status">{triage || "Awaiting decision"}</p>
                        </Box>
                        <Box title="Before distribution">
                            <p>
                                Require a permitted source, exact edition match
                                and normal community approval. Release labels
                                with evidence. Exclude private text, audio,
                                exact offsets and progress.
                            </p>
                            <p>
                                Existing track names and personal edits take
                                priority. Withdraw incorrect suggestions through
                                the revision feed.
                            </p>
                        </Box>
                    </div>
                ) : (
                    logList
                )}
            </main>
        </>
    );
}
createRoot(document.getElementById("root")).render(<Admin />);
