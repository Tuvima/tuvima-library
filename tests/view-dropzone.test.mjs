import { test } from 'node:test';
import assert from 'node:assert/strict';
import { attach } from '../src/MediaEngine.Web/wwwroot/js/view-dropzone.js';

test('external drops use the picker, respect an active batch and clean up on navigation', () => {
  globalThis.window = new EventTarget();
  let active = false;
  const overlay = { dataset: {}, classList: { toggle: (_, show) => { active = show; } } };
  const input = Object.assign(new EventTarget(), { isConnected: true });
  let count = 0;
  input.addEventListener('change', () => count++);
  const send = (type, types = ['Files']) => {
    const event = Object.assign(new Event(type, { cancelable:true }), { dataTransfer: { types, files: ['trip.jpg'] } });
    window.dispatchEvent(event);
    return event;
  };
  const handle = attach(overlay, input);
  try {
    assert.equal(send('drop', ['text/plain']).defaultPrevented, false);
    send('dragenter');
    assert.equal(active, true);
    send('blur');
    assert.equal(active, false);
    overlay.dataset.busy = 'true';
    assert.equal(send('dragover').dataTransfer.dropEffect, 'none');
    send('drop');
    assert.equal(count, 0);
    delete overlay.dataset.busy;
    send('dragenter');
    assert.equal(send('drop').defaultPrevented, true);
    assert.deepEqual(input.files, ['trip.jpg']);
    assert.equal(active, false);
    assert.equal(count, 1);
    handle.dispose();
    send('drop');
    assert.equal(count, 1);
  } finally { delete globalThis.window; }
});
