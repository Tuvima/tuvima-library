// Compares TV web speed reports with the budget (spec tv-speed-and-remote-navigation, D2 and WP1).
//
// On each TV or simulator open the app with ?perf=1 (it stays on in that browser until ?perf=0), use it as a person would
// (let Home draw, move the focus around, open a title twice, start something), then copy the report the app keeps:
//   localStorage['tuvima.tv.perf.report']      (the TV's web inspector, or the "[tv-perf]" lines in its console)
// into a .json file, one file per device. Then:
//   node clients/tv-web/tools/measure.mjs samsung-q60.json lg-c1.json
// It prints one table per report (the platform comes from the report) and exits 1 if any number is over its budget.
// A report with a number never measured shows it as "missing" and exits 2 (incomplete) when nothing failed.
//   node clients/tv-web/tools/measure.mjs --budget      prints the budget and exits
import { createRequire } from 'node:module';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const require = createRequire(import.meta.url);
globalThis.window = globalThis;
require(path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'perf.js'));
const perf = globalThis.TV.perf;

const LABELS = {
  firstUsableHome: 'First usable Home',
  focusMove: 'Focus move',
  titleOpenWarm: 'Title page (opened before)',
  playbackStart: 'Playback start'
};

const args = process.argv.slice(2);
if (args.includes('--budget')) {
  for (const [name, ms] of Object.entries(perf.BUDGET)) { console.log(`${LABELS[name].padEnd(28)} ${ms} ms`); }
  process.exit(0);
}
if (!args.length) {
  console.error('Usage: node measure.mjs <report.json> [more reports...]   or   node measure.mjs --budget');
  process.exit(64);
}

let worst = 0; // 0 pass, 2 incomplete, 1 fail
for (const file of args) {
  const report = JSON.parse(readFileSync(file, 'utf8'));
  const result = perf.evaluate(report);
  const platform = report.platform || 'unknown';
  console.log(`\n${platform}  (${file})`);
  console.log(`${'Number'.padEnd(28)} ${'Budget'.padStart(8)} ${'p95'.padStart(8)} ${'Samples'.padStart(8)}  Result`);
  for (const row of result.rows) {
    const value = row.valueMs === null ? '-' : `${row.valueMs} ms`;
    console.log(`${LABELS[row.metric].padEnd(28)} ${(row.budgetMs + ' ms').padStart(8)} ${value.padStart(8)} ${String(row.count).padStart(8)}  ${row.status === 'fail' ? 'FAIL' : row.status}`);
  }
  const cold = report.metrics && report.metrics.titleOpenCold;
  if (cold && cold.count) { console.log(`${'Title page (first open)'.padEnd(28)} ${'-'.padStart(8)} ${(cold.p95 + ' ms').padStart(8)} ${String(cold.count).padStart(8)}  (not in the budget)`); }
  console.log(`Overall: ${result.overall}`);
  if (result.overall === 'fail') { worst = 1; } else if (result.overall === 'incomplete' && worst === 0) { worst = 2; }
}
process.exit(worst);
