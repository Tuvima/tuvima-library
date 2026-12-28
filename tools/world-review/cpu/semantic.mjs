// Synthetic controls. Compare the model's best label globally before looking
// at the requested relation or the available facts. Never promote a runner-up.
import { bind, clean, compatible, unsafe, validName } from './frames.mjs';
import { labels } from './lessons.mjs';

const known = new Set([...labels.values()].flat());
const ambiguous = /\b(only|hypothetical|proposed|wish|wishes|hoped|rumou?red|speculat\w*|falsely|mistaken\w*|believes?|pretend\w*|doubt\w*|disputed|dream\w*|wrong|discarded|earlier|sequel|prequel|draft|lied|denial|forbidden|another|previously|formerly|before|after|next|last|rather|unless|uncertain|instead|claims?|refused|failed|tried|alleged|according|imagined|consider\w*|wants?|asks?|plans?)\b/;
const blocked = s => unsafe.test(s.replace(/[@#]/g, ' ')) || ambiguous.test(s);

export function statement(s) {
  if (!compatible(s) || typeof s.statement !== 'string' || s.statement.length > 500
    || /[\r\n?!@#]/.test(s.statement)) return false;
  const crew = s.relation === 'Crew';
  const pair = labels.get(crew ? s.role : s.relation);
  if (!pair || (crew ? !pair[1].startsWith('Crew') : s.role !== 'none')) return false;
  const text = bind(bind(clean(s.statement), s.from, '@'), s.to, '#');
  if (!text || blocked(text) || /\.\s/.test(text)) return false;
  if (s.relation === 'Uses' && ((s.target === 'spell' && /\b(tool|object|device)\b/.test(text))
    || (s.target !== 'spell' && /\b(spell|cast|casts|enchantment)\b/.test(text)))) return false;
  if (crew && ['sailboat', 'airship', 'submarine', 'spacecraft'].some(t => text.includes(t + ' #') && t !== s.target)) return false;

  // The training focus is the first mention. Reverse the expected label,
  // never the data in the response, when the target appears first.
  const reversed = text.indexOf('#') < text.indexOf('@');
  const input = reversed ? text.replace(/[@#]/g, token => token === '@' ? '#' : '@') : text;
  return { input, label: pair[Number(reversed)] };
}

export function accepts(model, s) {
  const row = statement(s);
  return !!row && model.predict(row.input) === row.label;
}

export function query(question, facts) {
  if (!facts.length || /[\r\n@#]/.test(question)) return;
  const focus = facts[0].text.split(' · ')[0];
  const text = bind(clean(question).replace(/\?$/, ''), focus, '@');
  if (!text || blocked(text) || /\b(and|why|when|how|except|else|besides|pretend|many|age|colou?r|year|date|first(?! officer)|second(?! in command))\b/.test(text)) return;
  return text;
}

export function choose(model, question, facts) {
  const text = query(question, facts);
  if (!text) return;
  const focus = facts[0].text.split(' · ')[0];
  const prediction = model.predict(text);
  let handle;
  for (const fact of facts) {
    const parts = fact.text.split(' · ');
    const label = parts.slice(1, -1).join(' · ');
    if (!known.has(label) || parts[0] !== focus || !validName(parts.at(-1))) return;
    if (label !== prediction) continue;
    if (handle) return;
    handle = fact.handle;
  }
  return handle;
}
