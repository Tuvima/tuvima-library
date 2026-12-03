// Behaviour checks for clients/tv-web/perf.js (the speed budget numbers, spec tv-speed-and-remote-navigation D2) and for
// clients/tv-web/tools/measure.mjs (which reads a saved report and compares it with the budget). Plain Node, no packages.
'use strict';

const assert = require('assert');
const path = require('path');
const fs = require('fs');
const os = require('os');
const { spawnSync } = require('child_process');

globalThis.window = globalThis;
const client = path.join(__dirname, '..', '..', 'clients', 'tv-web');
require(path.join(client, 'perf.js'));
const perf = window.TV.perf;

const tests = [];
function test(name, fn) { tests.push([name, fn]); }

function recorder(extra) {
  const clock = { t: 0 };
  const writes = {};
  const logs = [];
  const frames = [];
  const r = perf.create(Object.assign({
    now: () => clock.t,
    enabled: true,
    userAgent: 'Mozilla/5.0 (SMART-TV; Linux; Tizen 6.5) AppleWebKit/537.36',
    write: (k, v) => { writes[k] = v; },
    log: (l) => logs.push(l),
    frame: (cb) => frames.push(cb)
  }, extra || {}));
  return { r, clock, writes, logs, frames };
}

test('the budget carries the spec numbers', () => {
  assert.deepStrictEqual(perf.BUDGET, { firstUsableHome: 4000, focusMove: 100, titleOpenWarm: 1000, playbackStart: 5000 });
});

test('the first usable Home is the time from the page start to Home drawn, and only the first one counts', () => {
  const { r, clock } = recorder();
  clock.t = 2300; r.homeUsable();
  clock.t = 9000; r.homeUsable();
  const m = r.report().metrics.firstUsableHome;
  assert.strictEqual(m.count, 1);
  assert.strictEqual(m.p95, 2300);
});

test('a focus move is timed to the second frame after the key', () => {
  const { r, clock, frames } = recorder();
  clock.t = 1000;
  r.focusMove(1000);
  clock.t = 1040;
  frames.shift()();            // the first frame asks for the second
  clock.t = 1062;
  frames.shift()();
  const m = r.report().metrics.focusMove;
  assert.strictEqual(m.count, 1);
  assert.strictEqual(m.max, 62);
});

test('the first open of a title page is cold and later opens of it are warm', () => {
  const { r, clock } = recorder();
  clock.t = 0; r.titleOpen('a'); clock.t = 1800; r.titleReady('a');
  clock.t = 2000; r.titleOpen('a'); clock.t = 2400; r.titleReady('a');
  clock.t = 3000; r.titleOpen('b'); clock.t = 3900; r.titleReady('b');
  const m = r.report().metrics;
  assert.strictEqual(m.titleOpenCold.count, 2);
  assert.strictEqual(m.titleOpenWarm.count, 1);
  assert.strictEqual(m.titleOpenWarm.p95, 400);
});

test('playback start runs from Play to the first frame playing, once per start', () => {
  const { r, clock } = recorder();
  clock.t = 100; r.playbackBegin(); clock.t = 3100; r.playbackStarted(); r.playbackStarted();
  const m = r.report().metrics.playbackStart;
  assert.strictEqual(m.count, 1);
  assert.strictEqual(m.p95, 3000);
});

test('nothing is recorded while the harness is off', () => {
  const { r, clock, writes, logs } = recorder({ enabled: false });
  clock.t = 500; r.homeUsable(); r.titleOpen('a'); r.titleReady('a'); r.playbackBegin(); r.playbackStarted();
  assert.strictEqual(r.report().metrics.firstUsableHome.count, 0);
  assert.deepStrictEqual(Object.keys(writes), []);
  assert.deepStrictEqual(logs, []);
});

test('a number is logged and the report is kept for the measure tool', () => {
  const { r, clock, writes, logs } = recorder();
  clock.t = 1500; r.homeUsable();
  assert.ok(logs.some((l) => l.indexOf('[tv-perf] firstUsableHome 1500') === 0));
  const saved = JSON.parse(writes[perf.REPORT_KEY]);
  assert.strictEqual(saved.platform, 'tizen');
  assert.strictEqual(saved.metrics.firstUsableHome.p95, 1500);
});

test('summaries give the median, the 95th percentile and the worst', () => {
  const s = perf.summarize([10, 20, 30, 40, 50, 60, 70, 80, 90, 100]);
  assert.deepStrictEqual(s, { count: 10, p50: 50, p95: 100, max: 100 });
  assert.deepStrictEqual(perf.summarize([]), { count: 0, p50: 0, p95: 0, max: 0 });
});

function reportWith(values) {
  const metrics = {};
  Object.keys(values).forEach((k) => { metrics[k] = { count: 3, p50: values[k], p95: values[k], max: values[k] }; });
  return { platform: 'tizen', metrics };
}

test('a report inside every budget number passes', () => {
  const e = perf.evaluate(reportWith({ firstUsableHome: 3900, focusMove: 90, titleOpenWarm: 800, playbackStart: 4000 }));
  assert.strictEqual(e.overall, 'pass');
  assert.ok(e.rows.every((row) => row.status === 'pass'));
});

test('one number over its budget fails the report', () => {
  const e = perf.evaluate(reportWith({ firstUsableHome: 3900, focusMove: 140, titleOpenWarm: 800, playbackStart: 4000 }));
  assert.strictEqual(e.overall, 'fail');
  assert.strictEqual(e.rows.find((row) => row.metric === 'focusMove').status, 'fail');
});

test('a number never measured makes the report incomplete, not passing', () => {
  const e = perf.evaluate(reportWith({ firstUsableHome: 3900, focusMove: 90 }));
  assert.strictEqual(e.overall, 'incomplete');
  assert.strictEqual(e.rows.find((row) => row.metric === 'playbackStart').status, 'missing');
});

test('the platform is read from the user agent', () => {
  assert.strictEqual(perf.platformOf('Mozilla/5.0 (Web0S; Linux/SmartTV)'), 'webos');
  assert.strictEqual(perf.platformOf('Mozilla/5.0 (SMART-TV; Tizen 7.0)'), 'tizen');
  assert.strictEqual(perf.platformOf('Mozilla/5.0 (X11; Linux) Chrome/120'), 'browser');
});

test('the measure tool prints a table per platform and exits non-zero when the budget is missed', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'tv-measure-'));
  try {
    const good = path.join(dir, 'tizen.json');
    const bad = path.join(dir, 'webos.json');
    fs.writeFileSync(good, JSON.stringify(Object.assign(reportWith({ firstUsableHome: 3000, focusMove: 60, titleOpenWarm: 500, playbackStart: 3000 }), { platform: 'tizen' })));
    fs.writeFileSync(bad, JSON.stringify(Object.assign(reportWith({ firstUsableHome: 6000, focusMove: 60, titleOpenWarm: 500, playbackStart: 3000 }), { platform: 'webos' })));
    const tool = path.join(client, 'tools', 'measure.mjs');
    const ok = spawnSync(process.execPath, [tool, good], { encoding: 'utf8' });
    assert.strictEqual(ok.status, 0, ok.stderr);
    assert.ok(ok.stdout.indexOf('tizen') >= 0 && ok.stdout.indexOf('pass') >= 0, ok.stdout);
    const both = spawnSync(process.execPath, [tool, good, bad], { encoding: 'utf8' });
    assert.strictEqual(both.status, 1, both.stdout);
    assert.ok(both.stdout.indexOf('webos') >= 0 && both.stdout.indexOf('FAIL') >= 0, both.stdout);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});

let failed = 0;
for (const [name, fn] of tests) {
  try { fn(); } catch (e) { failed++; console.error('FAIL ' + name + '\n  ' + (e && e.message)); }
}
if (failed) { process.exit(1); }
console.log('tv-web speed measurement checks passed (' + tests.length + ')');
