// Isolated operator-supplied assets only. Hash in chunks to avoid keeping a
// second copy of the graph in the JavaScript process during session startup.
import { createHash } from 'node:crypto';
import { createReadStream, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { resolve } from 'node:path';

const graph = 'model_quint8_avx2.onnx';
const artifacts = {
  nli: {
    [graph]: '44391a5241a62e0083c1a8899a71e69a092b95aea5ba89e14062925468eceac7',
    'tokenizer.json': '82139106e603ee4e1d5bc99d056ccbed5a92bc24848b1b5a7137c26e00d0dbf6',
    'tokenizer_config.json': 'e06f5c3c435fc0255b08b5574cd574eec685390f60c85b27f83d785eb8ecaaa1'
  },
  rank: {
    [graph]: 'c80a8b34256ea453093d612e3ac48d3d965a0c0a48c7906709af8b8e28461bf9',
    'tokenizer.json': 'd241a60d5e8f04cc1b2b3e9ef7a4921b27bf526d9f6050ab90f9267a1f9e5c66',
    'tokenizer_config.json': 'a5c2e5a7b1a29a0702cd28c08a399b5ecc110c263009d17f7e3b415f25905fd8'
  }
};

function memoryCheck() {
  if (process.resourceUsage().maxRSS > 256 * 1024) throw new Error('Cross-encoder exceeded 256 MiB');
}

export async function openPair(task, directory, signal) {
  signal?.throwIfAborted();
  if (!directory || !['draft', 'question'].includes(task)) throw new Error('Missing cross-encoder task or folder');
  const kind = task === 'draft' ? 'nli' : 'rank';
  const file = name => resolve(directory, kind, name);
  let bytes = 0;
  for (const [name, expected] of Object.entries(artifacts[kind])) {
    const hash = createHash('sha256');
    for await (const chunk of createReadStream(file(name), { signal })) {
      hash.update(chunk);
      bytes += chunk.length;
    }
    if (hash.digest('hex') !== expected) throw new Error('Cross-encoder artifact mismatch');
  }
  const require = createRequire(resolve(directory, 'package.json'));
  const ort = require('onnxruntime-node');
  if (ort.env.versions.node !== '1.24.3' ||
      JSON.parse(readFileSync(resolve(directory, 'node_modules/@huggingface/tokenizers/package.json'))).version !== '0.3.0') {
    throw new Error('Unexpected cross-encoder runtime');
  }
  const { Tokenizer } = require('@huggingface/tokenizers');
  const tokenizer = new Tokenizer(JSON.parse(readFileSync(file('tokenizer.json'))),
    JSON.parse(readFileSync(file('tokenizer_config.json'))));
  const session = await ort.InferenceSession.create(file(graph), {
    executionProviders: ['cpu'], intraOpNumThreads: 1, interOpNumThreads: 1, executionMode: 'sequential',
    enableCpuMemArena: false, enableMemPattern: false, graphOptimizationLevel: 'basic'
  });
  try {
    memoryCheck();
    signal?.throwIfAborted();
    if (!session.inputNames.includes('input_ids') || !session.outputNames.includes('logits')) {
      throw new Error('Unexpected pair model signature');
    }
  } catch (error) {
    await session.release();
    throw error;
  }
  return {
    bytes, release: () => session.release(),
    async score(left, right, cancel) {
      cancel?.throwIfAborted();
      const pair = tokenizer.encode(left, { text_pair: right, return_token_type_ids: true });
      const length = pair.ids.length;
      if (length > 512) throw new Error('Pair exceeds model limit');
      const inputs = { input_ids: pair.ids, attention_mask: pair.attention_mask, token_type_ids: pair.token_type_ids };
      const feeds = {};
      let logits;
      try {
        for (const name of session.inputNames) {
          if (inputs[name]?.length !== length) throw new Error('Unexpected token shape');
          feeds[name] = new ort.Tensor('int64', BigInt64Array.from(inputs[name], BigInt), [1, length]);
        }
        ({ logits } = await session.run(feeds));
        memoryCheck();
        cancel?.throwIfAborted();
        const values = logits.data;
        if (values.length !== (kind === 'nli' ? 3 : 1) || !values.every(Number.isFinite)) {
          throw new Error('Invalid pair scores');
        }
        if (kind === 'rank') return values[0];
        // The pinned NLI graph orders contradiction, entailment, neutral.
        return 1 / (1 + Math.exp(values[0] - values[1]) + Math.exp(values[2] - values[1]));
      } finally {
        logits?.dispose();
        for (const tensor of Object.values(feeds)) tensor.dispose();
      }
    }
  };
}
