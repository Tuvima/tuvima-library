// Compare independently reviewed, normalized observations. No requests, provider answers or private identifiers in output.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { cases, published } from './edition-quality.mjs';

const sources = ['apple_api','google_books','openlibrary','hardcover','kobo','audnexus','wikidata'];
const valid = condition => { if (!condition) throw Error('Invalid edition observation'); };
function isbn(value) {
  valid(typeof value === 'string');
  const digits = value.replace(/[- ]/g,'');
  valid(/^97[89]\d{10}$/.test(digits) &&
    [...digits].reduce((n,d,i)=>n+Number(d)*(i%2?3:1),0)%10 === 0);
  return digits;
}

export function compare({ targets, observations }) {
  valid(Array.isArray(targets) && targets.length && Array.isArray(observations));
  const expected = new Map();
  for (const target of targets) {
    const sample = [...cases, ...published].find(c=>c.id===target.id);
    valid(sample?.work && !expected.has(target.id));
    valid(!sample.isbn || isbn(sample.isbn)===isbn(target.isbn));
    valid(['print','ebook','audio'].includes(target.format));
    if (sample.publisherPages) valid(target.format === 'ebook' && (target.pages == null || target.pages === sample.publisherPages));
    else valid(target.pages == null || (Number.isSafeInteger(target.pages) && target.pages > 0 && target.format === 'print'));
    expected.set(target.id,{...target,pages:sample.publisherPages ?? target.pages,isbn:isbn(target.isbn),
      work:sample.work,edition:sample.edition,ordinal:sample.ordinal});
  }
  const seen = new Set();
  const rows = observations.map(o=>{
    const target = expected.get(o.id);
    const key = o.id+'/'+o.source;
    valid(target && sources.includes(o.source) && !seen.has(key));
    seen.add(key);
    const identity = o.work && o.work !== target.work ? 'wrong-work' :
      o.ordinal != null && target.ordinal != null && o.ordinal !== target.ordinal ? 'wrong-volume' :
      o.source === 'wikidata' && (!target.edition || !o.edition || !o.work) ? 'no-edition' :
      o.source === 'wikidata' && o.edition !== target.edition ? 'wrong-edition' :
      !o.isbn ? 'no-edition' : isbn(o.isbn) !== target.isbn ? 'wrong-isbn' :
      o.format !== target.format ? 'check-format' : 'isbn-and-format';
    const matched = identity === 'isbn-and-format';
    valid(o.pages == null || Number.isSafeInteger(o.pages) && o.pages > 0);
    valid(o.minutes == null || Number.isFinite(o.minutes) && o.minutes > 0);
    valid(target.minutes == null || Number.isFinite(target.minutes) && target.minutes > 0);
    const actual = target.format === 'audio' ? o.minutes : o.pages;
    const reference = target.format === 'audio' ? target.minutes : target.pages;
    const length = !matched ? 'withheld' : actual == null ? 'absent' : reference == null ? 'unverified' :
      reference === actual ? 'agrees' : 'conflict';
    const cover = !matched || o.jacketReviewed !== true ? 'unverified' :
      o.correctJacket !== true ? 'reject' : o.legibleAt175 === true && Number.isInteger(o.width) &&
      o.width >= 175 && Number.isInteger(o.height) && o.height > 0 ? 'reviewed' : 'check-quality';
    const synopsis = o.retail === true ? 'promotional' :
      o.retail === false && o.spoilerReviewed === true ? 'reviewed' : 'unverified';
    return {id:o.id, source:o.source, identity, length, cover, synopsis,
      subjects:o.noisy === true ? 'review' : o.subjectChecked === true ? 'plausible' : 'unverified',
      bridge:o.work === target.work ? 'work-confirmed' : o.work ? 'conflict' : 'unverified',
      series:target.ordinal && o.ordinal === target.ordinal ? 'agrees' : 'unverified'};
  });
  const coverage = sources.map(source=>{
    const own=rows.filter(r=>r.source===source);
    const fields = {};
    for (const [name, good, bad] of [
      ['identity','isbn-and-format',['wrong-work','wrong-volume','wrong-isbn','wrong-edition']],
      ['length','agrees',['conflict']], ['bridge','work-confirmed',['conflict']],
      ['cover','reviewed',['reject']], ['synopsis','reviewed',['promotional']],
      ['subjects','plausible',[]], ['series','agrees',[]],
    ]) {
      const counts = { accepted:0, rejected:0, missing:0, uncertain:0, unobserved:targets.length-own.length };
      for (const row of own) {
        const value = row[name];
        counts[value===good ? 'accepted' : bad.includes(value) ? 'rejected' :
          value==='absent' ? 'missing' : 'uncertain']++;
      }
      fields[name]=counts;
    }
    return {source,fields,observed:own.length,matched:own.filter(r=>r.identity==='isbn-and-format').length,
      conflicts:own.filter(r=>r.length==='conflict').length};
  });
  const disagreements = [...expected.keys()].filter(id=>new Set(observations.filter(o=>o.id===id &&
    rows.some(row=>row.id===id && row.source===o.source && row.identity==='isbn-and-format'))
    .map(o=>expected.get(id).format==='audio'?o.minutes:o.pages).filter(n=>n!=null)).size>1);
  return { coverage, disagreements, rows };
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  try {
    console.log(JSON.stringify(compare(JSON.parse(readFileSync(process.argv[2],'utf8'))),null,2));
  } catch {
    console.error('Expected reviewed book edition observations. See engineering/validation/book-provider-quality.md.');
    process.exitCode=2;
  }
}
