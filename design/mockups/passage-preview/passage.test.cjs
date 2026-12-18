const {test} = require("node:test");
const assert = require("node:assert/strict");
const {pair, anchors, saved, preview, confirm} = require("./passage.js");

test("the same paragraph resolves in both directions, including chapter I in two volumes", () => {
    for (const {volume, chapter, paragraph, section, start, end, words} of anchors) {
        const source = {volume, chapter, paragraph};
        const audio = preview(pair, "ebook", source);
        assert.deepEqual(audio.target, {section, ms: start});
        for (const ms of [start, end - 1]) {
            const reading = preview(pair, "audiobook", {section, ms});
            assert.deepEqual(reading.target, source);
            assert.equal(reading.words, words);
        }
    }
    assert.equal(preview(pair, "ebook", {volume: 1, chapter: 1, paragraph: 1}).target.section, 6);
    assert.equal(preview(pair, "ebook", {volume: 2, chapter: 1, paragraph: 1}).target.section, 13);
});

test("both confidence labels require a fresh review and leave both saved places untouched", () => {
    const before = structuredClone(saved);
    for (const from of ["ebook", "audiobook"]) {
        const result = preview(pair, from, saved[from]);
        assert.equal(result.confidence, from === "ebook" ? "High" : "Possible");
        assert.equal(confirm(pair, from, null), null);
        assert.equal(confirm(pair, from, {...result, pair: {...pair, audiobook: "other"}}), null);
        assert.equal(confirm(pair, from, {...result, target: {}}), null);
        assert.equal(confirm(pair, from, {...result, confidence: "Changed"}), null);
        assert.equal(confirm(pair, result.to, result), null);
        assert.deepEqual(confirm(pair, from, result), result.target);
        assert.notDeepEqual(result.target, saved[result.to]);
    }
    assert.deepEqual(saved, before);
});

test("mismatched edition, recording, profile or Vault fails before preview and on confirmation", () => {
    for (const change of [{ebook: "pg:42324:1831:excerpt-v1"}, {audiobook: "different"},
        {canRead: false}, {canListen: false}, {profile: "other"}, {profile: undefined}, {area: "vault"}]) {
        for (const from of ["ebook", "audiobook"]) {
            const other = {...pair, ...change};
            assert.equal(preview(other, from, saved[from]), null);
            assert.equal(confirm(other, from, preview(pair, from, saved[from])), null);
        }
    }
});

test("the same opening words cannot bridge the 1831 revision", () => {
    const first = {volume: 1, chapter: 1, paragraph: 1};
    assert.equal(preview(pair, "ebook", first).words, "I am by birth a Genevese");
    assert.equal(preview({...pair, ebook: "pg:42324:1831:excerpt-v1"}, "ebook", first), null);
});

test("gaps, wrong section, imprecise text and unknown formats give no suggestion", () => {
    for (const ms of [-1, 0, 999, 4000, 4999, 9000, NaN, "5000", 5000.1]) {
        assert.equal(preview(pair, "audiobook", {section: 6, ms}), null);
    }
    assert.equal(preview(pair, "audiobook", {section: 1, ms: 1800}), null);
    assert.equal(preview(pair, "ebook", {chapter: 1, paragraph: 2}), null);
    assert.equal(preview(pair, "ebook", {...saved.ebook, paragraph: 3}), null);
    assert.equal(preview(pair, "movie", saved.audiobook), null);
});

test("ambiguous text and overlapping time windows fail in either direction", () => {
    const first = anchors[0];
    const overlap = {...first, paragraph: 3, start: 3900, end: 4500};
    const repeated = {...first, section: 17};
    for (const other of [overlap, repeated]) {
        assert.equal(preview(pair, "ebook", first, [first, other]), null);
        assert.equal(preview(pair, "audiobook", {section: 6, ms: 2000}, [first, other]), null);
    }
});
