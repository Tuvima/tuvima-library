// Run with Node 22+: node tools/edition-quality.mjs <baseline run folder> [replay folder]
// Read existing Engine exports only. Do not put raw records, provider answers or review text into CI logs.
// See New-EditionQualitySample.ps1 for inputs and Compare-IngestionCoverage.ps1 for full-catalogue gates.
import { readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

// Known work IDs come from the existing catalogue assertions. null means a deliberate negative,
// undefined means no verified label. A present, unlabelled value is still awaiting review.
export const cases = [
  { id: 'clean', path: 'books/Dune.epub', work: 'Q190192', isbn: '9780441013593' },
  { id: 'volume-1', path: 'books/The Lightning Thief.epub', work: 'Q501514', ordinal: 1 },
  { id: 'volume-2', path: 'books/The Sea of Monsters.epub', work: 'Q901384', ordinal: 2 },
  { id: 'text', path: "books/Alice's Adventures in Wonderland.pdf", work: 'Q92640', pages: 1 },
  { id: 'scan', path: 'books/Pride and Prejudice.pdf', pages: 1 },
  { id: 'issue', path: 'comics/Daredevil (1964) 15.cbz', ordinal: 15 },
  { id: 'abridged', path: 'audiobooks/Neuromancer - Robertson Dean (Abridged).mp3' },
  { id: 'cut', path: 'movies/8 Mile (2002) {edition-Extended Cut}.mp4' },
  { id: 'digital', path: 'books/Glass Orchards.epub', work: null, isbn: '9780000000026' },
  { id: 'translation', path: 'books/Les Lanternes.epub', work: null, isbn: '9780000000033', language: 'fr' },
  { id: 'omnibus', path: 'books/River Cities Omnibus.epub', work: null, isbn: null },
  { id: 'conflict', path: 'books/Paper Footsteps.epub', work: null, isbn: null },
  { id: 'reference', path: 'books/The Uncharted Bell.epub', work: null, isbn: null },
];

export const published = JSON.parse(readFileSync(new URL('./published-editions.json', import.meta.url), 'utf8'))
  .map(({ id, title, isbn, work, edition, publisherPages }) =>
    ({ id, path: 'books/' + title + '.epub', isbn, work, edition, publisherPages }));

export function inventory(record) {
  const paths = new Set(record.items.map(item => item.path));
  const suite = [cases, published].find(list => list.length === paths.size && list.every(s => paths.has(s.path)));
  if (!suite || paths.size !== record.items.length || record.view_items.length)
    throw Error('Expected all 13 focused cases or all 10 published editions exactly once.');
  return suite;
}

function assess(value, expected) {
  if (expected === null) return value == null ? 'abstained' : 'wrong';
  if (value == null || value === '') return 'missing';
  if (expected === undefined) return 'unverified';
  return value === expected ? 'correct' : 'wrong';
}

const formats = { epub: 'Books', pdf: 'Books', cbz: 'Comics', mp3: 'Audiobooks', mp4: 'Movies' };

// Published labels use ISBN-13. Accept an equivalent ISBN-10 only after checking its own
// check digit. In particular, a 979 publication has no ten-digit representation.
export function editionNumber(raw, key) {
  const number = String(raw).trim().replace(/^(?:urn:)?isbn:/i, '').replace(/[\s-]/g, '').toUpperCase();
  if (key.endsWith('10') && number.length !== 10 || key.endsWith('13') && number.length !== 13) return null;
  if (/^97[89]\d{10}$/.test(number)) {
    return [...number].reduce((sum, n, i) => sum + Number(n) * (i % 2 ? 3 : 1), 0) % 10 ? null : number;
  }
  if (!/^\d{9}[\dX]$/.test(number) ||
      [...number].reduce((sum, n, i) => sum + (n === 'X' ? 10 : Number(n)) * (10 - i), 0) % 11) return null;
  const prefix = '978' + number.slice(0, 9);
  const sum = [...prefix].reduce((total, n, i) => total + Number(n) * (i % 2 ? 3 : 1), 0);
  return prefix + (10 - sum % 10) % 10;
}

function assessIsbn(asset, work, expected) {
  const read = scope => ['isbn', 'isbn_13', 'isbn_10'].map(key => [key, scope.scalars[key]])
    .filter(([, claim]) => claim?.value || claim?.conflicted || claim?.needs_review);
  const file = read(asset);
  const claims = file.length ? file : read(work);
  if (claims.some(([, c]) => c.conflicted || c.needs_review)) return 'uncertain';
  const numbers = new Set(claims.map(([key, c]) => editionNumber(c.value, key)));
  if (numbers.size > 1) return 'uncertain';
  if (numbers.has(null)) return 'wrong';
  return assess([...numbers][0], expected);
}

function measure(sample, item) {
  const file = item.values.asset;
  const work = item.values.work;
  const field = name => file.scalars[name] ?? work.scalars[name];
  const format = sample.path.split('.').at(-1);
  const qid = item.work.qid ?? item.identity.wikidata_qid ?? item.identity.resolved_qid;
  const artwork = item.artwork['asset/Primary'] ?? item.artwork['work/Primary'];
  const synopsis = field('description') ?? field('short_description') ?? field('synopsis');
  const length = ['mp3', 'mp4'].includes(format) ? field('duration') : field('page_count');
  const genre = field('genre')?.value ?? file.arrays.genre?.[0] ?? work.arrays.genre?.[0];
  const editionClaim = field('edition_qid') ?? field('audiobook_edition_qid');
  const fields = {
    work: assess(qid, sample.work),
    edition: assess(item.edition.qid ?? editionClaim?.value, sample.edition),
    cover: assess(artwork?.content_hash),
    genre: assess(genre),
    length: assess(length?.value, sample.pages?.toString()),
    synopsis: assess(synopsis?.value),
  };
  if ('isbn' in sample) {
    fields.isbn = assessIsbn(file, work, sample.isbn);
  }
  if (editionClaim?.conflicted || editionClaim?.needs_review ||
      (item.edition.qid && editionClaim?.value && item.edition.qid !== editionClaim.value)) {
    fields.edition = 'uncertain';
  }
  if (qid && (qid === item.edition.qid || qid === editionClaim?.value)) fields.edition = 'wrong';
  if (sample.ordinal) fields.ordinal = assess(item.work.ordinal, sample.ordinal);
  // Reflowable page counts vary. A discrepancy is for review, not an identity failure.
  if (sample.publisherPages) {
    fields.publisherPages = !length?.value ? 'missing' :
      fields.isbn !== 'correct' || fields.work !== 'correct' || length.conflicted || length.needs_review ||
      ['wrong','uncertain'].includes(fields.edition) || (!file.scalars.page_count && fields.edition !== 'correct')
        ? 'uncertain' : Number(length.value) === sample.publisherPages ? 'agrees' : 'review';
  }
  if (sample.language) fields.language = assess(field('language')?.value, sample.language);
  // This fixture contains only one file per work. Any merge is a regression, even within a series.
  if (item.work.assets.length !== 1 || item.work.assets[0] !== sample.path ||
      item.edition.assets.length !== 1 || item.edition.assets[0] !== sample.path) fields.grouping = 'wrong';
  if (item.media_type !== formats[format]) fields.format = 'wrong';
  return { id: sample.id, format, fields, withoutUniverse: item.identity.job_state === 'ReadyWithoutUniverse' };
}

export function score(record, settled) {
  if (record.schema !== 'tuvima-ingestion-baseline/1') throw Error('Expected an ingestion baseline v1 record.');
  const index = new Map(record.items.map(item => [item.path, item]));
  const suite = inventory(record);
  const metadata = record.metadata;
  const misses = metadata.provider_answers_not_recorded.length;
  const rows = suite.map(sample => measure(sample, index.get(sample.path)));
  const blocked = [];
  if (!settled) blocked.push('incomplete run');
  if (misses) blocked.push('recording misses');
  if (metadata.held_kinds.length) blocked.push('held media');
  const fieldCounts = {};
  for (const row of rows) {
    for (const [key, status] of Object.entries(row.fields)) {
      const counts = fieldCounts[key] ??= {};
      counts[status] = (counts[status] ?? 0) + 1;
      if (status === 'wrong' || (['edition', 'isbn'].includes(key) && status === 'uncertain')) blocked.push(row.id + '/' + key);
    }
  }
  const times = Object.values(record.timings.start_to_ready_seconds).sort((a, b) => a - b);
  const reviews = record.items.flatMap(item => item.review).concat(record.unattached_review);
  // Preserve the raw field counts. An absent external ID is a different question
  // from losing a known link or failing to identify the ebook from its ISBN.
  const editionCoverage = suite === published ? {
    workAndIsbn: rows.filter(r => r.fields.work === 'correct' && r.fields.isbn === 'correct').length,
    labelled: published.filter(s => s.edition).length,
    verifiedLinks: rows.filter(r => r.fields.edition === 'correct' && r.fields.work === 'correct' && r.fields.isbn === 'correct').length,
    missingKnownLinks: rows.filter((r, i) => published[i].edition && r.fields.edition === 'missing').map(r => r.id),
    withoutReference: rows.filter((r, i) => !published[i].edition && r.fields.edition === 'missing').map(r => r.id),
    newLinksToReview: rows.filter(r => r.fields.edition === 'unverified').map(r => r.id),
  } : undefined;
  return {
    editionCoverage,
    readyWithoutUniverse: rows.filter(row => row.withoutUniverse).length,
    files: rows.length, ready: times.length, readyP95Seconds: times[Math.ceil(times.length * .95) - 1] ?? null,
    totalSeconds: record.timings.total_seconds ?? null, unrecordedRequests: misses,
    pendingReviews: reviews.filter(r => r.status === 'Pending').length, fieldCounts, rows, blocked,
  };
}

// A comparison is only meaningful when both runs replayed the same answers. Use the existing
// --compare-baseline for full value diffs. This focused gate never includes provider text in output.
export function regressions(before, after) {
  const failures = [];
  const source = report => report.metadata.provider_answers?.match(/^replay: \d+ answers, \d+ not recorded, (.+)$/)?.[1];
  if (!source(before) || source(before) !== source(after)) failures.push('different or non-replayed recordings');
  const candidates = new Map(after.items.map(item => [item.path, item]));
  const controls = new Map(before.items.map(item => [item.path, item]));
  const suite = inventory(before);
  if (suite !== inventory(after)) throw Error('Different inventories.');
  for (const sample of suite) {
    const left = controls.get(sample.path);
    const right = candidates.get(sample.path);
    // A different item reaching Ready cannot compensate for a lost title.
    const wasReady = before.timings.start_to_ready_seconds[sample.path];
    const nowReady = after.timings.start_to_ready_seconds[sample.path];
    if (Number.isFinite(wasReady) && (!Number.isFinite(nowReady) || nowReady < 0)) {
      failures.push(sample.id + '/lost Ready');
    }
    if (left.identity.job_state === 'Ready' && right.identity.job_state === 'ReadyWithoutUniverse') {
      failures.push(sample.id + '/lost universe');
    }
    const prior = measure(sample, left).fields;
    const next = measure(sample, right).fields;
    for (const [key, value] of Object.entries(prior)) {
      if ((['correct', 'abstained', 'agrees'].includes(value) && next[key] !== value) ||
          (value === 'unverified' && next[key] === 'missing')) failures.push(sample.id + '/' + key);
    }
    for (const scope of ['work', 'edition']) {
      if (left[scope].qid && left[scope].qid !== right[scope].qid) failures.push(sample.id + '/' + scope + ' changed');
    }
  }
  return failures;
}

export function checkedRun(folder) {
  const read = file => JSON.parse(readFileSync(join(folder, file), 'utf8'));
  const record = read('baseline-record.json');
  const report = readFileSync(join(folder, 'ingestion-report.md'), 'utf8');
  const unchanged = report.split(/\r?\n/).find(line => line.startsWith('Started '))?.includes('Input inventory unchanged: yes.');
  return { record, settled: read('run-info.json').settled === true && unchanged === true };
}

function loadRun(folder) {
  const { record, settled } = checkedRun(folder);
  return { record, report: score(record, settled) };
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  try {
    if (![3, 4].includes(process.argv.length)) throw Error();
    const control = loadRun(process.argv[2]);
    const candidate = process.argv[3] ? loadRun(process.argv[3]) : undefined;
    const changes = candidate ? regressions(control.record, candidate.record) : [];
    console.log(JSON.stringify({ control: control.report, candidate: candidate?.report, regressions: changes }, null, 2));
    if (control.report.blocked.length || candidate?.report.blocked.length || changes.length) process.exitCode = 1;
  } catch {
    console.error('Expected a complete focused baseline folder and optionally a second replay folder.');
    process.exitCode = 2;
  }
}
