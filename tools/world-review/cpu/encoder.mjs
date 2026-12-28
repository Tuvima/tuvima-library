// A small supervised embedding model per task. Each example pulls the
// pooled text vector toward one directed relation and away from the others.
import { examples, expanded } from './lessons.mjs';

const filler = new Set('a an the is are was were be been his her their its our this that as named called'.split(' '));
function features(text) {
  const words = (text.toLowerCase().replace(/[’']s\b/g, ' poss ').match(/[a-z]+|[@#]/g) ?? [])
    .filter(w => !filler.has(w));
  const result = [];
  let prev = '', slot = 0;
  for (const w of words) {
    if (prev) result.push(prev + ':' + w);
    if (w === '@' || w === '#') slot++;
    else {
      result.push(w, slot + '/' + w);
      if (w.length > 4) result.push('~' + w.slice(0, 4));
    }
    prev = w;
  }
  return result;
}

function dot(matrix, start, vector) {
  const width = vector.length;
  let total = 0;
  for (let k = 0; k < width; k++) total += matrix[start + k] * vector[k];
  return total;
}

export function fit(task, extend = false) {
  if (task !== 'draft' && task !== 'question') throw new Error('Unknown training task');
  const width = extend ? 28 : 32;
  let seed = 67231;
  function random() {
    seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
    return seed / 4294967296;
  }
  const data = extend ? expanded(task) : examples(task);
  const labels = [...new Set(data.map(([label]) => label))];
  const vocabulary = new Map();
  // Require at least one content word or stem seen for the winning class.
  // Otherwise common question words can yield confident out-of-domain guesses.
  const generic = new Set('who whose whom what which where name identify show tell me do does did has have by of to at from on in with for aboard as poss'.split(' '));
  for (const word of [...generic]) if (word.length > 4) generic.add('~' + word.slice(0, 4));
  const anchors = labels.map(() => new Set());
  const train = data.map(([label, text]) => {
    const ids = features(text).map(word => {
      if (!vocabulary.has(word)) vocabulary.set(word, vocabulary.size * width);
      if (/^[a-z~]/.test(word) && !word.includes(':') && !generic.has(word)) {
        anchors[labels.indexOf(label)].add(vocabulary.get(word));
      }
      return vocabulary.get(word);
    });
    return [labels.indexOf(label), ids];
  });

  const init = n => Float32Array.from({ length: n * width }, () => (random() - 0.5) * 0.25);
  const input = init(vocabulary.size), output = init(labels.length);
  const hidden = new Float32Array(width), gradient = new Float32Array(width);
  const scores = new Float32Array(labels.length);
  function encode(ids) {
    hidden.fill(0);
    for (const start of ids) {
      for (let k = 0; k < width; k++) hidden[k] += input[start + k];
    }
    const scale = 1 / Math.sqrt(ids.length);
    for (let k = 0; k < width; k++) hidden[k] = Math.tanh(hidden[k] * scale);
    for (let j = 0; j < labels.length; j++) scores[j] = dot(output, j * width, hidden);
    const peak = Math.max(...scores);
    let sum = 0;
    for (let j = 0; j < scores.length; j++) sum += scores[j] = Math.exp(scores[j] - peak);
    for (let j = 0; j < scores.length; j++) scores[j] /= sum;
    return scale;
  }

  for (let epoch = 0; epoch < 60; epoch++) {
    const rate = 0.22 / (1 + epoch / 40);
    for (let i = train.length - 1; i >= 0; i--) {
      const at = Math.floor(random() * (i + 1));
      [train[i], train[at]] = [train[at], train[i]];
      const [target, ids] = train[i];
      const scale = encode(ids);
      gradient.fill(0);
      for (let j = 0; j < scores.length; j++) {
        const step = rate * (Number(j === target) - scores[j]);
        for (let k = 0; k < width; k++) {
          const index = j * width + k;
          gradient[k] += output[index] * step;
          output[index] += hidden[k] * step;
        }
      }
      for (let k = 0; k < width; k++) gradient[k] *= scale * (1 - hidden[k] ** 2);
      for (const start of ids) {
        for (let k = 0; k < width; k++) input[start + k] += gradient[k];
      }
    }
  }

  return {
    bytes: input.byteLength + output.byteLength + Buffer.byteLength(JSON.stringify([labels, [...vocabulary], anchors.map(set => [...set])])),
    predict(text) {
      const ids = features(text).map(w => vocabulary.get(w)).filter(i => i !== undefined);
      if (ids.length < 3) return 'none';
      encode(ids);
      const peak = Math.max(...scores);
      const best = scores.indexOf(peak);
      if (!ids.some(id => anchors[best].has(id))) return 'none';
      const runner = scores.reduce((n, x, i) => i === best ? n : Math.max(n, x), 0);
      // A score is a selection heuristic, not a calibrated probability.
      return peak >= 0.62 && peak - runner >= 0.35 ? labels[best] : 'none';
    }
  };
}
