// Optional offline comparison. No downloader, automatic cache lookup, GPU or
// provider fallback. The operator supplies an isolated local dependency folder.
import { readFileSync } from 'node:fs';
import { resolve as path } from 'node:path';
import { createRequire } from 'node:module';
import { createHash } from 'node:crypto';
import { expanded } from './lessons.mjs';
import { permits } from './index.mjs';
import { checkPacket, draft } from './draft.mjs';
import { checkProjection } from './retrieve.mjs';
import { statement, query, choose } from './semantic.mjs';

const dimensions = 384;
const graph = 'model_quint8_avx2.onnx';
const files = new Map([
  [graph, 'b941bf19f1f1283680f449fa6a7336bb5600bdcd5f84d10ddc5cd72218a0fd21'],
  ['tokenizer.json', 'be50c3628f2bf5bb5e3a7f17b1f74611b2561a3a27eeab05e5aa30f411572037'],
  ['tokenizer_config.json', 'acb92769e8195aabd29b7b2137a9e6d6e25c476a4f15aa4355c233426c61576b']
]);

function verified(dir, file) {
  const data = readFileSync(path(dir, file));
  if (createHash('sha256').update(data).digest('hex') !== files.get(file)) throw new Error('Encoder artifact mismatch');
  return data;
}

function normalize(vector) {
  let sum = 0;
  for (const n of vector) sum += n * n;
  if (!Number.isFinite(sum) || sum <= 0) throw new Error('Invalid embedding');
  const norm = Math.sqrt(sum);
  for (let i = 0; i < dimensions; i++) vector[i] /= norm;
  return vector;
}

async function open(dir) {
  if (!dir) throw new Error('Missing isolated MiniLM directory');
  const model = verified(dir, graph);
  const vocab = verified(dir, 'tokenizer.json'), config = verified(dir, 'tokenizer_config.json');
  const require = createRequire(path(dir, 'package.json'));
  const ort = require('onnxruntime-node');
  const { Tokenizer } = require('@huggingface/tokenizers');
  if (ort.env.versions.node !== '1.24.3'
      || JSON.parse(readFileSync(path(dir, 'node_modules/@huggingface/tokenizers/package.json'))).version !== '0.3.0') {
    throw new Error('Unexpected runtime version');
  }
  const tokenizer = new Tokenizer(JSON.parse(vocab), JSON.parse(config));
  const session = await ort.InferenceSession.create(model, {
    executionProviders: ['cpu'], intraOpNumThreads: 1, interOpNumThreads: 1,
    executionMode: 'sequential', enableCpuMemArena: false, enableMemPattern: false
  });
  return {
    bytes: model.length + vocab.length + config.length,
    release: () => session.release(),
    async embed(text) {
      // Fixed names mark the endpoints. Only one unpadded sequence at a time.
      const sentence = text.replaceAll('@', 'Alex').replaceAll('#', 'Robin');
      const { ids } = tokenizer.encode(sentence);
      if (ids.length > 256) return null;
      const tensor = values => new ort.Tensor('int64', BigInt64Array.from(values, BigInt), [1, ids.length]);
      const feeds = { input_ids: tensor(ids), attention_mask: tensor(ids.map(() => 1)), token_type_ids: tensor(ids.map(() => 0)) };
      const { last_hidden_state: state } = await session.run(feeds);
      try {
        if (state.data.length !== dimensions * ids.length) throw new Error('Unexpected encoder shape');
        const v = new Float32Array(dimensions);
        for (let i = 0; i < state.data.length; i++) v[i % dimensions] += state.data[i] / ids.length;
        return normalize(v);
      } finally {
        state.dispose();
        for (const input of Object.values(feeds)) input.dispose();
      }
    }
  };
}

function similarity(a, b) {
  let dot = 0;
  for (let k = 0; k < dimensions; k++) dot += a[k] * b[k];
  return dot;
}

// Center the examples to reduce the effect of repeated placeholder names.
// Each direction contributes only its closest paraphrase to the ranking.
export async function trainIndex(task, encoder, signal) {
  const mean = new Float32Array(dimensions);
  const rows = [];
  const lessons = expanded(task);
  for (const [label, text] of lessons) {
    signal?.throwIfAborted();
    const vector = await encoder.embed(text);
    if (!vector) throw new Error('Training input exceeds encoder limit');
    for (let k = 0; k < dimensions; k++) mean[k] += vector[k] / lessons.length;
    rows.push({ label, vector });
  }
  function center(vector) {
    for (let k = 0; k < dimensions; k++) vector[k] -= mean[k];
    return normalize(vector);
  }
  for (const row of rows) center(row.vector);
  return {
    bytes: encoder.bytes + (rows.length + 1) * mean.byteLength + Buffer.byteLength(JSON.stringify(rows.map(r => r.label))),
    async predict(text, signal) {
      signal?.throwIfAborted();
      const vector = await encoder.embed(text);
      signal?.throwIfAborted();
      if (!vector) return 'none';
      center(vector);
      const scores = new Map();
      for (const row of rows) {
        const score = similarity(vector, row.vector);
        if (score > (scores.get(row.label) ?? -1)) scores.set(row.label, score);
      }
      const [best, second] = [...scores].sort((a, b) => b[1] - a[1]);
      return best && best[1] >= 0.55 && best[1] - (second?.[1] ?? -1) >= 0.07 ? best[0] : 'none';
    }
  };
}

export function selector(task, model) {
  if (!['draft', 'question'].includes(task)) throw new Error('Invalid MiniLM task');
  return {
    task, modelBytes: model.bytes,
    async evaluate(example, signal) {
      signal?.throwIfAborted();
      if (!permits(task, example?.scope)) return null;
      const input = example.input;
      if (task === 'draft') {
        checkPacket(input, signal);
        const accepted = new Set();
        for (const source of input.sources) {
          const row = statement(source);
          if (row && await model.predict(row.input, signal) === row.label) accepted.add(source);
          signal?.throwIfAborted();
        }
        return draft(input, source => accepted.has(source), signal);
      }
      checkProjection(input, signal);
      const text = query(input.question, input.facts);
      if (!text) return { reference: 'none' };
      const prediction = await model.predict(text, signal);
      signal?.throwIfAborted();
      const reference = choose({ predict: () => prediction }, input.question, input.facts);
      return { reference: reference ?? 'none' };
    }
  };
}

export async function miniLM(method, dir, signal) {
  if (!['minilm-draft', 'minilm-question'].includes(method)) throw new Error('Invalid MiniLM method');
  signal?.throwIfAborted();
  const task = method.slice(7);
  const encoder = await open(dir);
  try {
    const model = await trainIndex(task, encoder, signal);
    return { ...selector(task, model), release: encoder.release };
  } catch (error) {
    await encoder.release();
    throw error;
  }
}
