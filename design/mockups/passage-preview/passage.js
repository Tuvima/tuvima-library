// Private, in-memory design fixture. These are neither Foliate CFIs nor LibriVox times.
const passage = (() => {
    const review = typeof recording === "undefined" ? null : recording;
    const pair = Object.freeze({
        profile: "demo",
        area: "library",
        ebook: "pg:41445:1818:excerpt-v1",
        audiobook: review ? "lv:2030:1818:review:" + review.id : "lv:2030:1818:synthetic-v1",
        canRead: true,
        canListen: true,
    });

    // Gutenberg #41445, first words of the specified paragraphs. See README for sources.
    const readingSample = "He passed his younger days perpetually occupied";
    const demo = [
        {volume: 1, chapter: 1, paragraph: 1, section: 6, start: 1000, end: 4000,
            words: "I am by birth a Genevese", confidence: "High"},
        {volume: 1, chapter: 1, paragraph: 2, section: 6, start: 5000, end: 9000,
            words: readingSample, confidence: "High"},
        {volume: 2, chapter: 1, paragraph: 1, section: 13, start: 1000, end: 4500,
            words: "Nothing is more painful to the human mind", confidence: "Possible"},
    ];
    // The two manually cut clips each start at their own zero. Exclude all synthetic timing.
    const anchors = (review ? demo.slice(1).map(row => ({
        ...row, start: 0, end: 5000, confidence: "Possible",
    })) : demo).map(Object.freeze);
    Object.freeze(anchors);

    const saved = Object.freeze({
        ebook: Object.freeze({volume: 1, chapter: 1, paragraph: 2}),
        audiobook: Object.freeze({section: 13, ms: review ? 0 : 1800}),
    });

    function containsText(row, place) {
        return row.volume === place.volume && row.chapter === place.chapter && row.paragraph === place.paragraph;
    }

    function containsTime(row, place) {
        return row.section === place.section && row.start <= place.ms && place.ms < row.end;
    }

    // Require a unique passage in both directions. Never guess from a chapter number or a percentage.
    function preview(context, from, place, rows = anchors) {
        if (!Object.keys(pair).every(key => context?.[key] === pair[key])) return null;
        if (!place || !Array.isArray(rows)) return null;
        const reading = from === "ebook";
        if (!reading && (from !== "audiobook" || !Number.isSafeInteger(place.ms))) return null;
        const matches = rows.filter(row => reading ? containsText(row, place) : containsTime(row, place));
        if (matches.length !== 1) return null;
        const cue = matches[0];
        if (rows.some(other => other !== cue && (containsText(other, cue) ||
            (other.section === cue.section && other.start < cue.end && cue.start < other.end)))) return null;

        const {volume, chapter, paragraph, section, start, words, confidence} = cue;
        const target = reading ? {section, ms: start} : {volume, chapter, paragraph};
        return Object.freeze({pair, to: reading ? "audiobook" : "ebook", target: Object.freeze(target), words, confidence});
    }

    // Recheck the snapshot on confirmation. Return a one-time destination only.
    function confirm(context, from, reviewed) {
        const current = preview(context, from, saved[from]);
        if (!current || reviewed?.pair !== pair || current.to !== reviewed.to || current.words !== reviewed.words ||
            current.confidence !== reviewed.confidence ||
            !Object.keys(current.target).every(key => current.target[key] === reviewed.target?.[key])) return null;
        return current.target;
    }

    return {review, pair, anchors, saved, readingSample, preview, confirm};
})();

if (typeof module !== "undefined") module.exports = passage;
