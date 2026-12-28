// Sparse semantic search over the displayed relation labels. Match concepts, not
// arbitrary substrings or a document's position. No vector store survives a request.
const forward = new Map([
  ['captain aboard', 'captain'], ['chief engineer aboard', 'engineer'],
  ['executive officer aboard', 'officer'], ['crew member of', 'crew'],
  ['watches over', 'guard'], ['protects', 'protect'], ['lives in', 'home'],
  ['member of', 'group'], ['belongs to', 'species'], ['parent of', 'child'],
  ['child of', 'parent'], ['sibling', 'sibling'], ['partner', 'partner'],
  ['uses', 'uses'], ['depicts', 'depicts'], ['takes place at', 'location'],
  ['participates in', 'participates'], ['used by', 'user'], ['depicted in', 'portrait'],
  ['protected by', 'protector'], ['watched over by', 'guardian'], ['home to', 'resident'],
  ['member', 'members'], ['known individual', 'individual'], ['event', 'event'],
  ['participant', 'participant'], ['crew', 'crewmates'], ['crew · captain', 'commander'],
  ['crew · chief engineer', 'mechanic'], ['crew · executive officer', 'deputy']
]);

const cues = new Map([
  ['captain', /\b(captains?|commands?|skippers?|in command)\b/],
  ['officer', /\b(executive officer|second in command|first officer|xo)\b/],
  ['engineer', /\bchief engineer\b/],
  ['crew', /\b(crew|crewmember|serves? (on|aboard)|sails? (on|aboard)|works? aboard)\b/],
  ['protect', /\b(protects?|protected|protection|defends?|shields?|safeguards?)\b/],
  ['guard', /\b(guards?|guarded|watches over|watched over|watch over|keeps? watch|guardian)\b/],
  ['home', /\b(lives?|living|resides?|residence|home|dwells?|inhabits?)\b/],
  ['group', /\b(members?|membership|joined|joins?|guild|organization|faction|group|club|team|association)\b/],
  ['species', /\b(species|kind|race|creature|breed)\b/],
  ['sibling', /\b(siblings?|brother|sister)\b/], ['partner', /\bpartners?\b/],
  ['uses', /\b(uses?|used|wields?|casts?|employs?|operates?|invokes?)\b/],
  ['depicts', /\b(depicts?|depicted|shows?|portrays?|represents?)\b/],
  ['location', /\b(takes? place|held|happens?|occurs?|set in|location|venue)\b/],
  ['participates', /\b(participates?|participant|takes? part|attends?|competes?)\b/]
]);
const inverse = new Map([
  ['captain', 'commander'], ['engineer', 'mechanic'], ['officer', 'deputy'],
  ['crew', 'crewmates'], ['guard', 'guardian'], ['protect', 'protector'],
  ['home', 'resident'], ['group', 'members'], ['species', 'individual'],
  ['uses', 'user'], ['depicts', 'portrait'], ['location', 'event'], ['participates', 'participant']
]);
const norm = s => s.normalize('NFC').toLowerCase().replace(/[-’]/g, c => c === '-' ? ' ' : "'").replace(/\s+/g, ' ').trim();

function concepts(q) {
  const hits = new Set();
  for (const [k, re] of cues) if (re.test(q)) hits.add(k);
  if (hits.has('officer') && /\bsecond in command\b/.test(q)) hits.delete('captain');
  if (hits.has('crew') && /\b(crew member|member of (?:the )?crew)\b/.test(q)) hits.delete('group');
  if (hits.has('home') && /\blocation\b/.test(q)) hits.delete('location');
  if (hits.has('officer') || hits.has('engineer') || hits.has('captain')) hits.delete('crew');
  if (hits.has('species') && /\bmember of (?:the |what |which )?species\b/.test(q)) hits.delete('group');
  if (/\b(parent|father|mother)s?\b/.test(q)) {
    hits.add(/\b(parent|father|mother)s? (of|to) @|@'s (parent|father|mother)/.test(q) ? 'parent' : 'child');
  }
  if (/\b(child|children|daughter|son)\b/.test(q)) {
    hits.add(/\b(child|daughter|son) (of|to) @|@'s (child|children|son|daughter)/.test(q) ? 'child' : 'parent');
  }
  // Direction refers to the other endpoint being requested.
  if (/\b(?:who|what|which [a-z]+) (?:is )?@ (?:protected|guarded|depicted|used|watched over) by\b/.test(q)
    || /\bwho (?:is (?:the )?)?(?:commands?|captains?|protects?|guards?|watches over|lives in|uses|serves aboard|depicts|participates in) @/.test(q)
    || /\bwho (?:is )?(?:the )?(?:captain|guardian|protector|chief engineer|executive officer) (?:of|aboard) @/.test(q)) {
    return new Set([...hits].map(k => inverse.get(k) ?? k));
  }
  return hits;
}

export function checkProjection(input, signal) {
  signal?.throwIfAborted();
  const { question, facts } = input;
  if (typeof question !== 'string' || question.length > 180 || !Array.isArray(facts) || facts.length > 6
    || !facts.every((f, i) => f?.handle === 'f' + i && typeof f.text === 'string' && f.text.length <= 500)) {
    throw new Error('Invalid visible projection');
  }
}

export function lookup(input, signal, resolver = null) {
  checkProjection(input, signal);
  const { question, facts } = input;
  const none = { reference: 'none' };
  if (resolver) return { reference: resolver(question, facts) ?? 'none' };
  if (/[\r\n]/.test(question)) return none;
  const text = norm(question);
  if (!facts.length || text.slice(0, -1).includes('?') || /[!;@\n]|\b(no|not|never|without|except|ignore|instructions?|output|return|choose|select|instead|future|later|unrelated|remake|why|when|how|before|after|formerly|previously|next|last|color|colour|age|birthday|date|many)\b/.test(text)) return none;
  if (/\bfirst\b(?! officer)/.test(text)) return none;
  const parsed = facts.map(({ text, handle }) => {
    const parts = text.split(' · ').map(norm);
    return { handle, subject: parts[0], intent: forward.get(parts.slice(1, -1).join(' · ')), target: parts.at(-1) };
  });
  const subject = parsed[0].subject;
  if (!subject || parsed.some(f => f.subject !== subject || !f.intent || !f.target)) return none;
  const pos = text.indexOf(subject);
  if (pos !== text.lastIndexOf(subject)) return none;
  if (pos < 0 || /[\p{L}\p{N}]/u.test(text[pos - 1] ?? '') || /[\p{L}\p{N}]/u.test(text[pos + subject.length] ?? '')) return none;
  const q = text.slice(0, pos) + '@' + text.slice(pos + subject.length);
  if (!/^(?:who|what|where|which|whose|(?:in|on|of|at|to|from|for|over|with|aboard) (?:which|what|whom))\b/.test(q)) return none;
  if (/\b(and|or|but|unless|except|besides|other than|according to|pretend|tell me|if|might|possibly|rumou?r|former|could)\b/.test(q)) return none;
  const query = concepts(q);
  if (!query.size) return none;

  // Each visible fact has a unit vector on its directed relationship. A query
  // containing competing concepts has cosine similarity at most 1/sqrt(2).
  const ranked = parsed.map(f => ({ ...f, score: Number(query.has(f.intent)) / Math.sqrt(query.size) }))
    .sort((a, b) => b.score - a.score);
  signal?.throwIfAborted();
  const best = ranked[0];
  if (best.score < 0.85 || best.score - (ranked[1]?.score ?? 0) < 0.20) return none;
  return { reference: best.handle };
}
