// Behaviour checks for clients/tv-web/nav.js against a tiny fake page: the Play key on a focused tile, a key filter that reads
// number keys (the PIN pad), the move counter a loading screen uses so focus never jumps, restoring focus with a preferred
// element, and a row that wraps at its ends (spec tv-speed-and-remote-navigation D5). Plain Node, no packages.
'use strict';

const assert = require('assert');
const path = require('path');

globalThis.window = globalThis;
globalThis.localStorage = { getItem: () => null, setItem() {}, removeItem() {} };

let keydown = null;
const elements = [];
const doc = {
  activeElement: null,
  addEventListener(type, fn) { if (type === 'keydown') { keydown = fn; } },
  createElement() { return {}; },
  querySelectorAll() { return elements.slice(); },
  querySelector(selector) { return selector === '.focusable.focused' ? elements.find((e) => e.classList.has('focused')) || null : null; },
  contains() { return true; },
  body: {}
};
globalThis.document = doc;
globalThis.getComputedStyle = () => ({ visibility: 'visible' });

const client = path.join(__dirname, '..', '..', 'clients', 'tv-web');
require(path.join(client, 'api.js'));
require(path.join(client, 'tv-rules.js'));
require(path.join(client, 'nav.js'));
const { nav } = window.TV;

// A focusable tile at a column of a row, 100 px wide.
function tile(column, key, row) {
  const classes = new Set(['focusable']);
  const rect = { left: column * 120, right: column * 120 + 100, top: (row || 0) * 200, bottom: (row || 0) * 200 + 150, width: 100, height: 150 };
  const t = {
    tagName: 'BUTTON',
    classList: { add: (c) => classes.add(c), remove: (c) => classes.delete(c), contains: (c) => classes.has(c), has: (c) => classes.has(c) },
    getBoundingClientRect: () => rect,
    hasAttribute: () => false,
    getAttribute: (k) => (k === 'data-key' ? key : null),
    focus() { doc.activeElement = t; },
    scrollIntoView() {},
    clicks: 0,
    click() { t.clicks++; }
  };
  elements.push(t);
  return t;
}

function press(name, keyCode) {
  let prevented = false;
  keydown({ key: name, keyCode, preventDefault() { prevented = true; } });
  return prevented;
}

const tests = [];
function test(name, fn) { tests.push([name, fn]); }

function reset() { elements.length = 0; doc.activeElement = null; nav.setKeyFilter(null); nav.setKeyHandler(null); nav.clearBack(); }

test('the Play key on a focused tile plays it, and does nothing on a tile with nothing to play', () => {
  reset();
  const a = tile(0, 'a');
  const b = tile(1, 'b');
  let played = 0;
  a.tvPlay = () => { played++; };
  nav.focus(a);
  assert.strictEqual(press('MediaPlay', 415), true);
  assert.strictEqual(played, 1);
  assert.strictEqual(press('MediaPlayPause', 10252), true);
  assert.strictEqual(played, 2);
  nav.focus(b);
  assert.strictEqual(press('MediaPlay', 415), false);
  assert.strictEqual(played, 2);
});

test('Enter on a focused tile still opens it rather than playing it', () => {
  reset();
  const a = tile(0, 'a');
  a.tvPlay = () => { throw new Error('Enter must not call the Play key path'); };
  nav.focus(a);
  press('Enter', 13);
  assert.strictEqual(a.clicks, 1);
});

test('a key filter sees number keys that have no remote action, and a used key is not passed on', () => {
  reset();
  const a = tile(0, 'a');
  nav.focus(a);
  const seen = [];
  nav.setKeyFilter((event, action) => { seen.push([event.key, action]); return event.key === '5'; });
  assert.strictEqual(press('5', 53), true);
  press('Enter', 13);
  assert.strictEqual(a.clicks, 1, 'a key the filter did not use goes on to its normal action');
  assert.deepStrictEqual(seen[0], ['5', null]);
  assert.deepStrictEqual(seen[1], ['Enter', 'enter']);
  nav.setKeyFilter(null);
  assert.strictEqual(press('5', 53), false);
});

test('Backspace reaches a key filter before it becomes Back', () => {
  reset();
  tile(0, 'a');
  let backs = 0;
  nav.pushBack(() => { backs++; return true; });
  nav.setKeyFilter((event) => event.key === 'Backspace');
  press('Backspace', 8);
  assert.strictEqual(backs, 0);
  nav.setKeyFilter(null);
  press('Backspace', 8);
  assert.strictEqual(backs, 1);
});

test('only a direction key that moves the focus counts as a move', () => {
  reset();
  const a = tile(0, 'a');
  const b = tile(1, 'b');
  nav.focus(a);
  const before = nav.moves();
  press('ArrowLeft', 37);                       // nothing to the left
  assert.strictEqual(nav.moves(), before);
  press('ArrowRight', 39);
  assert.strictEqual(nav.moves(), before + 1);
  assert.strictEqual(doc.activeElement, b);
  nav.focus(a);                                 // focusing by code (a screen loading) is not a move by the person
  assert.strictEqual(nav.moves(), before + 1);
});

test('restore uses the remembered key, then the preferred element, then the first one', () => {
  reset();
  const a = tile(0, 'a');
  const b = tile(1, 'b');
  const c = tile(2, 'c');
  const root = { querySelectorAll: () => elements.slice(), contains: (e) => elements.indexOf(e) >= 0 };
  nav.restore(root, 'b', c);
  assert.strictEqual(doc.activeElement, b);
  nav.restore(root, 'gone', c);
  assert.strictEqual(doc.activeElement, c);
  nav.restore(root, null, null);
  assert.strictEqual(doc.activeElement, a);
  nav.restore(root, null, { not: 'in the page' });
  assert.strictEqual(doc.activeElement, a);
});

test('a tile at the end of a row can take Left and Right itself and wrap the focus', () => {
  reset();
  const row = [];
  for (let i = 0; i < 12; i++) { row.push(tile(i, 'ep' + i)); }
  row.forEach((t, index) => {
    t.tvKey = (direction) => {
      const target = window.TV.rules.wrapTarget(index, row.length, direction);
      if (target < 0) { return false; }
      nav.focus(row[target]);
      return true;
    };
  });
  nav.focus(row[0]);
  press('ArrowLeft', 37);
  assert.strictEqual(doc.activeElement, row[11]);
  press('ArrowRight', 39);
  assert.strictEqual(doc.activeElement, row[0]);
  press('ArrowRight', 39);
  assert.strictEqual(doc.activeElement, row[1], 'inside the row the move is the ordinary one');
  nav.focus(row[0]);
  press('Enter', 13);
  assert.strictEqual(row[0].clicks, 1, 'Enter is not taken by the wrap');
});

let failed = 0;
for (const [name, fn] of tests) {
  try { fn(); } catch (e) { failed++; console.error('FAIL ' + name + '\n  ' + (e && e.message)); }
}
if (failed) { process.exit(1); }
console.log('tv-web remote navigation checks passed (' + tests.length + ')');
