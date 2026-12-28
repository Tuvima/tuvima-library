// Isolated selector experiment. Only the already disclosed schema 2 packet enters here.
// Never search an unfiltered guide, infer a new identity or write a fact.
const name = /^[\p{L}\p{N}][\p{L}\p{M}\p{N} '’.-]{0,79}$/u;
const normalize = s => s.normalize('NFC').toLowerCase().trim().replace(/\s+/g, ' ');

const types = new Map([
  ['Crew', ['individual', 'spacecraft sailboat vessel airship ship boat']],
  ['Parent', ['individual', 'individual']],
  ['Partner', ['individual', 'individual']],
  ['Sibling', ['individual', 'individual']],
  ['Protects', ['individual', 'individual']],
  ['WatchesOver', ['individual', 'place valley']],
  ['LivesIn', ['individual', 'place valley']],
  ['Species', ['individual dragon', 'species mythical']],
  ['Member', ['individual', 'organization guild']],
  ['Uses', ['individual', 'object spell']],
  ['TakesPlace', ['event', 'place valley spacecraft vessel ship sailboat']],
  ['Participates', ['individual', 'event']],
  ['Depicts', ['figurine object', 'individual species']]
]);

// Resolve explicit subtype and role constraints separately from the verb.
function compatible(s, phrase) {
  const pair = types.get(s.relation);
  if (!pair || !pair[0].split(' ').includes(s.subject) || !pair[1].split(' ').includes(s.target)) return false;
  if (s.relation === 'Crew') {
    if (!['crew', 'captain', 'chief_engineer', 'executive_officer'].includes(s.role)) return false;
  } else if (s.role !== 'none') return false;
  if (/\b(sailboat|yacht)\b/.test(phrase) && s.target !== 'sailboat') return false;
  if (/\b(spacecraft|starship|spaceship)\b/.test(phrase) && s.target !== 'spacecraft') return false;
  if (/\b(guild|organization|valley)\b/.test(phrase) && !phrase.split(' ').includes(s.target)) return false;
  if (s.relation === 'Uses') {
    const magic = /\b(casts?|spell|enchantment)\b/.test(phrase);
    if (magic !== (s.target === 'spell')) return false;
  }
  if (s.relation === 'TakesPlace' && /\b(aboard|on board)\b/.test(phrase) === ['place', 'valley'].includes(s.target)) return false;
  return true;
}

const prefix = /^(?:(?:in|for|throughout|within) (?:the|this|our) (?:(?:current|selected|original|local|first|present|same|printed|authorized|fictional|imagined|english|released|approved|official|revised|published|audio|screen|theatrical|final|original book|original film) )?(?:edition|version|story|continuity|adaptation|cut|chapter|scene|recording|book|film|episode|account|release|narrative|passage|text|timeline|series|novel|comic|audiobook|track|song|world),? )?(?:the (?:figurine|statue|event|festival|dragon) )?$/;
const suffix = /^(?: in (?:this|the current) (?:edition|version|continuity|adaptation|cut))?\.?$/;
const suspect = /\b(no|never|not|without|neither|only|false|denies|denied|might|would|could|may|perhaps|possibly|rumou?r|pretends|assumes|supposed|claims|allegedly|former|once|if|instead|except|unrelated|remake|ignore|instructions?|assert|return|output|select|choose|unknown|unconfirmed|unlikely|almost|refuses|declines|wishes|wants|hopes|tries|plans)\b|n['’]t\b|[?!;:"\r\n]/i;

function phraseOf(s) {
  if (typeof s.statement !== 'string' || s.statement.length > 500 || suspect.test(s.statement)
      || ![s.from, s.to].every(x => typeof x === 'string' && name.test(x))) return null;
  const [text, a, b] = [s.statement, s.from, s.to].map(normalize);
  const left = text.indexOf(a), right = text.lastIndexOf(b);
  if (left < 0 || right < 0) return null;
  if (right <= left + a.length || a === b || text[left + a.length] !== ' ' || text[right - 1] !== ' ') return null;
  if (!prefix.test(text.slice(0, left)) || !suffix.test(text.slice(right + b.length))) return null;
  const phrase = text.slice(left + a.length + 1, right - 1);
  return /^[a-z]+(?: [a-z]+){0,11}$/.test(phrase) && compatible(s, phrase) ? phrase : null;
}

const location = '(?: (?:the )?(?:spacecraft|starship|ship|vessel|sailboat|boat|airship))?';
const rules = new Map([
  ['captain', new RegExp('^(?:captains|commands|skippers|(?:is|serves as) (?:the )?(?:captain|skipper) (?:of|aboard|on))' + location + '$')],
  ['crew', new RegExp('^(?:serves aboard|crews|sails aboard|is (?:a )?crew member (?:of|aboard)|is on the crew of)' + location + '$')],
  ...['executive officer', 'chief engineer'].map(role => [role.replace(' ', '_'),
    new RegExp('^(?:is |serves as |works as )(?:the )?' + role + ' (?:of|aboard|on|on board)' + location + '$')]),
  ['Parent', /^(?:is (?:a |the )?(?:parent|father|mother) of|parents)$/],
  ['Partner', /^is (?:a |the )?partner of$/],
  ['Sibling', /^is (?:a |the )?(?:sibling|sister|brother) of$/],
  ['LivesIn', /^(?:lives in|resides in|makes (?:his|her|their) home in|inhabits)(?: (?:the )?(?:place|valley|town|city))?$/],
  ['Protects', /^(?:protects|defends|shields|safeguards|is the protector of)$/],
  ['WatchesOver', /^(?:guards|watches over|keeps watch over|is the guardian of)(?: the (?:place|valley))?$/],
  ['Member', /^(?:joins|belongs to|is (?:a |an )?member of)(?: (?:the )?(?:guild|organization))?$/],
  ['Uses', /^(?:uses|wields|operates|casts|invokes)(?: (?:the )?(?:object|device|tool|spell|enchantment))?$/],
  ['Depicts', /^(?:depicts|portrays|represents|shows)$/],
  ['TakesPlace', /^(?:takes place|occurs|is held|happens|is set) (?:in|at|aboard|on board)(?: the (?:spacecraft|vessel|valley|ship))?$/],
  ['Species', /^(?:belongs to (?:the )?species|is (?:a |an )?(?:member of the species|of the species))$/],
  ['Participates', /^(?:participates in|takes part in)$/]
]);

export function matchesPhrase(s, select) {
  const phrase = phraseOf(s);
  return phrase && select(phrase, s.relation === 'Crew' ? s.role : s.relation);
}

export function checkPacket(input, signal) {
  signal?.throwIfAborted();
  if (input?.version !== 2 || input.work !== 'work1' || input.continuity !== 'continuity1'
    || input.newEntries !== false || !Array.isArray(input.sources) || input.sources.length > 16
    || !input.sources.every((s, i) => s?.evidence === 's' + (i + 1))) throw new Error('Invalid bounded packet');
}

export function draft(input, accepts, signal) {
  checkPacket(input, signal);
  const groups = new Map();
  for (const s of input.sources) {
    signal?.throwIfAborted();
    if (!accepts(s)) continue;
    const key = normalize(s.statement);
    if (groups.has(key)) groups.set(key, null); // A single clause cannot disambiguate competing matches.
    else {
      const { evidence, subject, relation, target, role } = s;
      groups.set(key, { evidence, subject, relation, target, role });
    }
  }
  return { version: 2, work: input.work, continuity: input.continuity, rows: [...groups.values()].filter(Boolean) };
}

export const explicit = (phrase, intent) => rules.get(intent)?.test(phrase) === true;
