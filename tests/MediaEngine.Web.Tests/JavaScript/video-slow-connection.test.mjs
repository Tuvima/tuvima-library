// Run with: node --test tests/MediaEngine.Web.Tests/JavaScript
// Covers the pure slow-connection rules of the video player (issue 1489): when stalls count, when they say the connection is too slow, and the speed estimates.
import test from 'node:test';
import assert from 'node:assert/strict';
import { pathToFileURL } from 'node:url';
import path from 'node:path';

const js = name => pathToFileURL(path.resolve(import.meta.dirname, '../../../src/MediaEngine.Web/wwwroot/js', name)).href;
const { createStallTracker, seedDownlink, transferMbps, bufferGrowthPerSecond } = await import(js('video-presentation.js'));

const started = () => { const tracker = createStallTracker(); tracker.reset(0); return tracker; };

test('a stall in the first five seconds after a start is not counted', () => {
    const tracker = started();
    assert.equal(tracker.waiting(1000, true, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(4000, true, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(4900, true, {}), null);
});

test('nothing is counted before a start has been marked', () => {
    const tracker = createStallTracker();
    assert.equal(tracker.waiting(60000, true, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(61000, true, {}), null);
});

test('two stalls within a minute say the connection is too slow and hand back the first stall', () => {
    const tracker = started();
    assert.equal(tracker.waiting(10000, true, { buffered: 20 }), null);
    tracker.resumed();
    const found = tracker.waiting(40000, true, { buffered: 25 });
    assert.deepEqual(found, { reason: 'repeated', since: 10000, mark: { buffered: 20 } });
});

test('two stalls more than a minute apart do not say anything', () => {
    const tracker = started();
    tracker.waiting(10000, true, {});
    tracker.resumed();
    assert.equal(tracker.waiting(71000, true, {}), null);
});

test('a stall while the film is not meant to be playing is not counted', () => {
    const tracker = started();
    assert.equal(tracker.waiting(10000, false, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(20000, true, {}), null);
});

test('a stall just after a seek is not counted', () => {
    const tracker = started();
    tracker.waiting(10000, true, {});
    tracker.resumed();
    tracker.seeking(20000);
    assert.equal(tracker.waiting(21000, true, {}), null);
    tracker.resumed();
    // Three seconds after the seek the buffering is the connection's again; this is the second counted stall.
    assert.equal(tracker.waiting(23500, true, {})?.reason, 'repeated');
});

test('one stall lasting eight seconds says the connection is too slow', () => {
    const tracker = started();
    tracker.waiting(10000, true, { buffered: 7 });
    assert.equal(tracker.tick(17000, true), null);
    assert.deepEqual(tracker.tick(18000, true), { reason: 'long', since: 10000, mark: { buffered: 7 } });
});

test('a stall that ends before eight seconds is not a long stall', () => {
    const tracker = started();
    tracker.waiting(10000, true, {});
    tracker.resumed();
    assert.equal(tracker.tick(30000, true), null);
});

test('a stall that runs on while the person has paused is not a long stall', () => {
    const tracker = started();
    tracker.waiting(10000, true, {});
    assert.equal(tracker.tick(30000, false), null);
    assert.equal(tracker.tick(31000, true), null);
});

test('after it says the connection is too slow it stays quiet for ninety seconds', () => {
    const tracker = started();
    tracker.waiting(10000, true, {});
    assert.ok(tracker.tick(18000, true));
    tracker.resumed();
    assert.equal(tracker.waiting(20000, true, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(50000, true, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(120000, true, {}), null);
    tracker.resumed();
    assert.equal(tracker.waiting(121000, true, {})?.reason, 'repeated');
});

test('a new start forgets the stalls of the one before', () => {
    const tracker = started();
    tracker.waiting(10000, true, {});
    tracker.resumed();
    tracker.reset(30000);
    assert.equal(tracker.waiting(40000, true, {}), null);
});

test('the browser speed is used only below nine megabits, because Chrome stops near ten', () => {
    assert.equal(seedDownlink(1.4), 1.4);
    assert.equal(seedDownlink(8.9), 8.9);
    assert.equal(seedDownlink(9), null);
    assert.equal(seedDownlink(10), null);
    assert.equal(seedDownlink(0), null);
    assert.equal(seedDownlink(undefined), null);
    assert.equal(seedDownlink(Number.NaN), null);
});

test('the buffer growth is how many seconds of film arrived for each second of the stall window', () => {
    assert.equal(bufferGrowthPerSecond(20, 25, 10), 0.5);
    assert.equal(bufferGrowthPerSecond(20, 20, 10), 0);
    assert.equal(bufferGrowthPerSecond(25, 20, 10), null);
    assert.equal(bufferGrowthPerSecond(20, 25, 0), null);
});

test('the transfer speed counts only the stream requests that finished inside the window', () => {
    const entries = [
        { name: 'http://x/engine-stream/a', responseEnd: 1000, transferSize: 9_000_000 },
        { name: 'http://x/engine-stream/a', responseEnd: 15000, transferSize: 2_500_000 },
        { name: 'http://x/engine-stream/a', responseEnd: 18000, transferSize: 2_500_000 },
        { name: 'http://x/other.js', responseEnd: 16000, transferSize: 7_000_000 },
    ];
    const speed = transferMbps(entries, name => name.endsWith('/engine-stream/a'), 10000, 20000);
    // 5 MB in 10 seconds is 4 megabits per second.
    assert.equal(speed, 4);
});

test('the transfer speed is unknown when nothing was transferred or the window is empty', () => {
    assert.equal(transferMbps([], () => true, 0, 1000), null);
    assert.equal(transferMbps([{ name: 'a', responseEnd: 5, transferSize: 0 }], () => true, 0, 1000), null);
    assert.equal(transferMbps([{ name: 'a', responseEnd: 5, transferSize: 100 }], () => true, 1000, 1000), null);
});
