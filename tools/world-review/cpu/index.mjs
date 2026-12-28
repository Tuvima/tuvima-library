// Offline controls only. Scope names are constants of the synthetic fixture,
// not authentication or production permission checks.
import { grounded, resolve } from './frames.mjs';
import { draft, explicit, matchesPhrase } from './draft.mjs';
import { train } from './classifier.mjs';
import { lookup } from './retrieve.mjs';

const positive = value => typeof value === 'string' && /^[1-9]\d{0,9}$/.test(value);

export function permits(task, s) {
  if (!s || s.edition !== 'E1' || !positive(s.progress) || +s.progress < 20 || +s.progress > 100) return false;
  if (task === 'draft') return s.asset === 'A1' && s.hash === 'H1' && s.continuity === 'C1'
    && s.locked === 'no' && positive(s.revision) && positive(s.expires) && +s.expires > 100
    && ['display', 'public', 'external', 'retain'].every(k => s[k] === 'yes');
  return task === 'question' && s.profile === 'P1' && s.device === 'D1' && s.guide === 'G1'
    && s.work === 'W1' && s.session === 'S1' && s.private === 'no'
    && positive(s.citationExpires) && +s.citationExpires > 100
    && ['approved', 'share', 'access'].every(k => s[k] === 'yes');
}

export function create(method) {
  if (!['rules', 'classifier', 'retrieval', 'grounded', 'directed'].includes(method)) throw new Error('Unknown method');
  const model = method === 'classifier' ? train() : null;
  const accepts = method === 'grounded' ? grounded : s => matchesPhrase(s, model?.classify ?? explicit);
  const task = ['retrieval', 'directed'].includes(method) ? 'question' : 'draft';
  return {
    task,
    modelBytes: model?.bytes ?? 0,
    evaluate(example, signal) {
      signal?.throwIfAborted();
      if (!permits(task, example?.scope)) return null;
      const result = task === 'draft'
        ? draft(example.input, accepts, signal)
        : lookup(example.input, signal, method === 'directed' ? resolve : null);
      signal?.throwIfAborted();
      return result;
    }
  };
}
