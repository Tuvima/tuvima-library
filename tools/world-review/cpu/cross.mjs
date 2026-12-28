// Offline only. NLI checks a supplied statement against one proposed fact.
// Ranking scores one question and one visible reference at a time.
import { openPair } from './cross-runtime.mjs';
import { permits } from './index.mjs';
import { fit } from './encoder.mjs';
import { checkPacket, draft } from './draft.mjs';
import { checkProjection } from './retrieve.mjs';
import { statement, query } from './semantic.mjs';
import { labels } from './lessons.mjs';
import { validName } from './frames.mjs';

// A declarative claim and a question that asks for the missing endpoint.
// These templates express only the supplied directed relation.
const phrases = new Map([
  ['Protects', ['protects', 'Who does @ protect?', 'Who protects @?']],
  ['WatchesOver', ['watches over', 'What place does @ watch over?', 'Who watches over @?']],
  ['LivesIn', ['lives in', 'Where does @ live?', 'Who lives in @?']],
  ['Member', ['is a member of', 'Which group does @ belong to?', 'Who is a member of @?']],
  ['Species', ['belongs to the species', 'What species is @?', 'Which individual belongs to the species @?']],
  ['Parent', ['is a parent of', 'Who is the child of @?', 'Who is the parent of @?']],
  ['Sibling', ['is a sibling of', 'Who is the sibling of @?']],
  ['Partner', ['is the partner of', 'Who is the partner of @?']],
  ['Uses', ['uses', 'What does @ use?', 'Who uses @?']],
  ['Depicts', ['depicts', 'Who does @ depict?', 'What depicts @?']],
  ['Participates', ['participates in', 'Which event does @ participate in?', 'Who participates in @?']],
  ['TakesPlace', ['takes place at', 'Where does @ take place?', 'What event takes place at @?']],
  ['crew', ['is a crew member of', 'Which ship does @ serve aboard?', 'Who is on the crew of @?']],
  ['captain', ['captains', 'Which vessel does @ command?', 'Who is the captain of @?']]
]);
for (const id of ['chief_engineer', 'engineer', 'medic', 'executive_officer', 'pilot']) {
  const role = id.replaceAll('_', ' ');
  phrases.set(id, ['is the ' + role + ' aboard', 'Which vessel does @ serve on as ' + role + '?',
    'Who is the ' + role + ' aboard @?']);
}

function claim(id, subject, target) {
  return subject + ' ' + phrases.get(id)[0] + ' ' + target + '.';
}

export function reference(text) {
  const parts = text.split(' · ');
  const focus = parts[0], other = parts.at(-1);
  if (!validName(focus) || !validName(other)) return;
  const label = parts.slice(1, -1).join(' · ');
  for (const [id, directions] of labels) {
    const side = directions.indexOf(label);
    if (side < 0) continue;
    const prompt = phrases.get(id)[1 + side].replace('@', focus);
    const fact = side ? claim(id, other, focus) : claim(id, focus, other);
    return { focus, label, text: prompt + ' ' + fact };
  }
}

export function pairSelector(task, runtime, direction) {
  if (!['draft', 'question'].includes(task)) throw new Error('Invalid cross-encoder task');
  return {
    task, modelBytes: runtime.bytes + direction.bytes,
    async evaluate(example, signal) {
      signal?.throwIfAborted();
      if (!permits(task, example?.scope)) return null;
      const input = example.input;
      if (task === 'draft') {
        checkPacket(input, signal);
        const accepted = new Set();
        for (const source of input.sources) {
          const row = statement(source);
          if (!row) continue;
          if (/\b(meets?|met|saw|greets?|asks?|knows?|visits?|speaks? with|talks? to) (?:the |a )?\w+ (of|aboard)\b/i.test(row.input)) continue;
          const id = source.relation === 'Crew' ? source.role : source.relation;
          const predicted = direction.predict(row.input);
          if (predicted !== 'none' && predicted !== row.label) continue;
          const hypothesis = claim(id, source.from, source.to);
          const score = await runtime.score(source.statement, hypothesis, signal);
          signal?.throwIfAborted();
          if (score >= (source.relation === 'Crew' ? 0.95 : 0.90)) accepted.add(source);
        }
        return draft(input, source => accepted.has(source), signal);
      }
      checkProjection(input, signal);
      const none = { reference: 'none' };
      const masked = query(input.question, input.facts);
      if (!masked) return none;
      const candidates = input.facts.map(f => reference(f.text));
      if (candidates.some(c => !c || c.focus !== candidates[0].focus)) return none;
      const ranked = [];
      for (const [i, candidate] of candidates.entries()) {
        const score = await runtime.score(input.question, candidate.text, signal);
        signal?.throwIfAborted();
        ranked.push({ score, label: candidate.label, handle: input.facts[i].handle });
      }
      ranked.sort((a, b) => b.score - a.score);
      const [best, second] = ranked;
      if (best.score < 3 || (second && best.score - second.score < 1.5)) return none;
      if (ranked.some(r => r !== best && r.label === best.label)) return none;
      // The verifier can veto the winner. It cannot promote another reference.
      const predicted = direction.predict(masked);
      if (predicted !== 'none' && predicted !== best.label) return none;
      return { reference: best.handle };
    }
  };
}

export async function crossEncoder(method, directory, signal) {
  if (!['cross-draft', 'cross-question'].includes(method)) throw new Error('Invalid cross-encoder method');
  signal?.throwIfAborted();
  const task = method.slice(6);
  const direction = fit(task, true);
  const runtime = await openPair(task, directory, signal);
  return { ...pairSelector(task, runtime, direction), release: runtime.release };
}
