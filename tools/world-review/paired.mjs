// Aggregate redacted matched observations only. Never issue a release grant.
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

function requireData(ok) {
  if (!ok) throw new Error('Incomplete or inconsistent paired evidence');
}

function percentile(samples, fraction) {
  return [...samples].sort((a, b) => a - b)[Math.ceil(fraction * samples.length) - 1];
}

export function compare({ task, machine, build, cases, observations }) {
  requireData(['draft', 'question'].includes(task) && [machine, build].every(x => typeof x === 'string' && x.trim()));
  requireData(Array.isArray(cases) && cases.length > 0 && cases.every(x => typeof x === 'string' && x.trim())
    && new Set(cases).size === cases.length && Array.isArray(observations) && observations.length === cases.length);
  const pending = new Set(cases);
  const off = [], on = [], saved = [];
  let interruptions = 0, fewerErrors = 0, qualityPreserved = true;
  for (const row of observations) {
    requireData(pending.delete(row.id));
    for (const sample of [row.off, row.on]) {
      requireData(sample.machine === machine && sample.build === build && sample.workload === row.id
        && Array.isArray(sample.browseMs) && sample.browseMs.length > 0
        && sample.browseMs.every(x => Number.isFinite(x) && x > 0)
        && [sample.stalls, sample.crashes, sample.oom].every(x => Number.isSafeInteger(x) && x >= 0));
    }
    requireData(row.off.browseMs.length === row.on.browseMs.length);
    off.push(...row.off.browseMs);
    on.push(...row.on.browseMs);
    interruptions += Math.max(0, row.on.stalls - row.off.stalls) + row.on.crashes + row.on.oom;
    for (const arm of [row.manual, row.assisted, ...(task === 'draft' ? [row.all] : [])]) {
      requireData(Number.isFinite(arm.ms) && arm.ms > 0 && [arm.incorrect, arm.missed, arm.wrongSaved]
        .every(x => Number.isSafeInteger(x) && x >= 0));
    }
    qualityPreserved &&= row.assisted.wrongSaved === 0 && row.assisted.missed <= row.manual.missed;
    saved.push(row.manual.ms - row.assisted.ms);
    if (task === 'draft') fewerErrors += row.all.incorrect - row.assisted.incorrect;
  }
  const offP95 = percentile(off, 0.95), onP95 = percentile(on, 0.95);
  return { task, pairs: cases.length, offP95, onP95, interruptions,
    withinBrowseLimit: onP95 * 10 <= offP95 * 11,
    medianMsSaved: percentile(saved, 0.5), qualityPreserved,
    fewerIncorrectToReview: task === 'draft' ? fewerErrors : null, qualified: false };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  console.log(JSON.stringify(compare(JSON.parse(readFileSync(process.argv[2], 'utf8'))), null, 2));
}
