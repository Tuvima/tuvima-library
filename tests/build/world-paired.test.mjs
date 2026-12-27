import test from 'node:test';
import assert from 'node:assert/strict';
import { compare } from '../../tools/world-review/paired.mjs';

import { sheets } from '../../tools/world-review/release-sheets.mjs';

function example() {
  const sample = { machine: 'm', build: 'b', workload: 'a', stalls: 0, crashes: 0, oom: 0 };
  const arm = { ms: 100, incorrect: 2, missed: 0, wrongSaved: 0 };
  return { task: 'draft', machine: 'm', build: 'b', cases: ['a'], observations: [
    { id: 'a', off: { ...sample, browseMs: [100] }, on: { ...sample, browseMs: [110] },
      manual: arm, all: arm, assisted: { ...arm, ms: 65, incorrect: 1 } }
  ] };
}

test('The paired report measures time and errors without granting a model', () => {
  const data = example();
  assert.deepEqual(compare(data), { task: 'draft', pairs: 1, offP95: 100, onP95: 110, interruptions: 0,
    withinBrowseLimit: true, medianMsSaved: 35, qualityPreserved: true, fewerIncorrectToReview: 1, qualified: false });
  data.task = 'question';
  delete data.observations[0].all;
  assert.equal(compare(data).fewerIncorrectToReview, null);
});

test('A faster review cannot hide a missed answer, playback failure or slower browsing', () => {
  const data = example();
  const row = data.observations[0];
  row.assisted.missed++;
  row.on.stalls++;
  row.on.browseMs[0]++;
  const result = compare(data);
  assert.equal(result.interruptions, 1);
  assert.equal(result.qualityPreserved, false);
  assert.equal(result.withinBrowseLimit, false);
});

test('Reject missing, duplicate, mismatched and invalid observations', () => {
  for (const mutate of [
    d => d.cases.push('b'),
    d => d.observations[0].on.machine = 'other',
    d => d.observations[0].manual.ms = NaN,
    d => d.observations[0].on.browseMs.pop(),
    d => { d.cases.push('b'); d.observations.push(d.observations[0]); }
  ]) {
    const data = example();
    mutate(data);
    assert.throws(() => compare(data));
  }
});

test('Development worksheets use distinct tickets and keep the case mapping separate', () => {
  const cases = Array.from({ length: 120 }, (_, i) => ({ Id: String(i), Input: i < 96 ? { question: 'test' } : null }));
  const pack = { task: 'question', protocol: 'A'.repeat(64), qualified: false, cases };
  const { A, B, key } = sheets(pack);
  assert.equal(Object.keys(key.mapping).length, 240);
  for (const sheet of [A, B]) {
    assert.equal(new Set(sheet.rows.map(row => key.mapping[row.ticket])).size, 120);
    assert.ok(sheet.rows.every(row => !('Id' in row) && row.decision === null));
  }
  assert.throws(() => sheets({ ...pack, cases: cases.slice(1) }));
});
