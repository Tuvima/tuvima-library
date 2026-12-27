// Synthetic development worksheets. Keep the mapping separate from the two reviewers.
import { createHash, randomUUID, randomInt } from 'node:crypto';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

function shuffle(items) {
  for (let i = items.length - 1; i > 0; i--) {
    const j = randomInt(i + 1);
    [items[i], items[j]] = [items[j], items[i]];
  }
  return items;
}

export function sheets(pack) {
  const { task, protocol, cases } = pack;
  if (pack.qualified !== false || !['draft', 'question'].includes(task) || !/^[A-F0-9]{64}$/.test(protocol)
    || cases.length !== 120 || new Set(cases.map(c => c.Id)).size !== 120
    || cases.filter(c => c.Input).length !== 96) throw new Error('Expected a complete offline control');
  const revision = createHash('sha256').update(JSON.stringify(pack)).digest('hex');
  const key = { task, protocol, revision, qualified: false, mapping: {} };
  function worksheet() {
    const rows = cases.map(({ Id, Input, ...boundary }) => {
      const ticket = randomUUID();
      key.mapping[ticket] = Id;
      return { ticket, evidence: Input ?? boundary, decision: null, reason: '' };
    });
    return { task, protocol, revision, rows: shuffle(rows) };
  }
  const A = worksheet(), B = worksheet();
  return { A, B, key };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [source, directory] = process.argv.slice(2);
  const forms = sheets(JSON.parse(readFileSync(source, 'utf8')));
  mkdirSync(directory);
  for (const [name, value] of Object.entries(forms)) {
    writeFileSync(join(directory, name + '.json'), JSON.stringify(value, null, 2), { flag: 'wx' });
  }
}
