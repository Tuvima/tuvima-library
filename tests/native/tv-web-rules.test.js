// Behaviour checks for clients/tv-web/tv-rules.js: the remote rules of the TV speed and remote navigation spec (D4 to D6).
// Back, wrapping of long rows, PIN entry from number keys and a keyboard, row density, and the Reduce animation default.
// Plain Node, no packages.
'use strict';

const assert = require('assert');
const path = require('path');

globalThis.window = globalThis;
require(path.join(__dirname, '..', '..', 'clients', 'tv-web', 'tv-rules.js'));
const rules = window.TV.rules;

const tests = [];
function test(name, fn) { tests.push([name, fn]); }

/* ---- Back ---- */

test('Back with a screen before this one goes to that screen', () => {
  assert.strictEqual(rules.backAction({ screen: 'details', isMain: false, historyDepth: 2 }), 'go-back');
  assert.strictEqual(rules.backAction({ screen: 'home', isMain: true, historyDepth: 1, focusInTopBar: true }), 'go-back');
});

test('Back on a tab other than Home goes up to Home and never leaves the app', () => {
  ['lane', 'collections', 'search', 'profiles', 'settings'].forEach((screen) => {
    assert.strictEqual(rules.backAction({ screen, isMain: true, historyDepth: 0, focusInTopBar: true }), 'go-home', screen);
  });
});

test('Back on a page with nothing before it goes to Home', () => {
  assert.strictEqual(rules.backAction({ screen: 'details', isMain: false, historyDepth: 0 }), 'go-home');
  assert.strictEqual(rules.backAction({ screen: 'universe', isMain: false, historyDepth: 0 }), 'go-home');
});

test('Back on Home with the focus in the rows goes to the top bar first', () => {
  assert.strictEqual(rules.backAction({ screen: 'home', isMain: true, historyDepth: 0, focusInTopBar: false }), 'focus-top-bar');
});

test('Back on Home with the focus in the top bar asks before leaving the app', () => {
  assert.strictEqual(rules.backAction({ screen: 'home', isMain: true, historyDepth: 0, focusInTopBar: true }), 'confirm-exit');
});

test('Back on the start, connect and pair screens never closes the app', () => {
  ['start', 'connect', 'pair'].forEach((screen) => {
    assert.strictEqual(rules.backAction({ screen, isMain: false, historyDepth: 0 }), 'ignore', screen);
  });
});

test('only Home ever answers confirm-exit', () => {
  const screens = ['start', 'connect', 'pair', 'home', 'lane', 'collections', 'search', 'profiles', 'settings', 'details', 'shelf', 'group', 'universe'];
  screens.forEach((screen) => {
    [true, false].forEach((focusInTopBar) => {
      const answer = rules.backAction({ screen, isMain: true, historyDepth: 0, focusInTopBar });
      assert.strictEqual(answer === 'confirm-exit', screen === 'home' && focusInTopBar, screen);
    });
  });
});

/* ---- long rows ---- */

test('a long row wraps from the first tile to the last and from the last to the first', () => {
  assert.strictEqual(rules.wrapTarget(0, 24, 'left'), 23);
  assert.strictEqual(rules.wrapTarget(23, 24, 'right'), 0);
});

test('a long row only wraps at its two ends', () => {
  assert.strictEqual(rules.wrapTarget(5, 24, 'left'), -1);
  assert.strictEqual(rules.wrapTarget(5, 24, 'right'), -1);
  assert.strictEqual(rules.wrapTarget(0, 24, 'right'), -1);
  assert.strictEqual(rules.wrapTarget(23, 24, 'left'), -1);
});

test('a short row does not wrap', () => {
  assert.strictEqual(rules.wrapTarget(0, rules.WRAP_MIN_TILES - 1, 'left'), -1);
  assert.strictEqual(rules.wrapTarget(rules.WRAP_MIN_TILES - 1, rules.WRAP_MIN_TILES, 'right'), 0);
});

/* ---- PIN entry ---- */

test('number keys of the top row, the number pad and a remote are digits', () => {
  assert.strictEqual(rules.digitOf({ key: '7' }), '7');
  assert.strictEqual(rules.digitOf({ keyCode: 53 }), '5');
  assert.strictEqual(rules.digitOf({ keyCode: 96 }), '0');
  assert.strictEqual(rules.digitOf({ keyCode: 105 }), '9');
  assert.strictEqual(rules.digitOf({ key: 'a', keyCode: 65 }), null);
  assert.strictEqual(rules.digitOf({ key: 'Enter', keyCode: 13 }), null);
});

test('typing digits builds the PIN and stops at the length limit', () => {
  let state = { pin: '', typed: false };
  '123456789'.split('').forEach((d) => {
    const r = rules.pinKey(state, { key: d }, null, 8);
    assert.strictEqual(r.used, true);
    state = { pin: r.pin, typed: r.typed };
  });
  assert.strictEqual(state.pin, '12345678');
  assert.strictEqual(state.typed, true);
});

test('Backspace and Delete remove the last digit instead of going Back', () => {
  assert.strictEqual(rules.pinKey({ pin: '123' }, { key: 'Backspace', keyCode: 8 }, 'back', 8).pin, '12');
  assert.strictEqual(rules.pinKey({ pin: '1' }, { key: 'Delete', keyCode: 46 }, null, 8).pin, '');
  const empty = rules.pinKey({ pin: '' }, { key: 'Backspace', keyCode: 8 }, 'back', 8);
  assert.strictEqual(empty.used, true, 'Backspace on an empty PIN is still used, so it does not close the pad');
  assert.strictEqual(empty.pin, '');
});

test('Enter submits once a PIN was typed, and presses the focused button otherwise', () => {
  const typed = rules.pinKey({ pin: '1234', typed: true }, { key: 'Enter', keyCode: 13 }, 'enter', 8);
  assert.strictEqual(typed.submit, true);
  assert.strictEqual(typed.used, true);
  const pad = rules.pinKey({ pin: '12', typed: false }, { key: 'Enter', keyCode: 13 }, 'enter', 8);
  assert.strictEqual(pad.used, false, 'with the pad in use Enter is left to the focused button');
  const nothing = rules.pinKey({ pin: '', typed: true }, { key: 'Enter', keyCode: 13 }, 'enter', 8);
  assert.strictEqual(nothing.used, false, 'Enter with no digits does not submit');
});

test('arrows and other keys are not used by the PIN entry', () => {
  assert.strictEqual(rules.pinKey({ pin: '12', typed: true }, { key: 'ArrowRight', keyCode: 39 }, 'right', 8).used, false);
  assert.strictEqual(rules.pinKey({ pin: '12', typed: true }, { key: 'Escape', keyCode: 27 }, 'back', 8).used, false);
});

/* ---- density ---- */

test('row density cycles Normal, Compact, Large and back, and an unknown value reads as Normal', () => {
  assert.strictEqual(rules.nextDensity('normal').value, 'compact');
  assert.strictEqual(rules.nextDensity('compact').value, 'large');
  assert.strictEqual(rules.nextDensity('large').value, 'normal');
  assert.strictEqual(rules.nextDensity('weird').value, 'compact');
  assert.strictEqual(rules.densityOf(null).label, 'Normal');
  assert.strictEqual(rules.densityOf('large').label, 'Large');
});

/* ---- Reduce animation ---- */

function frames(gap, count) { return Array.from({ length: count }, (_, i) => i * gap); }

test('a device drawing at 60 frames a second is not slow', () => {
  assert.strictEqual(rules.isSlowDevice(frames(16.7, 30)), false);
});

test('a device drawing at about 20 frames a second is slow', () => {
  assert.strictEqual(rules.isSlowDevice(frames(50, 30)), true);
});

test('one slow stretch in a smooth run does not make the device slow', () => {
  const times = frames(16.7, 30);
  for (let i = 12; i < times.length; i++) { times[i] += 400; }
  assert.strictEqual(rules.isSlowDevice(times), false);
});

test('too few frames to judge counts as not slow', () => {
  assert.strictEqual(rules.isSlowDevice(frames(100, 5)), false);
  assert.strictEqual(rules.isSlowDevice([]), false);
});

test('the speed probe samples the frames it asks for and reports once', () => {
  let t = 0;
  let asked = 0;
  const requestFrame = (cb) => { asked++; t += 60; cb(t); };
  const results = [];
  rules.probeSpeed(requestFrame, (slow) => results.push(slow), 30);
  assert.deepStrictEqual(results, [true]);
  assert.strictEqual(asked, 30);
});

test('a person who chose Reduce animation keeps the choice whatever the probe said', () => {
  assert.strictEqual(rules.reduceAnimationOn('on', 'fast'), true);
  assert.strictEqual(rules.reduceAnimationOn('off', 'slow'), false);
});

test('with no choice made Reduce animation is on only after a slow probe', () => {
  assert.strictEqual(rules.reduceAnimationOn(null, 'slow'), true);
  assert.strictEqual(rules.reduceAnimationOn(null, 'fast'), false);
  assert.strictEqual(rules.reduceAnimationOn(null, null), false);
});

/* ---- Home row paging (spec tv-speed-and-remote-navigation D7) ---- */

test('Home rows ask for 12 cards first and read the next page when the focus is near the last loaded card', () => {
  assert.strictEqual(rules.HOME_ROW_LIMIT, 12);
  assert.strictEqual(rules.shouldLoadMore(0, 12, true, false), false, 'the first card is far from the end');
  assert.strictEqual(rules.shouldLoadMore(6, 12, true, false), false, 'five cards still to the right is not yet near');
  assert.strictEqual(rules.shouldLoadMore(7, 12, true, false), true, 'four cards to the right is near');
  assert.strictEqual(rules.shouldLoadMore(11, 12, true, false), true, 'on the last card it reads at once');
});

test('a row that is complete or already reading a page never asks for another', () => {
  assert.strictEqual(rules.shouldLoadMore(11, 12, false, false), false, 'the Engine said there is no more');
  assert.strictEqual(rules.shouldLoadMore(11, 12, true, true), false, 'a page is already coming');
  assert.strictEqual(rules.shouldLoadMore(-1, 12, true, false), false, 'the focus is not on a card of this row');
  assert.strictEqual(rules.shouldLoadMore(0, 0, true, false), false, 'an empty row has nothing to page');
});

let failed = 0;
for (const [name, fn] of tests) {
  try { fn(); } catch (e) { failed++; console.error('FAIL ' + name + '\n  ' + (e && e.message)); }
}
if (failed) { process.exit(1); }
console.log('tv-web remote rules checks passed (' + tests.length + ')');
