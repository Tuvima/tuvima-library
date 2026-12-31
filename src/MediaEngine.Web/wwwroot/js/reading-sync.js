// The Engine counts words in the entire XHTML resource, including its title.
// Bind the result to a visible text node only after checking the exact matched words.
export function locatePassage(doc, anchor, full = false, adaptation = false) {
    const words = [];
    const walker = doc.createTreeWalker(doc.documentElement, 4 /* SHOW_TEXT */);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        for (const m of node.data.matchAll(/[\p{L}\p{Nd}]+(?:['’]+[\p{L}\p{Nd}]+)*/gu)) {
            words.push({ node, offset: m.index, end: m.index + m[0].length, text: m[0].replace(/['’]/g, '').toLowerCase() });
        }
    }
    const count = anchor.matchedWords;
    if (!Number.isInteger(count) || count < 1 || count !== anchor.lastWord - anchor.firstWord + 1) return null;
    const before = anchor.contextBefore ?? 0;
    if (count < 6 && (!Number.isInteger(before) || before < 0 ||
        before + count > 6 || !Number.isInteger(anchor.contextCheck))) return null;
    function checksum(start, length) {
        const text = words.slice(start, start + length).map(w => w.text).join(' ');
        let check = 2166136261;
        for (let j = 0; j < text.length; j++) check = Math.imul(check ^ text.charCodeAt(j), 16777619);
        return check >>> 0;
    }
    // Small shifts can result from comments and markup. Reject repeated candidates.
    let target = null;
    for (let i = Math.max(0, anchor.firstWord - 32); i <= Math.min(words.length - count, anchor.firstWord + 32); i++) {
        if (checksum(i, count) !== anchor.wordCheck) continue;
        if (count < 6 && (i < before || i - before + 6 > words.length ||
            checksum(i - before, 6) !== anchor.contextCheck)) continue;
        // Reviewed spans can start with the XHTML title. Verify the whole
        // checksum but place the jump on the first visible body word.
        let start = i;
        if (adaptation) {
            if (i !== anchor.firstWord) return null;
            while (start < i + count && doc.head?.contains(words[start].node)) start++;
            if (start >= i + count || words.slice(start, i + count).some(w =>
                !doc.body?.contains(w.node) || w.node.parentElement.closest('script,style,[hidden],[aria-hidden="true"]'))) return null;
        }
        if (target || !doc.body?.contains(words[start].node) || words[start].node.parentElement.closest('script,style,[hidden]')) return null;
        target = { ...words[start], last: words[i + count - 1] };
    }
    if (!target) return null;
    const range = doc.createRange();
    range.setStart(target.node, target.offset);
    if (full) range.setEnd(target.last.node, target.last.end);
    else range.collapse(true);
    return range;
}
