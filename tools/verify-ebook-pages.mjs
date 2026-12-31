// Offline verification only. Never write reported pages back to a reflowable book.
import { createHash } from 'node:crypto';
import { readFileSync, readdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkedRun, editionNumber, published, score } from './edition-quality.mjs';
import { compare } from './compare-book-editions.mjs';

function single(claims, property, read) {
  const statements = (claims[property] ?? []).filter(s => s.rank !== 'deprecated');
  const active = statements.some(s => s.rank === 'preferred')
    ? statements.filter(s => s.rank === 'preferred') : statements;
  const values = new Set(active.map(s => s.mainsnak?.snaktype === 'value' &&
    !Object.keys(s.qualifiers ?? {}).length ? read(s.mainsnak.datavalue?.value) : undefined));
  return values.size === 1 ? [...values][0] : undefined;
}

export function checkPages(book, entity) {
  if (!book.edition) return 'no-reference';
  if (entity?.id !== book.edition || !entity.claims) return 'no-record';
  const claims = entity.claims;
  if (single(claims, 'P629', v => v?.id) !== book.work) return 'check-work';
  const identifiers = [['P212','isbn_13'],['P957','isbn_10']]
    .filter(([key]) => claims[key]?.some(s => s.rank !== 'deprecated'))
    .map(([key, type]) => single(claims, key, v => typeof v === 'string' && editionNumber(v, type)));
  if (!identifiers.length || identifiers.some(value => value !== book.isbn)) return 'check-isbn';
  if (single(claims, 'P437', v => v?.id) !== 'Q128093') return 'check-format';
  const pages = single(claims, 'P1104', q => {
    if (q?.unit !== '1' || !/^\+?[1-9]\d*$/.test(q.amount)) return;
    const n = Number(q.amount);
    if (Number.isSafeInteger(n) && [q.lowerBound, q.upperBound].every(b => b == null || Number(b) === n))
      return n;
  });
  if (!pages) return claims.P1104?.length ? 'check-count' : 'absent';
  const { id, isbn, edition, work } = book;
  return compare({ targets: [{ id, isbn, format: 'ebook' }],
    observations: [{ id, isbn, edition, work, format: 'ebook', source: 'wikidata', pages }] }).rows[0].length;
}

function* recordedEditions(folder) {
  const wanted = new Set(published.map(b => b.edition).filter(Boolean));
  const seen = new Set();
  for (const file of readdirSync(join(folder, 'entries'))) {
    if (!file.endsWith('.json')) continue;
    const { Key, Status, Body } = JSON.parse(readFileSync(join(folder, 'entries', file)));
    if (Status !== 200 || !Key.startsWith('GET https://www.wikidata.org/w/api.php?')) continue;
    const query = new URL(Key.split(' ')[1]).searchParams;
    const ids = query.get('ids')?.split('|') ?? [];
    if (query.get('action') !== 'wbgetentities' || !ids.some(id => wanted.has(id)) || seen.has(Body)) continue;
    if (!/^[a-f0-9]{64}$/.test(Body)) throw Error('Invalid recording');
    const bytes = readFileSync(join(folder, 'bodies', Body + '.bin'));
    if (createHash('sha256').update(bytes).digest('hex') !== Body) throw Error('Changed recording');
    seen.add(Body);
    for (const [key, entity] of Object.entries(JSON.parse(bytes).entities ?? {}))
      if (ids.includes(key) && wanted.has(key) && key === entity.id && entity.claims) yield entity;
  }
}

export function pageReport(run, entities) {
  const report = score(run.record, run.settled);
  if (!report.editionCoverage || report.blocked.length || report.pendingReviews || report.ready !== published.length)
    throw Error('Incomplete or ambiguous sample');
  const results = new Map(published.map(b => [b.edition, new Set()]));
  for (const entity of entities) {
    const book = published.find(b => b.edition && b.edition === entity.id);
    if (book) results.get(book.edition).add(checkPages(book, entity));
  }
  return published.map(({ id, edition, publisherPages }, index) => {
    const { fields } = report.rows[index];
    const checks = results.get(edition);
    const status = fields.work !== 'correct' || fields.isbn !== 'correct' ? 'check-match' :
      !edition && fields.edition === 'missing' ? 'no-reference' : fields.edition !== 'correct' ? 'check-edition' :
      checks.size > 1 ? 'inconsistent-records' : [...checks][0] ?? 'no-record';
    return { id, publisherPages, status };
  });
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  try {
    const run = checkedRun(process.argv[2]);
    const folder = process.argv[3] ?? join(process.argv[2], 'provider-answers');
    const rows = pageReport(run, recordedEditions(folder));
    console.log(JSON.stringify(rows, null, 2));
    if (rows.some(r => !['agrees','conflict','check-format','no-reference'].includes(r.status))) process.exitCode = 1;
  } catch {
    console.error('Expected a complete published ebook run and its local provider recording.');
    process.exitCode = 2;
  }
}
