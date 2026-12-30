import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cases } from '../../tools/edition-quality.mjs';
import { fieldReport, reviewChanges } from '../../tools/book-provider-quality.mjs';

function sample() {
  return {
    schema: 'tuvima-ingestion-baseline/1',
    metadata: { held_kinds: [], provider_answers_not_recorded: [] },
    items: cases.map(c => ({
      path: c.path,
      media_type: { books: 'Books', audiobooks: 'Audiobooks', comics: 'Comics', movies: 'Movies' }[c.path.split('/')[0]],
      work: { assets: [c.path], qid: c.work, ordinal: c.ordinal },
      edition: { assets: [c.path] },
      identity: {}, artwork: {}, review: [],
      values: { asset: { scalars: {}, arrays: {} }, work: { scalars: {}, arrays: {} } },
    })),
    timings: { start_to_ready_seconds: {} }, view_items: [], unattached_review: [],
  };
}

test('separate cover observations and URL attribution without revealing evidence', () => {
  const baseline = sample();
  const item = baseline.items[0];
  item.values.work.scalars.cover = { provider: 'apple_api', value: 'private-url' };
  item.artwork['work/Primary'] = { provider: 'provider', width: 1440, height: 2300, content_hash: 'private-hash' };
  item.values.asset.scalars.description = { value: 'The private bestseller wins a prize.', provider: 'private-provider' };
  item.values.work.arrays.genre = ['Science Fiction [private]'];
  const result = fieldReport(baseline, true);
  assert.equal(result.rows.length, 13);
  assert.equal(result.rows[0].cover.claimSource, 'apple_api');
  assert.equal(result.rows[0].cover.storedSource, 'provider');
  assert.equal(result.rows[0].genre.subject, 'plausible');
  assert.equal(result.rows[0].synopsis.review, true);
  assert.doesNotMatch(JSON.stringify(result), /private|https?:|\.epub/);
});

test('replacement art, lost terms and different lengths trigger review even at unchanged coverage', () => {
  const before = sample();
  before.items[0].artwork['asset/Primary'] = { content_hash: 'one' };
  before.items[0].values.asset.arrays.genre = ['adventure', 'fantasy'];
  before.items[0].values.asset.scalars.page_count = { value: '200' };
  const after = structuredClone(before);
  after.items[0].artwork['asset/Primary'].content_hash = 'two';
  after.items[0].values.asset.arrays.genre.pop();
  after.items[0].values.asset.scalars.page_count.value = '300';
  after.items.reverse();
  assert.deepEqual(reviewChanges(before, after), ['clean/cover', 'clean/genre', 'clean/length']);
});

test('a changed source for identical stored artwork still requires review', () => {
  const before = sample();
  before.items[0].artwork['asset/Primary'] = { content_hash: 'same', provider: 'first' };
  const after = structuredClone(before);
  after.items[0].artwork['asset/Primary'].provider = 'second';
  assert.deepEqual(reviewChanges(before, after), ['clean/cover']);
});

test('repeated jackets, small covers and secondary description changes surface without disclosing content', () => {
  const before = sample();
  const after = structuredClone(before);
  for (const item of after.items.slice(1, 3)) {
    item.artwork['work/Primary'] = { content_hash: 'private', width: 100, height: 150 };
  }
  after.items[1].values.asset.scalars.synopsis = {value:'Now a major motion picture! private'};
  after.items[1].values.asset.scalars.edition_qid = {value:'Q12345'};
  const result = fieldReport(after, true);
  assert.equal(result.rows[1].cover.tile, 'upscaled');
  assert.ok(result.rows[1].cover.sharedAcrossTitles && result.rows[2].cover.sharedAcrossTitles);
  assert.equal(result.rows[1].synopsis.review, true);
  assert.doesNotMatch(JSON.stringify(result), /private|Q12345/);
  assert.deepEqual(reviewChanges(before, after), ['volume-1/cover','volume-1/edition','volume-1/synopsis','volume-2/cover']);
});

test('an unavailable source leaves missing values visible and cannot pass an incomplete comparison', () => {
  const baseline = sample();
  baseline.metadata.provider_answers_not_recorded.push('private');
  const result = fieldReport(baseline, false);
  assert.deepEqual(result.blocked, ['incomplete run', 'recording misses']);
  assert.equal(result.rows[0].cover, null);
  assert.equal(result.rows[0].synopsis, null);
  assert.doesNotMatch(JSON.stringify(result), /private/);
});
