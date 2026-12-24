import test from "node:test";
import assert from "node:assert/strict";
import { locatePassage } from "../../../src/MediaEngine.Web/wwwroot/js/reading-sync.js";

function documentFor(data) {
    const node = { data, parentElement: { closest: () => null } };
    return {
        body: { contains: el => el === node },
        createTreeWalker: () => {
            let next = node;
            return { nextNode() { const current = next; next = null; return current; } };
        },
        createRange: () => ({
            setStart(_, offset) { this.start = offset; },
            setEnd(_, offset) { this.end = offset; }
        })
    };
}

function check(text) {
    let value = 2166136261;
    for (const char of text) value = Math.imul(value ^ char.charCodeAt(0), 16777619);
    return value >>> 0;
}

const line = "They ran. Stay here. Wait outside.";
const short = {
    firstWord: 2, lastWord: 3, matchedWords: 2, wordCheck: check("stay here"),
    contextBefore: 2, contextCheck: check("they ran stay here wait outside"), isSentence: true
};

test("a short sentence is located using its six-word context but highlights only the sentence", () => {
    const range = locatePassage(documentFor(line), short, true);
    assert.equal(line.slice(range.start, range.end), "Stay here");
});

test("missing, changed, or repeated evidence cannot authorize a short sentence", () => {
    assert.equal(locatePassage(documentFor(line), { ...short, contextCheck: null }, true), null);
    assert.equal(locatePassage(documentFor(line), { ...short, contextBefore: 5 }, true), null);
    assert.equal(locatePassage(documentFor(line.replace("ran", "walked")), short, true), null);
    assert.equal(locatePassage(documentFor(line + " " + line), short, true), null);
});
