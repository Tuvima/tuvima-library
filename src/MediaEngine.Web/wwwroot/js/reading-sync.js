// The Engine counts words in the entire XHTML resource, including its title.
// Bind the result to a visible text node only after checking the exact matched words.
export function locatePassage(doc, anchor, full = false) {
    const words = [];
    const walker = doc.createTreeWalker(doc.documentElement, 4 /* SHOW_TEXT */);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        for (const m of node.data.matchAll(/[\p{L}\p{Nd}]+(?:['’]+[\p{L}\p{Nd}]+)*/gu)) {
            words.push({ node, offset: m.index, end: m.index + m[0].length, text: m[0].replace(/['’]/g, '').toLowerCase() });
        }
    }
    const count = anchor.matchedWords;
    if (count < 6 || count !== anchor.lastWord - anchor.firstWord + 1) return null;
    // Small shifts can result from comments and markup. Reject repeated candidates.
    let target = null;
    for (let i = Math.max(0, anchor.firstWord - 32); i <= Math.min(words.length - count, anchor.firstWord + 32); i++) {
        const text = words.slice(i, i + count).map(w => w.text).join(' ');
        let check = 2166136261;
        for (let j = 0; j < text.length; j++) check = Math.imul(check ^ text.charCodeAt(j), 16777619);
        if ((check >>> 0) !== anchor.wordCheck) continue;
        if (target || !doc.body?.contains(words[i].node) || words[i].node.parentElement.closest('script,style,[hidden]')) return null;
        target = { ...words[i], last: words[i + count - 1] };
    }
    if (!target) return null;
    const range = doc.createRange();
    range.setStart(target.node, target.offset);
    if (full) range.setEnd(target.last.node, target.last.end);
    else range.collapse(true);
    return range;
}
