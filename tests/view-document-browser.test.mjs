import { test } from 'node:test';
import assert from 'node:assert/strict';
import { attach, layout, restore } from '../src/MediaEngine.Web/wwwroot/js/document-browser.js';

test('column sizing respects space, keyboard increments and disposal', () => {
    class Observer {
        observe() {}
        disconnect() {}
    }
    globalThis.ResizeObserver = globalThis.MutationObserver = Observer;
    globalThis.CSS = { escape: value => value };
    const cells = { who: {}, date: {} };
    const tracks = {};
    const rows = {
        clientWidth: 540,
        dataset: { widths: 'who:150,date:140,preview:320' },
        style: { setProperty: (key, value) => tracks[key] = value },
        querySelectorAll: selector => [cells[selector.split('"')[1]]],
    };
    const widths = [];
    const root = Object.assign(new EventTarget(), {
        querySelector: () => rows, style: rows.style,
        closest: () => root, dataset: { widthKey: 'who' },
        getAttribute: name => ({ 'aria-valuenow': 150, 'aria-valuemin': 76, 'aria-valuemax': 260 })[name],
        setAttribute() {},
    });
    const handle = attach(root, { invokeMethodAsync: async (...args) => widths.push(args) });
    assert.equal(cells.who.hidden, false);
    assert.equal(cells.date.hidden, true);
    assert.equal(tracks['--doc-preview'], '320px');
    const right = () => root.dispatchEvent(Object.assign(new Event('keydown'), { key: 'ArrowRight' }));
    right();
    handle.dispose();
    right();
    assert.deepEqual(widths, [['SaveWidth', 'who', 158]]);
});

test('restore focus by document identity, falling back to a surviving neighbor', () => {
    globalThis.innerHeight = 900;
    let focused;
    const root = { querySelectorAll: () => ['one', 'two'].map(documentId => ({
        dataset: { documentId },
        getBoundingClientRect: () => ({ top: 200, bottom: 250 }),
        querySelector: () => ({ focus: () => focused = documentId }),
    })) };
    restore(root, 'one', 1);
    assert.equal(focused, 'one');
    restore(root, 'removed', 2);
    assert.equal(focused, 'two');
});

test('local layouts stay separate and invalid storage fails gracefully', () => {
    const values = new Map();
    globalThis.localStorage = {
        setItem: (k, v) => values.set(k, v), getItem: k => values.get(k), removeItem: k => values.delete(k),
    };
    layout('a', { compact: true });
    assert.deepEqual(layout('a'), { compact: true });
    assert.equal(layout('b'), null);
    values.set('b', 'malformed');
    assert.equal(layout('b'), null);
    layout('a', null);
    assert.equal(layout('a'), null);
});
