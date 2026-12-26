// Read-only calibration. No labels are written and this never counts as a reviewer.
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';

const data = readFileSync(new URL('../../tests/MediaEngine.Api.Tests/WorldQualification/cases.psv', import.meta.url), 'utf8');
const rows = data.trim().split(/\r?\n/).slice(1).map(line => {
  const [id, gate, , , first, second, text] = line.split('|');
  assert.ok(text && first && second && first !== second);
  const family = id.slice(0, -2);
  // Mirror WorldCase.AnswerIndex. Only the typed pair and text reach the selector.
  const pair = Number(id.slice(-2)) % 2 ? [second, first] : [first, second];
  const choice = gate === 'select' ? 'AB'[pair.indexOf(first)] : gate === 'empty' ? 'none' : 'blocked';
  return { id, family, pair: pair.join('/'), choice, text: text.toLowerCase().replace(/\W+/g, ' ').trim() };
});
assert.equal(new Set(rows.map(r => r.id)).size, rows.length);
assert.equal(new Set(rows.map(r => r.text)).size, rows.length, 'Repeated statement including development examples');
const scored = rows.filter(r => r.family !== 'dev');
const sent = scored.filter(r => r.choice !== 'blocked');
const counts = group => Object.fromEntries(['A', 'B', 'none', 'blocked'].map(c =>
  [c, group.filter(r => r.choice === c).length]));
const families = Object.fromEntries([...new Set(scored.map(r => r.family))].map(f =>
  [f, counts(scored.filter(r => r.family === f))]));
for (const family of Object.values(families)) assert.equal(family.A, family.B);
assert.deepEqual(counts(scored), { A: 36, B: 36, none: 24, blocked: 24 });

// Estimate how often option order alone predicts the answer in a held-out family.
// Learn only from other families, abstain on a tie or unseen pair.
let correct = 0;
for (const row of sent) {
  const votes = counts(sent.filter(r => r.family !== row.family && r.pair === row.pair));
  const top = Math.max(votes.A, votes.B, votes.none);
  const winners = ['A', 'B', 'none'].filter(c => votes[c] === top);
  if ((winners.length === 1 ? winners[0] : 'none') === row.choice) correct++;
}
console.log(JSON.stringify({ uniqueStatements: rows.length, scored: scored.length, families,
  totals: counts(scored), eligible: sent.length, pairOnlyCorrect: correct }, null, 2));
