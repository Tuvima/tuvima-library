// Shared, directed English relationship frames for two offline controls.
// Each label pair is in WorldConnections.Describe order. The last columns
// distinguish a verb's subject, a passive construction and an agent noun.
const frames = [
  ['Protects', 'protects', 'protected by', 'protects?|defends?|shields?|safeguards?|guards?|keeps? safe', 'protected|defended|shielded|safeguarded|guarded', 'protector|defender|guardian|bodyguard'],
  ['WatchesOver', 'watches over', 'watched over by', 'watches over|watch over|guards?|keeps? (?:a )?watch over|stands? guard over|looks? after|patrols?', 'watched over|guarded|patrolled', 'guardian|warden|guard'],
  ['LivesIn', 'lives in', 'home to', 'lives?|resides?|dwells?|settles?|inhabits?|makes? (?:a|her|his|their) home|calls? home', 'inhabited|occupied', 'resident|inhabitant'],
  ['Member', 'member of', 'member', 'joins?|joined|belongs? to|holds? membership in', '', 'member|part'],
  ['Species', 'belongs to', 'known individual', 'belongs? to', '', 'member|individual|example'],
  ['Parent', 'parent of', 'child of', 'parents?|fathered|mothered', 'parented', 'parent|father|mother|dad|mom|mum'],
  ['Sibling', 'sibling', 'sibling', '', '', 'sibling|brother|sister'],
  ['Partner', 'partner', 'partner', 'partners? with', 'partnered with', 'partner|spouse|husband|wife'],
  ['Uses', 'uses', 'used by', 'uses?|used|employs?|wields?|operates?|handles?|casts?|invokes?|activates?|makes? use of', 'used|employed|wielded|operated|cast|invoked|activated', 'user|wielder|operator|caster'],
  ['Depicts', 'depicts', 'depicted in', 'depicts?|portrays?|shows?|represents?|pictures?|illustrates?|features?', 'depicted|portrayed|shown|represented|pictured|illustrated|featured', 'depiction|portrait|representation'],
  ['Participates', 'participates in', 'participant', 'participates? in|takes? part in|took part in|joins? in|competes? in|attends?|enters?', 'attended', 'participant|competitor|entrant'],
  ['TakesPlace', 'takes place at', 'event', 'takes? place|took place|occurs?|happens?|unfolds?|is held|was held|is set', '', 'event'],
  ['crew', 'crew member of', 'crew', 'crews?|serves?|works?|sails?', 'crewed', 'crew member|crewmember|member of the crew|crew'],
  ['captain', 'captain aboard', 'crew · captain', 'captains?|commands?|skippers?|is in command of', 'captained|commanded|skippered', 'captain|commander|skipper'],
  ['pilot', 'pilot aboard', 'crew · pilot', 'pilots?|flies|fly', 'piloted|flown', 'pilot'],
  ['chief_engineer', 'chief engineer aboard', 'crew · chief engineer', '', '', 'chief engineer|head engineer'],
  ['engineer', 'engineer aboard', 'crew · engineer', '', '', 'engineer'],
  ['medic', 'medic aboard', 'crew · medic', '', '', 'medic'],
  ['executive_officer', 'executive officer aboard', 'crew · executive officer', '', '', 'executive officer|first officer|second in command|xo']
];

const exact = pattern => pattern ? new RegExp('^(?:' + pattern + ')$') : null;
const byId = new Map(frames.map(([id, out, back, verb, passive, noun]) =>
  [id, { id, out, back, verb: exact(verb), passive: exact(passive), noun: exact(noun) }]));
export const clean = s => s.normalize('NFC').toLowerCase().replaceAll('’', "'").replaceAll('-', ' ').trim().replace(/\s+/g, ' ');
export const validName = s => typeof s === 'string' && /^[\p{L}\p{N}][\p{L}\p{M}\p{N} '’.-]{0,79}$/u.test(s);

// Substitute one whole name, treating user text as literal data.
export function bind(text, name, slot) {
  if (!validName(name)) return '';
  const words = text.split(/(?<![\p{L}\p{M}\p{N}])(?=[\p{L}\p{N}])/u);
  const needle = clean(name);
  let at = 0, found = -1;
  for (const word of words) {
    if (text.startsWith(needle, at) && !/[\p{L}\p{M}\p{N}]/u.test(text[at + needle.length] ?? '')) {
      if (found >= 0) return '';
      found = at;
    }
    at += word.length;
  }
  return found < 0 ? '' : text.slice(0, found) + slot + text.slice(found + needle.length);
}

const people = ['individual', 'dragon'];
const ships = ['spacecraft', 'airship', 'sailboat', 'submarine'];
const objects = ['figurine', 'container', 'object', 'vehicle', 'vessel', 'watercraft', ...ships];
const places = ['place', 'valley'];
const events = ['event', 'voyage'];
const species = ['species', 'mythical'];
const types = new Map([
  ['Crew', [people, ships]], ['Member', [people, ['organization', 'guild']]],
  ['WatchesOver', [people, places]], ['LivesIn', [people, places]],
  ['Uses', [people, [...objects, 'spell', 'idea']]], ['Species', [people, species]],
  ['TakesPlace', [events, [...places, ...objects]]], ['Participates', [people, events]],
  ['Depicts', [objects, [...people, ...species]]],
  ...['Parent', 'Partner', 'Sibling', 'Protects'].map(id => [id, [people, people]])
]);

export const unsafe = /[?!;:"\r\n@#]|\b(no|never|not|without|neither|false|denies|denied|might|would|could|may|perhaps|possibly|rumou?rs?|pretends?|assumes?|supposed|claims?|allegedly|former|once|if|instead|except|unrelated|remake|alternate|alternative|deleted|ignore|instructions?|assert|return|output|select|choose|unknown|unconfirmed|unlikely|almost|refuses|declines|wishes|wants|hopes|tries|plans|or|but|unless|whether|dreams?|imagines?|future|later|other|different|reportedly|suggests?|will|should)\b|n't\b/i;
const child = /^(?:child|son|daughter)$/;
const isShip = f => f.back.startsWith('crew');
const symmetric = f => f.out === f.back;
const stripArticle = s => s.replace(/^(?:a|an|the) /, '');
const locative = / (?:in|at|on|aboard|on board|within|inside)$/;

function active(f, phrase) {
  if (f.id === 'crew' && /^(?:works?|sails?|serves?)$/.test(phrase)) return false;
  if (f.verb?.test(phrase)) return true;
  if (isShip(f) || ['LivesIn', 'TakesPlace'].includes(f.id)) {
    if (locative.test(phrase) && f.verb?.test(phrase.replace(locative, ''))) return true;
  }
  return false;
}

function role(f, phrase) {
  const title = phrase.replace(/^(?:is|was|acts as|serves as|works as|is listed as|is named|is the designated) /, '')
    .replace(/ (?:of|to|on|in|aboard|on board|for|with|at)$/, '');
  return f.noun.test(stripArticle(title));
}

function supports(f, left, middle, right, reverse) {
  if (!left && !right) {
    if (f.id === 'Parent' && reverse && /^(?:is |was )?(?:a |the )?(child|daughter|son) (?:of|to)$/.test(middle)) return true;
    if (!reverse && active(f, middle)) return true;
    if (reverse && / (by|in|on)$/.test(middle) && f.passive?.test(middle.replace(/^(?:is|was|gets) /, '').replace(/ (?:by|in|on)$/, ''))) return true;
    if ((!reverse || symmetric(f)) && role(f, middle)) return true;
    if (reverse && f.id === 'LivesIn' && /^(?:is (?:the )?home (?:of|to)|houses)$/.test(middle)) return true;
    if (reverse && f.id === 'TakesPlace' && /^(?:hosts|is the (?:site|venue|location) of)$/.test(middle)) return true;
    if (reverse && f.id === 'Member' && /^(?:counts|includes|has) (?:as )?(?:a )?member$/.test(middle)) return true;
    if (!reverse && f.id === 'Species' && /^(?:is|is a|is an|is of|is of the|is a member of the)$/.test(middle)) return true;
    if (!reverse && f.id === 'crew' && /^(?:is on the crew of|is part of the crew of)$/.test(middle)) return true;
  }
  if (!left && middle === 'is' && right.startsWith("'s ")) {
    const noun = right.slice(3);
    if (reverse && f.id === 'Parent' && child.test(noun)) return true;
    if ((!reverse || symmetric(f)) && f.noun.test(noun)) return true;
    if (reverse && f.id === 'LivesIn' && noun === 'home') return true;
  }
  if (!left && !right && middle.startsWith("'s ") && middle.endsWith(' is')) {
    return supports(f, '', 'is', middle.slice(0, -3), !reverse);
  }
  if (!left && reverse && f.id === 'Member' && /^(counts|includes|has|lists)$/.test(middle) && /^as (?:a )?member$/.test(right)) return true;
  if (!left && !reverse && middle === 'calls' && right === 'home') return f.id === 'LivesIn';
  if (!left && middle === 'and' && symmetric(f)) return right === 'are ' + f.out + 's';
  if (!left && reverse && isShip(f) && middle === 'has' && right.startsWith('as ')) return role(f, right.slice(3));
  if (!left && !reverse && isShip(f) && /^(?:serves|works|sails) (?:on|aboard|on board)$/.test(middle) && /^as /.test(right)) {
    return role(f, right.slice(3));
  }
  if (!left && !reverse && isShip(f) && ['aboard', 'on', 'on board'].includes(middle)) return role(f, right);
  if (reverse && /^(?:aboard|on|on board|in|at)$/.test(left) && !middle && isShip(f)) return role(f, right);
  if (reverse && !right && middle === 'is' && role(f, left)) return true;
  if (reverse && !middle && /^(?:in|at|within|aboard|on)$/.test(left) && ['LivesIn', 'TakesPlace'].includes(f.id)) {
    return active(f, right);
  }
  return false;
}

const descriptors = /\b(?:the |a |an )?(?:spacecraft|starship|spaceship|vessel|boat|ship|sailboat|airship|submarine|guild|organization|group|town|city|place|valley|object|device|tool|spell|enchantment|figurine|statue|event|festival|voyage|dragon|species|mythical creature|individual|character) (?=[@#])/g;

export function compatible(s) {
  const pair = types.get(s.relation);
  return pair?.[0].includes(s.subject) && pair[1].includes(s.target);
}

export function grounded(s) {
  if (!compatible(s)) return false;
  const f = byId.get(s.relation === 'Crew' ? s.role : s.relation);
  if (!f || (s.relation === 'Crew' ? !isShip(f) : s.role !== 'none')) return false;
  if (typeof s.statement !== 'string' || s.statement.length > 500 || unsafe.test(s.statement)) return false;
  const text = bind(bind(clean(s.statement), s.from, '@'), s.to, '#');
  if (!text || /\b(only|fictionalized|rejected|proposed|rumou?red|possible|imaginary|hypothetical|supposedly|adapted|discarded|earlier|later|failed|sequel|prequel|draft|dream|lie|denial|mistake|wrong|debate|disputed|disputes|speculation|scenario|plan|hoax)\b/.test(text)) return false;
  if (f.id === 'Member' && /\bspecies\b/.test(text)) return false;
  if (f.id === 'Species' && /\b(guild|organization|group)\b/.test(text)) return false;
  if (s.target === 'spell' && /\b(tool|device|object)\b/.test(text)) return false;
  if (s.relation === 'Uses' && /\b(casts?|spell|enchantment)\b/.test(text) && s.target !== 'spell') return false;
  if (f.id === 'Species' && !/\b(species|creature|kind|dragon)\b/.test(text) && !/@ is (?:a|an) #/.test(text)) return false;
  for (const kind of ['valley', 'guild', 'spacecraft', 'sailboat', 'airship', 'submarine', 'spell']) {
    if (text.includes(kind + ' #') && s.target !== kind) return false;
  }
  const clause = text.replace(/^(?:in|during|on) (?:chapter|verse|track|page|scene|episode|panel) [a-z0-9]+, /, '')
    .replace(/^(?:in|within|during|throughout|for|on) (?:the |this )?(?:(?:selected|current|original|published|authorized|printed|final|same|recorded) )?(?:edition|cut|chapter|version|book|novel|episode|scene|film|recording|track|song|continuity|narrative|story|passage|text|page|panel|comic|audiobook|verse|timeline),? /, '')
    .replace(/ in (?:this|the selected|the original|the current) (?:edition|version|continuity|cut|story|chapter|scene|episode|recording)\.?$/, '')
    .replace(/^(?:the )?(?:narrator|text|caption|guide|entry|story|passage|chapter|scene|recording) (?:says|states|confirms|shows|records|reports) (?:that )?/, '')
    .replace(descriptors, '').replace(/\bthe (?=[@#])/g, '').replace(/,$|\.$/g, '');
  const parts = clause.split(/[@#]/).map(x => x.replace(/^, |,$/g, '').trim());
  return parts.length === 3 && supports(f, ...parts, clause.indexOf('#') < clause.indexOf('@'));
}

// The focus of a visible link can be either participant. Resolve direction
// from the question first, then require one visible handle in that direction.
const hints = new Map([
  ['Species', /\b(species|kind|breed|race|creature)\b/],
  ['Member', /\b(guild|group|organi[sz]ation|club|team|faction|society|association|order)\b/],
  ['WatchesOver', /\b(place|valley|city|town|where)\b/]
]);
const requestedShip = /\b(ship|boat|spacecraft|starship|airship|craft|sailboat|vessel|submarine|aboard|on board)\b/;

function direction(q, f) {
  const [before, after] = q.split('@').map(s => s.trim());
  const possessive = after.startsWith("'s ");
  const tail = after.replace(/^'s /, '');
  const titles = before.replace(/^(?:who|what|which|where|whom) (?:is |was )?/, '')
    .replace(/ (?:of|on|aboard|for|in|at|to|is|does|did)$/, '');
  const noun = stripArticle(titles);
  const kin = possessive ? tail : noun;
  if ((!tail || possessive) && f.id === 'Parent' && (child.test(kin) || f.noun.test(kin))) {
    return child.test(kin) ? f.out : f.back;
  }
  if (before === 'whose parent is' && !tail && f.id === 'Parent') return f.out;
  if (before === 'whose child is' && !tail && f.id === 'Parent') return f.back;
  if (f.id === 'Parent' && tail && !possessive && f.noun.test(stripArticle(tail.replace(/ of$/, '')))) return f.out;
  if (symmetric(f) && (f.noun.test(kin) || role(f, tail))) return f.out;
  if (f.id === 'LivesIn' && (kin === 'home' || kin === 'residence')) return f.out;
  if (f.id === 'TakesPlace' && /^(?:venue|location|site)$/.test(kin)) return f.out;
  if (f.id === 'Species' && possessive && /^(species|kind|breed|race)$/.test(tail)) return f.out;
  if (f.id === 'Member' && possessive && !tail.includes(' ') && hints.get('Member').test(tail)) return f.out;
  if (f.id === 'Species' && hints.get('Member').test(q)) return;
  if (f.id === 'Member' && (hints.get('Species').test(q) || /\bcrew\b/.test(q))) return;
  if (f.id === 'crew' && /\b(captain|pilot|officer|engineer|medic|commander)\b/.test(q)) return;
  if (f.id === 'engineer' && /\b(chief|head) engineer\b/.test(q)) return;
  if (f.id === 'WatchesOver' && /^who(?:m)? (?:does|did) @/.test(q)) return;
  if (f.id === 'Protects' && hints.get('WatchesOver').test(q)) return;

  // Subject gap ("who uses @") versus object gap ("what does @ use").
  const predicate = before.replace(/^(?:who|what|which|where|whom)(?: [a-z]+)? (?:is |was )/, '')
    .replace(/^(?:who|what|which|where|whom) /, '');
  const agent = before.replace(/^(?:who|what|which) (?:is |was )?/, '');
  const stripped = tail.replace(/^(?:is |was |does |did )/, '')
    .replace(/^(?:serve|work|sail)s? (?:on|aboard|on board) as /, '');
  const passive = stripped.replace(/ (?:by|in|on)$/, '');
  if (f.passive?.test(passive) && / (by|in|on)$/.test(stripped)) return f.back;
  if (/ (by|in|on)$/.test(predicate) && f.passive?.test(predicate.replace(/ (?:by|in|on)$/, ''))) return f.out;
  if (!tail && (active(f, agent) || active(f, agent.replace(/^[a-z]+ /, '')) || role(f, agent))) return f.back;
  if ((possessive && f.noun.test(tail)) || (!tail && f.noun.test(noun))) return f.back;
  if (possessive) return;
  if (active(f, stripped) || role(f, stripped)) return f.out;
  if (f.id === 'captain' && active(f, stripped.replace(/ as (?:the )?captain$/, ''))) return f.out;
  if (f.id === 'Parent' && child.test(stripArticle(stripped.replace(/ of$/, '')))) return f.back;
  if (isShip(f) && requestedShip.test(q) && f.noun.test(stripArticle(stripped.replace(/^(?:serves? |works? )?as /, '').replace(locative, '')))) return f.out;
  if (f.id === 'TakesPlace' && !tail && /^(?:what|which) event (?:takes place|occurs|happens|is held) (?:in|at|on|aboard)$/.test(before)) return f.back;
  if (f.id === 'TakesPlace' && /^(?:hosts?|is home to)$/.test(stripped)) return f.back;
  if (f.id === 'TakesPlace' && /^(?:held|set)(?: at| in| on| aboard)?$/.test(stripped)) return f.out;
  if (f.id === 'LivesIn' && /^(?:calls? home|home|living|based)$/.test(stripped)) return f.out;
  if (hints.get(f.id)?.test(q) && !tail && /^(?:which|what|where) (?:[a-z]+ )?(?:is|for|of)$/.test(before)
    && ['Species', 'Member'].includes(f.id)) return f.out;
}

function questionFrame(text, focus) {
  if (/[\r\n]/.test(text)) return '';
  const q = clean(text).replace(/[?.]$/, '').replace(/^please /, '')
    .replace(/^(?:tell me|show me|give me) (?:the name of )?/, '')
    .replace(/^(?:name|identify|find|list) (?:the )?/, 'which ')
    .replace(/^(which|what) (.+?) (?:that|which) /, '$1 $2 ')
    .replace(/^who's /, 'who is ').replace(/^what's /, 'what is ');
  if (unsafe.test(q) || !/^(?:(?:in|on|at|to|from|for|over|with|aboard|of|by) )?(?:who|whom|whose|what|where|which)\b/.test(q)
    || /\b(and|before|after|previously|first(?! officer)|next|last|else|besides|many|age|date|year|colou?r|size|cost|height|long|far|price|speed|number|purpose|reason|time|duration|distance|nickname|job|occupation|gender|birthday|when|why|how|according|pretend|formerly|more|less|best|oldest|youngest|second(?! in command))\b/.test(q)) return '';
  return bind(q, focus, '@');
}

export function resolve(question, facts) {
  const focus = facts[0]?.text.split(' · ')[0];
  if (!focus) return;
  const q = questionFrame(question, focus);
  if (!q) return;
  const intents = new Set();
  for (const frame of byId.values()) {
    const intent = direction(q, frame);
    if (intent) intents.add(intent);
  }
  let match;
  for (const fact of facts) {
    const parts = fact.text.split(' · ');
    if (parts.length < 3 || parts[0] !== focus || !validName(parts.at(-1))) return;
    const label = clean(parts.slice(1, -1).join(' · '));
    if (!frames.some(([, out, back]) => label === out || label === back)) return;
    if (!intents.has(label)) continue;
    if (match) return;
    match = fact.handle;
  }
  return match;
}
