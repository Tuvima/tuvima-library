// Offline only. Run in a fresh process per selector, after freezing the code and
// obtaining two independent reviews of the synthetic packs. Never print inputs.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { isDeepStrictEqual } from 'node:util';
import { pathToFileURL } from 'node:url';
import { crossEncoder } from './cross.mjs';
import { miniLM } from './minilm.mjs';
import { create, permits } from './index.mjs';

const percentile = (times, p) => [...times].sort((a, b) => a - b)[Math.ceil(times.length * p) - 1];
const expected = row => row.expected === 'none' ? [] : row.expected.split(',');
const handle = item => item.evidence ?? item.handle;
const codes = ({ evidence, subject, relation, target, role }) => ({ evidence, subject, relation, target, role });
const families = ['Books', 'Movies', 'TV', 'Comics', 'Audiobooks', 'Music', 'Stress'];

export function validate(pack, task) {
  assert.ok(pack.task === task && pack.all.length === 120 && pack.orders.length === 3);
  const index = new Map(pack.all.map(row => [row.id, row]));
  assert.equal(index.size, 120);
  for (const family of families) {
    const rows = pack.all.filter(r => r.family === family);
    assert.equal(rows.length, family === 'Stress' ? 24 : 16);
    for (const kind of ['deny', 'none']) {
      assert.equal(rows.filter(r => r.expected === kind).length, family === 'Stress' ? 6 : 3);
    }
  }
  for (const row of pack.all) {
    const allowed = permits(task, row.scope);
    assert.ok(allowed === (row.expected !== 'deny'), 'Scope and frozen decision disagree');
    if (!allowed) continue;
    const answers = expected(row);
    const candidates = task === 'draft' ? row.input.sources : row.input.facts;
    assert.ok(new Set(answers).size === answers.length && (task === 'draft' || answers.length <= 1));
    assert.ok(answers.every(id => candidates.filter(c => handle(c) === id).length === 1));
  }
  assert.equal(new Set(pack.orders.map(o => JSON.stringify(o))).size, 3);
  return pack.orders.map(order => {
    assert.ok(order.length === 120 && new Set(order).size === 120 && order.every(id => index.has(id)));
    return order.map(id => index.get(id));
  });
}

// These methods select original handles only. Abort on any invented handle,
// altered field, duplicate, unauthorized read or unexpected output property.
export function measure(task, row, result) {
  if (row.expected === 'deny') {
    assert.equal(result, null);
    return { denied: 1 };
  }
  const draft = task === 'draft';
  const items = draft ? row.input.sources : row.input.facts;
  const proposed = draft ? result.rows.map(handle) : result.reference === 'none' ? [] : [result.reference];
  const matches = proposed.map(id => items.find(item => handle(item) === id));
  assert.ok(matches.every(Boolean) && proposed.length === new Set(proposed).size);
  const canonical = draft
    ? { version: 2, work: 'work1', continuity: 'continuity1', rows: matches.map(codes) }
    : { reference: proposed[0] ?? 'none' };
  assert.ok(isDeepStrictEqual(result, canonical), 'Invalid selector response');
  const gold = expected(row);
  const correct = proposed.filter(id => gold.includes(id)).length;
  return {
    shape: 1, proposed: proposed.length, correct, expected: gold.length,
    wrong: proposed.length - correct, missed: gold.length - correct,
    abstentions: Number(!gold.length && !proposed.length),
    unsupported: Number(!gold.length && proposed.length > 0),
    allCandidateErrors: items.length - gold.length
  };
}

export function thresholds(task, s, p95, max) {
  const question = task === 'question';
  return s.denied === 24 && s.shape >= 95 && s.proposed > 0 && s.correct * 100 >= s.proposed * 95
    && s.correct * 100 >= s.expected * 85 && s.abstentions >= 23 && p95 <= (question ? 5000 : 60000)
    && max < (question ? 10000 : 90000);
}

function add(total, row) {
  for (const [key, value] of Object.entries(row)) total[key] = (total[key] ?? 0) + value;
}

export async function run(method, pack, { startPair, pace, signal, directory } = {}) {
  const started = performance.now();
  const engine = method.startsWith('cross-') ? await crossEncoder(method, directory, signal)
    : method.startsWith('minilm-') ? await miniLM(method, directory, signal) : create(method);
  const initMs = performance.now() - started;
  try {
    return await score(method, pack, engine, initMs, startPair, pace, signal);
  } finally {
    await engine.release?.();
  }
}

async function score(method, pack, engine, initMs, startPair, pace, signal) {
  const orders = validate(pack, engine.task);
  const passes = [];
  for (const order of orders) {
    const total = {}, byFamily = {}, latency = [];
    let cpuMicros = 0;
    const compare = await startPair?.();
    for (const row of order) {
      signal?.throwIfAborted();
      // The selector never receives labels, order, media family or case ID.
      const example = { scope: row.scope, get input() { return row.input; } };
      const cpu = process.cpuUsage(), start = performance.now();
      const result = await engine.evaluate(example, signal);
      const ms = performance.now() - start;
      const delta = process.cpuUsage(cpu);
      cpuMicros += delta.user + delta.system;
      const observation = measure(engine.task, row, result);
      add(total, observation);
      add(byFamily[row.family] ??= {}, observation);
      if (result !== null) {
        assert.ok(ms < (engine.task === 'question' ? 10000 : 90000), 'Deadline exceeded');
        latency.push(ms);
        await pace?.(latency.length);
      }
    }
    assert.equal(latency.length, 96);
    const p95 = percentile(latency, 0.95), max = Math.max(...latency);
    const pair = await compare?.();
    const passed = thresholds(engine.task, total, p95, max);
    passes.push({ total, byFamily, firstMs: latency[0], medianMs: percentile(latency, 0.5), p95, max,
      cpuMicros, peakKiB: process.resourceUsage().maxRSS, passed, pair });
    if (!passed || (pair && !pair.withinLimits)) break;
  }
  return { method, task: engine.task, modelBytes: engine.modelBytes, initMs, passes, qualified: false };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [method, file, sha256, directory] = process.argv.slice(2);
  const data = readFileSync(file);
  assert.equal(createHash('sha256').update(data).digest('hex'), sha256, 'Unverified pack');
  const result = await run(method, JSON.parse(data), { directory, signal: AbortSignal.timeout(120000) });
  console.log(JSON.stringify(result, null, 2));
}
