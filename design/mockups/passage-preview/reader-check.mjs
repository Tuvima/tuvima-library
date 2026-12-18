// Offline only. Run from the checkout root to use the existing book reader check server.
import assert from 'node:assert/strict';
import path from 'node:path';
import { mkdtempSync } from 'node:fs';
import { buildLinkEpub } from '../../../scripts/visual-qa/book-reader/epub-fixtures.mjs';
import { startServer } from '../../../scripts/visual-qa/book-reader/serve.mjs';
import {
    GUIDS, bookUrl, ensureDir, fixturesDir, frameWith, loadPlaywright, openBook, openCheckPage, waitFor,
} from '../../../scripts/visual-qa/book-reader/harness.mjs';
import passage from './passage.js';

const {pair, saved, preview} = passage;
const cue = preview(pair, 'audiobook', saved.audiobook);
assert.deepEqual(cue.target, {volume: 2, chapter: 1, paragraph: 1});
const dir = mkdtempSync(path.join(ensureDir(fixturesDir()), 'passage-'));
const file = path.join(dir, 'passage-check.epub');
const padding = '<p>Generated layout filler for a reflowable chapter.</p>'.repeat(40);
buildLinkEpub(file, [1, 2].map(volume => ({
    name: 'volume-' + volume,
    type: 'application/xhtml+xml',
    body: '<h1>Chapter I</h1>' + padding + passage.anchors.filter(row => row.volume === volume)
        .map(row => '<p id="v' + volume + 'p' + row.paragraph + '">' + row.words + '</p>').join('') + padding,
})), 'Frankenstein excerpts');
const server = await startServer({books: {[GUIDS.regression]: file}});
const url = bookUrl(GUIDS.regression);
const browser = await loadPlaywright().chromium.launch({executablePath: process.env.CHROMIUM_PATH});

async function select(page, selector) {
    const frame = await frameWith(page, selector);
    await frame.evaluate(selector => {
        const text = document.querySelector(selector).firstChild;
        const range = document.createRange();
        range.selectNodeContents(text);
        const selection = getSelection();
        selection.removeAllRanges();
        selection.addRange(range);
    }, selector);
    return waitFor(() => page.evaluate(() => window.br.getSelection()), {label: 'selected excerpt'});
}

try {
    const desktop = await browser.newContext({viewport: {width: 1280, height: 800}});
    const {page} = await openCheckPage(desktop, server.origin);
    assert.equal((await openBook(page, url)).ok, true);
    await page.evaluate(() => window.br.goTo(1));
    const selected = await select(page, '#v2p1');
    assert.equal(selected.text, cue.words);
    assert.deepEqual(preview(pair, 'ebook', cue.target).target, {section: 13, ms: 1000});
    assert.match(selected.cfi, /^epubcfi\(.+,.*,.+\)$/);
    await desktop.close();

    // New session, different viewport, font size and line height. Check the actual passage is visible.
    const phone = await browser.newContext({viewport: {width: 390, height: 844}, isMobile: true, hasTouch: true});
    const {page: reopened} = await openCheckPage(phone, server.origin);
    const result = await openBook(reopened, url, {lastLocation: selected.cfi, fontSize: 24, lineHeight: 1.8});
    assert.ok(result.ok && result.restored);
    const frame = await frameWith(reopened, '#v2p1');
    await waitFor(async () => {
        const box = await frame.locator('#v2p1').boundingBox();
        return box && box.x >= 0 && box.x < 390 && box.y >= 0 && box.y < 844;
    }, {label: 'restored paragraph on phone'});
    const restored = await select(reopened, '#v2p1');
    assert.equal(restored.text, selected.text);
    assert.equal(restored.cfi, selected.cfi);
    await phone.close();

    // A denied book must not return a successful restoration even with a known locator.
    server.setMode(403);
    const denied = await browser.newContext();
    const {page: blocked} = await openCheckPage(denied, server.origin);
    assert.equal((await openBook(blocked, url, {lastLocation: selected.cfi})).ok, false);
    assert.equal(await blocked.evaluate(() => window.br.getLocation()), null);
    console.log('Reader excerpt restored after reflow and rejected on denied access', selected.cfi);
} finally {
    await browser.close();
    await server.close();
}
