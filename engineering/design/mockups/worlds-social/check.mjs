import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { worlds, graph, formats, refs } from "./catalog.js";

// If Library adds another kind, make its treatment explicit in the prototype.
const file = new URL(
    "../../../../src/MediaEngine.Domain/Enums/MediaType.cs",
    import.meta.url,
);
const types = readFileSync(file, "utf8")
    .split("{")[1]
    .split("}")[0]
    .replace(/\/\/[^\n]*/g, "")
    .split(",")
    .map((x) => x.trim())
    .filter((x) => x && !x.startsWith("Unknown"));
assert.deepEqual(formats.map((f) => f.type).sort(), types.sort());
for (const world of worlds)
    for (const tag of world.tags) assert(types.includes(tag));
for (const row of formats) {
    for (const key of [
        "title",
        "scope",
        "identity",
        "credits",
        "anchor",
        "note",
        "status",
    ])
        assert(row[key]?.trim(), row.type + " " + key);
    if (row.source) assert(refs[row.source]);
}
assert.equal(formats.find((f) => f.type === "Videos").status, "Private");
assert.equal(formats.find((f) => f.type === "Movies").status, "Outside scope");
const crew = Array.from({ length: 5 }, (_, i) => ({
    name: "Member " + i,
    role: "Role " + i,
}));
const model = graph(crew, { name: "Canterbury", type: "Ice hauler" });
assert.equal(new Set(model.nodes.map((n) => n.id)).size, model.nodes.length);
for (const node of model.nodes) {
    assert(refs[node.ref]);
    assert(model.links(node.id).length);
    for (const { node: other, scope, verb } of model.links(node.id)) {
        assert(verb && other && scope);
        assert(
            model
                .links(other.id)
                .some((l) => l.node.id === node.id && l.scope === scope),
        );
    }
}
assert(model.links("Crew").some((x) => x.verb === "Role 0"));
console.log(
    "Covered " +
        types.length +
        " concrete types and verified " +
        model.edges.length +
        " two-way relationships.",
);
import { snapshot, initial, initials } from "./release.js";
const txt = JSON.stringify(
    snapshot(
        initial.map((p) => ({
            ...p,
            artwork: "secret.jpg",
            prompt: "secret prompt",
        })),
        { ...initials, image: "private.webp" },
    ),
);
assert(
    !/secret|https?:|portrait|\.webp|image|prompt|data:|\.jpg|budget/i.test(
        txt,
    ),
);
assert.throws(() =>
    snapshot(initial, { ...initials, about: "data:image/png;base64,abc" }),
);
assert.throws(() =>
    snapshot(initial, { ...initials, about: "https://example.org/photo" }),
);
assert.equal(snapshot().entries.length, model.nodes.length);
console.log("Text export checks passed.");
import { meetsDemand } from "./demand.js";
for (const [count, limit, result] of [
    [null, 100, false],
    [99, 100, false],
    [100, 100, true],
    [101, 100, true],
    [999, 1, false],
    [250, 500, false],
    [NaN, 100, false],
])
    assert.equal(meetsDemand(count, limit), result);
console.log("Demand checks passed.");
