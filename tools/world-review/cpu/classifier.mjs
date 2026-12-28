// A small multinomial logistic regression over de-identified English predicates.
// This fixed development corpus is independent of the evaluation packs. No network,
// model cache, online updates or example IDs. "other" is an explicit negative class.
const examples = {
  captain: 'commands|captains|is captain of|is the captain aboard|skippers|is the skipper of|serves as captain of|has command of|takes command of',
  crew: 'is on the crew of|serves aboard|sails on|works aboard|crews|is a crew member of|is a member of the crew of|serves on board',
  chief_engineer: 'is chief engineer on|is the chief engineer aboard|works as chief engineer on board|serves as the chief engineer of|holds the post of chief engineer aboard',
  executive_officer: 'is executive officer on|is the executive officer aboard|serves as executive officer of|is second in command aboard|holds the post of executive officer on',
  Protects: 'shields|protects|defends|keeps safe|stands guard for|safeguards|is the protector of|provides protection for',
  WatchesOver: 'guards|keeps watch over|watches over|is guardian of|is the custodian of|stands guard over|watches',
  LivesIn: 'lives in|resides in|inhabits|dwells in|has a home in|makes her home in|calls home|settles in',
  Sibling: 'is a sibling of|is the brother of|is the sister of|is sibling to|is a sister of|is a brother of',
  Partner: 'is a partner of|is the partner of|is partnered with',
  Parent: 'is a parent of|is the father of|is the mother of|parents|is parent to|is father to|is mother to',
  Uses: 'uses|employs|casts|wields|operates|invokes|makes use of|uses the device|casts the spell',
  Member: 'joins|is a member of|belongs to|belongs to the guild|holds membership in|is part of|becomes a member of|is affiliated with',
  Species: 'belongs to the species|is a member of the species|is of the species|is classified as species|is a specimen of the species',
  Depicts: 'depicts|portrays|shows|represents|bears a likeness of|is a depiction of',
  TakesPlace: 'takes place at|is held in|is set in|occurs aboard|happens in|takes place on board|occurs at|is held aboard',
  Participates: 'participates in|takes part in|is a participant in|competes in',
  other: 'is near|lives near|is close to|visits|passes by|is mentioned with|is next to|owns|knows|is protected by|is a child of|is the parent figure for|meets the captain of|is a guest aboard|was asked to command|travels to|is interested in|studies|is outside|is aboard|speaks to|is a passenger on|is the deputy chief engineer aboard|is invited to join|watches a film about|is mistaken for'
};

function terms(phrase) {
  const words = phrase.split(' ');
  return [...new Set([...words, ...words.slice(1).map((w, i) => words[i] + ' ' + w)])];
}

function probabilities(weights, features) {
  const scores = weights.map(row => features.reduce((sum, f) => sum + row[f], 0));
  const max = Math.max(...scores);
  const values = scores.map(s => Math.exp(s - max));
  const sum = values.reduce((a, b) => a + b, 0);
  return values.map(v => v / sum);
}

export function train() {
  const labels = Object.keys(examples);
  const data = labels.flatMap((k, y) => examples[k].split('|').map(s => ({ words: terms(s), y })));
  const vocabulary = [...new Set(data.flatMap(x => x.words))];
  const ids = new Map(vocabulary.map((w, i) => [w, i]));
  const rows = data.map(({ words, y }) => ({ x: words.map(w => ids.get(w)), y }));
  const weights = labels.map(() => new Float32Array(ids.size));
  for (let epoch = 0; epoch < 100; epoch++) {
    // Rotate the starting example each epoch without randomness.
    for (let i = 0; i < rows.length; i++) {
      const { x, y } = rows[(i + epoch) % rows.length];
      const p = probabilities(weights, x);
      weights.forEach((row, k) => {
        const step = (Number(k === y) - p[k]) * 0.35;
        for (const f of x) row[f] += step;
      });
    }
  }
  return {
    bytes: weights.length * vocabulary.length * 4 + Buffer.byteLength(JSON.stringify({ labels, vocabulary })),
    classify(phrase, intent) {
      const words = phrase.replace(/ (?:the )?(?:spacecraft|starship|ship|vessel|sailboat|boat|airship|valley|organization|guild)$/, '');
      if (words.split(' ').some(w => !ids.has(w))) return false;
      const features = terms(words).filter(w => ids.has(w)).map(w => ids.get(w));
      const p = probabilities(weights, features);
      // A fixed decision threshold, not a calibrated probability of truth.
      return intent !== 'other' && p[labels.indexOf(intent)] >= 0.80;
    }
  };
}
