import { graph, refs, formats } from "./catalog.js";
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
const initials = {
    name: "Canterbury",
    type: "Ice hauler",
    about: "The Canterbury hauls ice from Saturn’s rings to the Belt. On a routine run, its crew picks up a distress signal from the Scopuli.",
};

export { book, initial, initials };
export function snapshot(crew = initial, ship = initials, revision = 12) {
    const model = graph(crew, ship);
    const payload = {
        schemaVersion: 1,
        preview: true,
        world: "The Expanse",
        revision,
        works: formats
            .filter((f) => f.source)
            .map(({ title, type, scope }) => ({ title, type, scope })),
        entries: model.nodes.map(({ id, name, kind, role, bio, ref }) => ({
            id,
            name,
            kind,
            role,
            description: bio,
            reference: refs[ref][0],
        })),
        relationships: model.edges.map(
            ([from, to, relation, inverse, continuity = "Novels"]) => ({
                from,
                to,
                relation,
                inverse,
                continuity,
            }),
        ),
        crew: crew.map(({ id, name, role, source }) => ({
            id: "Person" + id,
            name,
            role,
            source,
        })),
        ship: { name: ship.name, type: ship.type, description: ship.about },
    };
    // Only the editorial fields above are serializable. Fail closed for pasted media references in sample edits.
    JSON.stringify(payload, (_, v) => {
        if (
            typeof v === "string" &&
            /(?:https?:|www\.|data:|blob:|file:|<\s*(?:img|svg)|\.(?:png|gif|jpe?g|webp|avif|svg)\b|[a-z0-9+/]{100})/i.test(
                v,
            )
        )
            throw Error("Unsupported media or link in text");
        return v;
    });
    return payload;
}
