import { test } from 'node:test';
import assert from 'node:assert/strict';
import { initialize, dispose } from '../../../src/MediaEngine.Web/wwwroot/js/media-viewer.js';

function viewer(t, photo = true) {
  const calls = [], stageEvents = {}, rootEvents = {}, attrs = new Set(photo ? ['data-photo'] : []);
  const image = { style: {} };
  const stage = {
    querySelector: () => image,
    setPointerCapture() {},
    addEventListener: (name, callback) => { stageEvents[name] = callback; }
  };
  const root = {
    focus() {},
    querySelector: selector => selector.includes('navigate') ? { click: () => calls.push(selector) } : null,
    addEventListener: (name, callback) => { rootEvents[name] = callback; },
    hasAttribute: name => attrs.has(name),
    setAttribute: name => attrs.add(name),
    removeAttribute: name => attrs.delete(name),
    toggleAttribute: name => attrs.delete(name) || attrs.add(name)
  };
  globalThis.document = {};
  globalThis.ResizeObserver = globalThis.MutationObserver = class { observe() {} disconnect() {} };
  initialize(root, stage, { invokeMethodAsync: (_, gesture, scale) => calls.push([gesture, scale]) });
  t.after(() => {
    dispose(stage);
    delete globalThis.document;
    delete globalThis.ResizeObserver;
    delete globalThis.MutationObserver;
  });
  function pointer(name, x, y, id = 1) {
    stageEvents[name]({ pointerId: id, pointerType: 'touch', clientX: x, clientY: y, timeStamp: name === 'pointerdown' ? 0 : 100 });
  }
  function swipe(x, y) {
    pointer('pointerdown', 100, 100);
    pointer('pointerup', 100 + x, 100 + y);
  }
  return { calls, swipe, pointer, rootEvents, attrs, image, stage };
}

test('photo gestures separate navigation from opening and dismissing info', t => {
  const { calls, swipe } = viewer(t);
  swipe(-80, 3);
  swipe(1, -80);
  swipe(1, 85);
  swipe(80, 80);
  assert.deepEqual(calls, ['.media-viewer__navigate--next', ['info', 1], ['dismiss', 1]]);
});

test('double tap zooms, dragging a zoomed image does not change photos and double tap fits again', t => {
  const { calls, swipe, image } = viewer(t);
  swipe(0, 0); swipe(0, 0);
  assert.match(image.style.transform, /scale\(2\)/);
  swipe(-110, 0);
  swipe(0, 0); swipe(0, 0);
  assert.deepEqual(calls, [['zoom', 2], ['zoom', 1]]);
});

test('pinch suppresses navigation and reports its final zoom', t => {
  const { calls, pointer } = viewer(t);
  pointer('pointerdown', 100, 100);
  pointer('pointerdown', 150, 100, 2);
  pointer('pointermove', 200, 100, 2);
  pointer('pointerup', 200, 100, 2);
  pointer('pointerup', 10, 100);
  assert.deepEqual(calls, [['zoom', 2]]);
});

test('sheet handle expands, collapses and then dismisses on a second downward swipe', t => {
  const { rootEvents, calls, attrs } = viewer(t);
  const target = { closest: selector => selector.includes('header') ? { setPointerCapture() {} } : null };
  const drag = dy => {
    rootEvents.pointerdown({ target, clientY: 200 });
    rootEvents.pointerup({ clientY: 200 + dy });
  };
  drag(-80);
  assert.ok(attrs.has('data-expanded'));
  drag(80);
  assert.ok(!attrs.has('data-expanded'));
  assert.deepEqual(calls, []);
  drag(80);
  assert.deepEqual(calls, [['dismiss', 1]]);
});

test('a cancelled touch and non-photo surfaces do not trigger photo gestures', t => {
  const { pointer, calls, swipe } = viewer(t, false);
  pointer('pointerdown', 0, 0);
  pointer('pointercancel', 0, 0);
  swipe(0, -80);
  assert.deepEqual(calls, []);
});
