import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cases, checkedRun, published, regressions, score } from '../../tools/edition-quality.mjs';
import { fieldReport, reviewChanges } from '../../tools/book-provider-quality.mjs';
import { checkPages, pageReport } from '../../tools/verify-ebook-pages.mjs';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

function baseline(samples = cases) {
  return {
    schema: 'tuvima-ingestion-baseline/1',
    metadata: {
      provider_answers_not_recorded: [], held_kinds: [],
      provider_answers: 'replay: 7 answers, 0 not recorded, private-folder',
    },
    items: samples.map(sample => ({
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
    timings: { start_to_ready_seconds: { [samples[0].path]: 2 } },
    view_items: [], unattached_review: [],
  };
}

test('page verification checks the edition, parent work, ISBN and ebook format independently of length', () => {
  const book = published.find(b => b.edition);
  const claim = value => ({ rank: 'normal', mainsnak: { snaktype: 'value', datavalue: { value } } });
  const count = pages => claim({ unit: '1', amount: '+' + pages });
  const entity = (extra = {}) => ({ id: book.edition, claims: {
    P212: [claim(book.isbn)], P629: [claim({ id: book.work })], P437: [claim({ id: 'Q128093' })],
    P1104: [count(book.publisherPages)], ...extra,
  } });
  const check = extra => checkPages(book, entity(extra));
  assert.equal(check({}), 'agrees');
  assert.equal(checkPages(book, { ...entity(), id: book.work }), 'no-record');
  assert.equal(check({ P629: [claim({ id: 'Q1' })] }), 'check-work');
  assert.equal(check({ P212: [claim(book.isbn),claim('9780000000002')] }), 'check-isbn');
  assert.equal(check({ P957: [claim('0-553-90034-0')] }), 'check-isbn');
  assert.equal(check({ P437: [claim({ id: 'Q193934' })] }), 'check-format');
  assert.equal(check({ P437: [] }), 'check-format');
  assert.equal(check({ P1104: [] }), 'absent');
  assert.equal(check({ P1104: [count(1)] }), 'conflict');
  assert.equal(check({ P1104: [count(1),count(book.publisherPages)] }), 'check-count');
  assert.equal(check({ P1104: [count(0)] }), 'check-count');
  assert.equal(check({ P1104: [{...count(1), qualifiers: { P518: [] }}] }), 'check-count');
  assert.equal(check({ P1104: [{...count(1), rank: 'deprecated'},count(book.publisherPages)] }), 'agrees');
  const record = baseline(published);
  for (const [i, item] of record.items.entries()) {
    item.edition.qid = published[i].edition;
    record.timings.start_to_ready_seconds[item.path] = 1;
  }
  const run = { record, settled: true };
  const rows = pageReport(run, [entity(),entity({ P1104: [count(1)] })]);
  assert.equal(rows.find(r => r.id === book.id).status, 'inconsistent-records');
  assert.equal(rows.filter(r => r.status === 'no-reference').length, 5);
  assert.equal(rows.filter(r => r.status === 'no-record').length, 4);
  const unlabelled = published.findIndex(b => !b.edition);
  record.items[unlabelled].edition.qid = 'Q999';
  assert.equal(pageReport(run, [entity()])[unlabelled].status, 'check-edition');
  assert.throws(() => pageReport({record, settled: false}, []));
});

test('a settled report with changed input cannot qualify as a comparison', t => {
  const folder = mkdtempSync(join(tmpdir(), 'edition-report-'));
  t.after(() => rmSync(folder, { recursive: true }));
  writeFileSync(join(folder, 'baseline-record.json'), JSON.stringify(baseline()));
  writeFileSync(join(folder, 'run-info.json'), '{"settled":true}');
  for (const status of ['no', 'yes']) {
    writeFileSync(join(folder, 'ingestion-report.md'), 'Started today. Input inventory unchanged: ' + status + '.');
    assert.equal(checkedRun(folder).settled, status === 'yes');
  }
});

test('public labels have distinct works and valid format-specific ISBNs', () => {
  const labels = JSON.parse(readFileSync(new URL('../../tools/published-editions.json', import.meta.url)));
  assert.equal(new Set(labels.map(x => x.work)).size, 10);
  const editions = labels.filter(x => x.edition);
  assert.equal(new Set(editions.map(x => x.edition)).size, 5);
  assert.ok(editions.every(x => labels.every(l => l.work !== x.edition)));
  const numbers = labels.flatMap(x => x.print ? [x.isbn, x.print] : [x.isbn]);
  assert.equal(new Set(numbers).size, 15);
  for (const isbn of numbers) {
    assert.match(isbn, /^97[89]\d{10}$/);
    assert.equal([...isbn].reduce((sum, n, i) => sum + Number(n) * (i % 2 ? 3 : 1), 0) % 10, 0);
  }
});

test('edition coverage separates lost links from missing reference labels and unreviewed additions', () => {
  const input = baseline(published);
  for (const [i, sample] of published.entries()) input.items[i].edition.qid = sample.edition;
  const report = score(input, true);
  assert.deepEqual(report.editionCoverage, {
    workAndIsbn: 10, labelled: 5, verifiedLinks: 5, missingKnownLinks: [],
    withoutReference: ['messiah', 'children', 'wood', 'kafka', 'darkness'], newLinksToReview: [],
  });
  input.items[0].edition.qid = 'Q123';
  delete input.items[2].edition.qid;
  const changed = score(input, true).editionCoverage;
  assert.deepEqual(changed.missingKnownLinks, ['foundation']);
  assert.deepEqual(changed.newLinksToReview, ['messiah']);
  assert.equal(changed.verifiedLinks, 4);
});

test('an equivalent ISBN-10 counts once and conflicting or invalid aliases cannot pass', () => {
  const input = baseline();
  const fields = item(input, 'clean').values.asset.scalars;
  fields.isbn_10 = { value: '0-441-01359-7' };
  assert.deepEqual(score(input, true).blocked, []);
  delete fields.isbn;
  assert.equal(score(input, true).rows[0].fields.isbn, 'correct');
  fields.isbn_13 = { value: '9780441172719' };
  assert.deepEqual(score(input, true).blocked, ['clean/isbn']);
  delete fields.isbn_13;
  fields.isbn_10.value = '0441013598';
  assert.equal(score(input, true).rows[0].fields.isbn, 'wrong');
});

test('published inventory checks ebook numbers and distinct work and edition evidence', () => {
  const input = baseline(published);
  const hail = published.find(s => s.id === 'hail');
  const row = input.items.find(i => i.path === hail.path);
  row.edition.qid = hail.edition;
  row.values.asset.scalars.edition_qid = { value: 'Q1' };
  assert.equal(score(input, true).fieldCounts.edition.uncertain, 1);
  delete row.values.asset.scalars.edition_qid;
  row.values.work.scalars.page_count = { value: '496' };
  assert.equal(score(input, true).fieldCounts.publisherPages.agrees, 1);
  row.edition.qid = undefined;
  assert.equal(score(input, true).fieldCounts.publisherPages.uncertain, 1);
  row.edition.qid = hail.edition;
  row.values.work.scalars.page_count.needs_review = true;
  assert.equal(score(input, true).fieldCounts.publisherPages.uncertain, 1);
  row.values.work.scalars.page_count = { value: '400' };
  assert.equal(score(input, true).fieldCounts.publisherPages.review, 1);
  assert.deepEqual(score(input, true).fieldCounts.edition, { correct: 1, missing: 9 });
  assert.equal(fieldReport(input, true).rows.length, 10);
  const other = structuredClone(input);
  row.edition.qid = hail.work;
  input.items[0].values.asset.scalars.isbn.value = '9780593548448';
  assert.deepEqual(score(input, true).blocked, ['messiah/isbn', 'hail/edition']);
  assert.deepEqual(reviewChanges(other, input), ['hail/edition', 'messiah/isbn']);
  assert.ok(regressions(other, input).includes('hail/edition'));
  assert.throws(() => regressions(input, baseline()), /Different inventories/);
  input.items.pop();
  assert.throws(() => score(input, true), /published editions/);
});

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

test('a correct work link can coexist with a missing universe', () => {
  const before = baseline(published);
  before.items[0].identity.job_state = 'Ready';
  const after = structuredClone(before);
  after.items[0].identity.job_state = 'ReadyWithoutUniverse';
  const report = score(after, true);
  assert.equal(report.fieldCounts.work.correct, 10);
  assert.equal(report.readyWithoutUniverse, 1);
  assert.deepEqual(regressions(before, after), ['messiah/lost universe']);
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
