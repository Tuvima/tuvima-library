import test from 'node:test';
import assert from 'node:assert/strict';
import { centerCue, cueBoundary, previewAt } from '../../../src/MediaEngine.Web/wwwroot/js/playback-chrome.js';

// A subtitle with no position of its own is centered across the picture, whatever cue box the browser built.
const cue = (over = {}) => ({ position: 'auto', positionAlign: 'center', size: 62, align: 'start', ...over });

test('a cue with no position of its own is centered across the whole picture', () => {
    const target = cue();
    centerCue(target, { position: 'auto' });
    assert.deepEqual(target, { position: 'auto', positionAlign: 'auto', size: 100, align: 'center' });
});

test('a cue that names its own position keeps it', () => {
    const target = cue({ position: 20 });
    centerCue(target, { position: 20 });
    assert.equal(target.size, 62);
    assert.equal(target.align, 'start');
});

test('preview follows the delivered cue times across gaps, overlaps and backward seeks', () => {
    const labels = { next: 'Next', end: 'End', failed: 'Failed' };
    const line = (startTime, text) => ({ startTime, getCueAsHTML: () => ({ textContent: text }) });
    const cues = [line(2.5, 'First'), line(3, 'Second'), line(3605, 'Later')];
    const track = { cues, activeCues: cues.slice(0, 2) };
    assert.equal(previewAt(track, 3, labels), 'First\nSecond');
    track.activeCues = [];
    assert.equal(previewAt(track, 10, labels), 'Next 01:00:05');
    assert.equal(previewAt(track, 3610, labels), 'End');
    assert.equal(previewAt(track, 0, labels), 'Next 00:00:02');
    assert.equal(previewAt({ cues: [] }, 0, labels), 'Failed');
});

test('a restarted stream previews the full film clock and ends at the exact cue boundary', () => {
    const cue = { startTime: 3605, endTime: 3606, getCueAsHTML: () => ({ textContent: 'Later' }) };
    const track = { cues: [cue], activeCues: [] };
    assert.equal(previewAt(track, 5, {}, 3600), 'Later');
    assert.equal(previewAt(track, 6, { end: 'End' }, 3600), 'End');
});

test('hidden controls leave a safe inset inside the picture, visible controls steer the cues', () => {
    const letterboxed = { top: 150, bottom: 950 };
    assert.equal(cueBoundary(letterboxed, null), 898);
    assert.equal(cueBoundary(letterboxed, 780), 780);
    assert.equal(cueBoundary(letterboxed, 1000), 950);
    assert.equal(cueBoundary({ top: 0, bottom: 400 }, null), 374);
});
