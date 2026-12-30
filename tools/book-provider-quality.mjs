// Offline companion to edition-quality.mjs. Compare *winning* field coverage from the existing
// baseline export. It cannot measure sources that have not been approved or run.
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { checkedRun, inventory, regressions, score } from './edition-quality.mjs';

// A plausible subject is only a coarse screen. Do not mark other subjects wrong automatically.
const subjects = {
  clean: /science fiction|space opera|speculative fiction/i,
  'volume-1': /fantasy|adventure/i,
  'volume-2': /fantasy|adventure/i,
  text: /fantasy|children|nonsense/i,
  scan: /romance|social|manners|romantic/i,
  abridged: /cyberpunk|science fiction|speculative fiction/i,
  issue: /superhero/i,
  cut: /drama|musical/i,
};

const sources = new Set(['local_processor', 'apple_api', 'wikidata', 'wikipedia', 'tmdb', 'comicvine',
  'openlibrary', 'hardcover', 'google_books', 'kobo', 'audnexus', 'provider']);
function source(label) {
  return sources.has(label) ? label : 'unattributed';
}

function fields(item, id, shared) {
  const { asset, work } = item.values;
  const field = name => asset.scalars[name] ?? work.scalars[name];
  const art = item.artwork['asset/Primary'] ?? item.artwork['work/Primary'];
  const text = field('description') ?? field('short_description') ?? field('synopsis');
  const genres = asset.arrays.genre ?? work.arrays.genre ?? [field('genre')?.value].filter(Boolean);
  const length = field(['Audiobooks', 'Movies'].includes(item.media_type) ? 'duration' : 'page_count');
  const hasImage = Boolean(art?.content_hash);
  return {
    cover: hasImage ? {
      // Canonical URL provider may differ from the stored image provider. Keep both labels.
      claimSource: source(field('cover')?.provider), storedSource: source(art.provider),
      width: Number.isInteger(art.width) ? art.width : null,
      height: Number.isInteger(art.height) ? art.height : null,
      // A duplicate can be intentional. Only compare the reviewed fixture's distinct works.
      sharedAcrossTitles: shared,
      tile: !Number.isInteger(art.width) || !Number.isInteger(art.height) ? 'unknown' :
        Math.min(art.width, art.height) < 8 || Math.max(art.width, art.height) > 4*Math.min(art.width, art.height)
          ? 'check-shape' : art.width < 175 ? 'upscaled' : 'native-width',
    } : null,
    genre: genres.length ? {
      terms: genres.length,
      subject: subjects[id] && genres.some(g => subjects[id].test(g)) ? 'plausible' : 'review',
    } : null,
    length: length?.value ? { source: source(length.provider) } : null,
    synopsis: text?.value ? {
      source: source(text.provider),
      characters: text.value.length,
      // Flags request human review. A mention in narrative is not proof of advertising.
      review: /best[ -]?sell|buy now|order today|praise for|major motion picture|now a netflix series/i.test(text.value),
    } : null,
  };
}

export function fieldReport(record, settled) {
  const summary = score(record, settled);
  const byPath = new Map(record.items.map(item => [item.path, item]));
  const hash = item => (item.artwork['asset/Primary'] ?? item.artwork['work/Primary'])?.content_hash;
  const use = new Map();
  for (const item of record.items) {
    const key = hash(item);
    if (key) use.set(key, (use.get(key) ?? 0) + 1);
  }
  const rows = inventory(record).map(({ path, id }, index) => {
    const row = summary.rows[index];
    const item = byPath.get(path);
    return { id, format: row.format, work: row.fields.work, edition: row.fields.edition,
      ...fields(item, id, use.get(hash(item)) > 1) };
  });
  return { rows, blocked: summary.blocked };
}

export function reviewChanges(before, after) {
  const cases = inventory(before);
  if (inventory(after) !== cases) throw Error('Different inventories.');
  const review = [];
  const previous = new Map(before.items.map(item => [item.path, item]));
  for (const item of after.items) {
    const old = previous.get(item.path);
    const id = cases.find(c => c.path === item.path)?.id;
    if (!old || !id) throw Error('Unexpected inventory.');
    function signature(row) {
      const { asset, work } = row.values;
      const field = key => asset.scalars[key] ?? work.scalars[key];
      const art = row.artwork['asset/Primary'] ?? row.artwork['work/Primary'];
      return {
        cover: [art?.content_hash, art?.width, art?.height, art?.provider, field('cover')?.provider],
        genre: asset.arrays.genre ?? work.arrays.genre ?? field('genre'),
        length: [field('duration'), field('page_count')],
        synopsis: [field('description'),field('short_description'),field('synopsis')],
        work: row.work.qid ?? row.identity.wikidata_qid ?? row.identity.resolved_qid,
        edition: [row.edition.qid,field('edition_qid'),field('audiobook_edition_qid')],
        isbn: [field('isbn'), field('isbn_13'), field('isbn_10')],
      };
    }
    const original = signature(old);
    const current = signature(item);
    for (const key of Object.keys(original)) {
      if (JSON.stringify(original[key]) !== JSON.stringify(current[key])) review.push(id + '/' + key);
    }
  }
  return review.sort();
}

function load(folder) {
  const { record, settled } = checkedRun(folder);
  return { record, report: fieldReport(record, settled) };
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  try {
    if (![3, 4].includes(process.argv.length)) throw Error();
    const control = load(process.argv[2]);
    const candidate = process.argv[3] ? load(process.argv[3]) : null;
    const review = candidate ? reviewChanges(control.record, candidate.record) : [];
    const blocked = candidate ? regressions(control.record, candidate.record) : [];
    console.log(JSON.stringify({ control: control.report, candidate: candidate?.report, review, blocked }, null, 2));
    if (control.report.blocked.length || candidate?.report.blocked.length || blocked.length) process.exitCode = 1;
  } catch {
    console.error('Expected a complete focused run and optionally a second replay. See book-provider-quality.md.');
    process.exitCode = 2;
  }
}
