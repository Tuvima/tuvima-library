import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cases, regressions, score } from '../../tools/edition-quality.mjs';

function baseline() {
  return {
    schema: 'tuvima-ingestion-baseline/1',
    metadata: {
      provider_answers_not_recorded: [], held_kinds: [],
      provider_answers: 'replay: 7 answers, 0 not recorded, private-folder',
    },
    items: cases.map(sample => ({
      path: sample.path,
      media_type: { books: 'Books', audiobooks: 'Audiobooks', movies: 'Movies', comics: 'Comics' }[sample.path.split('/')[0]],
      identity: {},
      work: { qid: sample.work, ordinal: sample.ordinal, assets: [sample.path] },
      edition: { assets: [sample.path] },
      values: {
        asset: { scalars: {
          isbn: { value: sample.isbn }, language: { value: sample.language },
          description: { value: 'private-response' },
        }, arrays: {} },
        work: { scalars: {}, arrays: {} },
      },
      artwork: {}, review: [],
    })),
    timings: { start_to_ready_seconds: { [cases[0].path]: 2 } },
    view_items: [], unattached_review: [],
  };
}

function item(record, id) {
  return record.items.find(i => i.path === cases.find(sample => sample.id === id).path);
}

test('unknowns remain unverified and negative controls are distinct from successful matches', () => {
  const input = baseline();
  const result = score(input, true);
  assert.equal(result.files, 13);
  assert.equal(result.ready, 1);
  assert.deepEqual(result.blocked, []);
  assert.deepEqual(result.fieldCounts.isbn, { correct: 3, abstained: 3 });
  assert.deepEqual(result.fieldCounts.work, { correct: 4, abstained: 5, missing: 4 });
  assert.deepEqual(result.fieldCounts.synopsis, { unverified: 13 });
  assert.doesNotMatch(JSON.stringify(result), /private-folder|private-response/);
});

test('work and edition IDs, ISBNs and adjacent volumes stay distinct', () => {
  const input = baseline();
  item(input, 'digital').values.asset.scalars.isbn.value = '9780000000019';
  item(input, 'digital').external_ids = { isbn: ['9780000000026'] };
  item(input, 'omnibus').identity.resolved_qid = 'Q1234';
  item(input, 'volume-1').work.assets.push(item(input, 'volume-2').path);
  item(input, 'volume-2').work.ordinal = 1;
  item(input, 'clean').edition.qid = 'Q111';
  const result = score(input, true);
  assert.deepEqual(result.fieldCounts.edition, { unverified: 1, missing: 12 });
  assert.deepEqual(result.blocked.sort(), ['digital/isbn', 'omnibus/work', 'volume-1/grouping', 'volume-2/ordinal']);
});

test('reruns compare the same files, recording and field coverage irrespective of order', () => {
  const before = baseline();
  const after = baseline();
  after.items.reverse();
  assert.deepEqual(regressions(before, after), []);
  item(after, 'translation').values.asset.scalars.isbn.needs_review = true;
  delete item(after, 'text').values.asset.scalars.description;
  item(before, 'issue').edition.qid = 'Q123';
  assert.ok(regressions(before, after).includes('translation/isbn'));
  assert.ok(regressions(before, after).includes('text/synopsis'));
  assert.ok(regressions(before, after).includes('issue/edition changed'));
  after.metadata.provider_answers = 'record: 7 answers, 0 not recorded, private-folder';
  assert.match(regressions(before, after)[0], /non-replayed/);
});

test('a different title reaching Ready cannot mask a regression, and zero seconds is valid', () => {
  const before = baseline();
  const after = baseline();
  before.timings.start_to_ready_seconds[cases[0].path] = 0;
  after.timings.start_to_ready_seconds = { [cases[1].path]: 4 };
  assert.deepEqual(regressions(before, after), ['clean/lost Ready']);
  after.timings.start_to_ready_seconds[cases[0].path] = 0;
  assert.deepEqual(regressions(before, after), []);
});

test('partial runs, missed responses, duplicate cases and unexpected paths fail closed', () => {
  const input = baseline();
  input.metadata.provider_answers_not_recorded.push('private-request');
  assert.deepEqual(score(input, false).blocked, ['incomplete run', 'recording misses']);
  assert.doesNotMatch(JSON.stringify(score(input, true)), /private-request/);
  input.items[0] = input.items[1];
  assert.throws(() => score(input, true), /13 focused cases/);
  const other = baseline();
  other.items[0].path = 'unexpected';
  assert.throws(() => score(other, true), /13 focused cases/);
});
