// Synthetic aggregate counts only. Keep the disabled states independent of editorial approval.
export const thresholdFloor = 10;
export function meetsDemand(count, threshold) {
    return (
        Number.isSafeInteger(count) &&
        Number.isSafeInteger(threshold) &&
        threshold >= thresholdFloor &&
        count >= threshold
    );
}
export const demand = [
    {
        name: "The Expanse",
        type: "World",
        servers: 680,
        scope: "Distinct servers with any matched work",
        job: null,
    },
    {
        name: "James Holden",
        type: "Character",
        servers: 420,
        scope: "Leviathan Wakes · Book or audiobook",
        job: 0,
    },
    {
        name: "Canterbury",
        type: "Ship",
        servers: 420,
        scope: "Leviathan Wakes · Book or audiobook",
        job: 1,
    },
    {
        name: "A later story",
        type: "Comic location",
        servers: 38,
        scope: "Example issue · The Expanse",
        job: null,
    },
    {
        name: "Harbor Lights",
        type: "Film World",
        servers: null,
        scope: "Fictional low-demand film",
        job: null,
    },
];
