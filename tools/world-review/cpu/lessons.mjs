import { additions } from './extra-lessons.mjs';

// Development material only. @ is the focus, # is the other endpoint.
// Columns: ontology ID, visible labels, statements in either direction,
// then questions asking for the other endpoint from either side.
const lessons = [
  ['Protects', 'Protects', 'Protected by',
    '@ protects #|@ shields # from harm|@ is the protector of #|@ keeps # safe|@ defends #|@ safeguards #|@ serves as bodyguard to #|@ guards #|@ saves # from danger',
    '@ is protected by #|@ is defended by #|@ is under the protection of #|@ is shielded by #|@ is safeguarded by #',
    'who does @ protect|whom does @ shield|who is protected by @|name the person @ keeps safe|who does @ defend|whom does @ safeguard|who receives protection from @',
    'who protects @|who shields @|who defends @|who is guarding @|who is the protector of @|who keeps @ safe|who protects @ from harm|who is @ protected by'],
  ['WatchesOver', 'Watches over', 'Watched over by',
    '@ watches over #|@ guards the valley #|@ keeps watch over #|@ stands guard over #|@ is the guardian of #|@ patrols #|@ looks after #|@ watches the gates of #',
    '@ is watched over by #|@ is guarded by #|@ is under the watch of #|@ has # as guardian',
    'which place does @ watch over|what valley does @ guard|where does @ keep watch|which city is watched over by @|which place does @ patrol|over what place does @ stand guard',
    'who watches over @|who guards @|who keeps watch over @|who is the guardian of @|who stands guard over @|who is @ watched over by'],
  ['LivesIn', 'Lives in', 'Home to',
    '@ lives in #|@ resides at #|@ dwells in #|@ makes her home in #|@ inhabits #|@ calls # home|@ is a resident of #|@ has a home in #|@ lives within the valley #|@ is based in #|@ settles in #|@ is living at #',
    '@ is home to #|@ is the home of #|@ houses #|@ is inhabited by #|in @ lives #|@ is where # resides',
    'where does @ live|where is the home of @|what is @ home|where does @ reside|what place does @ call home|name the town @ lives in|which valley does @ inhabit|where does @ dwell|where is @ living|what is the residence of @',
    'who lives in @|who resides at @|who calls @ home|who is a resident of @|who inhabits @|who is @ home to|who dwells in @'],
  ['Member', 'Member of', 'Member',
    '@ is a member of #|@ belongs to the guild #|@ joined #|@ joins the organization #|@ holds membership in #|@ is part of #|@ is enrolled in #|@ is on the roster of #|@ has membership in #',
    '@ counts # as a member|@ lists # among its members|@ includes # in its ranks|@ has a member named #',
    'what group does @ belong to|which guild did @ join|what organization is @ a member of|name the faction @ joined|which club counts @ as a member|which team is @ part of|which society lists @ as a member|what is @ membership|which guild includes @',
    'who belongs to the guild @|who joined @|who is a member of @|name a member of @|who is part of @|who holds membership in @'],
  ['Species', 'Belongs to', 'Known individual',
    '@ belongs to the species #|@ is of the species #|@ is a member of the species #|@ is a creature of kind #|@ is an individual of the species #|@ is of the mythical kind #|@ is classified as a #|the dragon @ belongs to #',
    '@ is the species of #|@ includes the individual #|@ is the kind of creature that # belongs to',
    'what species is @|which species does @ belong to|what kind of creature is @|name the species of @|of which species is @ a member|which race does @ belong to|what is @ species|what species includes @',
    'who belongs to the species @|name a known individual of @|which individual is of the species @|which creature belongs to @|who is an example of @'],
  ['Uses', 'Uses', 'Used by',
    '@ uses #|@ wields #|@ operates the device #|@ employs #|@ casts the spell #|@ invokes #|@ activates #|@ makes use of #|@ fires #|@ works with the tool #|@ uses the object #',
    '@ is used by #|@ is wielded by #|@ is cast by #|@ is operated by #|@ is invoked by #|@ has # as its user',
    'what does @ use|which tool does @ wield|what spell does @ cast|what object is used by @|name the device @ operates|which item does @ employ|what does @ invoke|what instrument does @ play|what weapon does @ use',
    'who uses @|who wields @|who casts @|who operates @|who is @ used by|who is the user of @|who invokes @|who used @'],
  ['Depicts', 'Depicts', 'Depicted in',
    '@ depicts #|the figurine @ portrays #|@ represents #|@ shows #|@ is a likeness of #|@ pictures #|@ is a portrait of #|@ bears the image of #|@ is modeled after #',
    '@ is depicted in #|@ is portrayed by #|@ is represented on #|@ appears on #|@ is shown in #',
    'who does @ depict|who is depicted by @|what does @ portray|who is shown on @|what figure does @ represent|whose likeness does @ bear|who appears on @|who is pictured in @',
    'what depicts @|which figurine portrays @|where is @ depicted|which object shows @|what represents @|which statue bears the likeness of @|what is @ depicted in'],
  ['TakesPlace', 'Takes place at', 'Event',
    '@ takes place at #|@ occurs in #|@ happens aboard #|@ is held at #|@ unfolds in #|@ is set in #|the venue for @ is #|@ took place on #|@ is staged at #',
    '@ hosts #|@ is the site of #|@ is the venue for #|@ is where # takes place',
    'where does @ take place|where is @ held|where does @ occur|what is the venue for @|where does @ happen|which place hosts @|name the location of @|where is @ set|on which vessel does @ take place',
    'which event takes place at @|what happens in @|what is held at @|which event does @ host|what occurs at @|name an event staged in @'],
  ['Participates', 'Participates in', 'Participant',
    '@ takes part in #|@ participates in #|@ competes in #|@ enters #|@ is a participant in #|@ attends #|@ took part in #|@ joins the event #|@ is involved in #',
    '@ has # as a participant|@ counts # among its competitors|@ is attended by #',
    'what does @ participate in|which event does @ take part in|name the event @ entered|in what event did @ compete|what event does @ attend|which contest involves @',
    'who participates in @|who takes part in @|who competes in @|who is a participant in @|name a competitor at @|who attended @'],
  ['Parent', 'Parent of', 'Child of',
    '@ is a parent of #|@ is the father of #|@ is mother to #|@ is #’s parent|@ has a child named #|@ is #’s mother|@ fathered #|@’s child is #|@’s daughter is #|@ has a son called #',
    '@ is the child of #|@ is a son of #|@ is #’s daughter|@’s mother is #|@’s father is #|@’s parent is #|@ is #’s child',
    'who is @’s child|who is the child of @|who is @ a parent of|whose parent is @|name the son of @|who is @’s daughter|who has @ as a parent|who is a child of @',
    'who is @’s parent|who is the father of @|who is a parent of @|who is @’s mother|whose child is @|who is @ the child of|name a parent of @|who has @ as a child'],
  ['Sibling', 'Sibling', 'Sibling',
    '@ and # are siblings|@ is a sibling of #|@ is the sister of #|@ is #’s brother|@’s sibling is #|@ is sister to #', '',
    'who is @’s sibling|who is the brother of @|name a sibling of @|who is @ sister|which character is a sibling of @', ''],
  ['Partner', 'Partner', 'Partner',
    '@ and # are partners|@ is the partner of #|@ is #’s partner|@ partners with #|@ is partnered with #|@’s partner is #|@ is married to #', '',
    'who is @’s partner|who is the partner of @|who partners with @|who is paired with @|who is @ partnered with|who is married to @', '']
];

for (const role of ['crew', 'captain', 'pilot', 'chief engineer', 'engineer', 'medic', 'executive officer']) {
  const names = {
    crew: 'crew member|member of the crew|crewmember', captain: 'captain|skipper|commander',
    'executive officer': 'executive officer|first officer|second in command', 'chief engineer': 'chief engineer|head engineer'
  };
  const verbs = { captain: ['command', 'captain', 'skipper'], pilot: ['pilot'], crew: ['crew'] };
  const general = role === 'crew';
  const row = [role.replaceAll(' ', '_'), general ? 'Crew member of' : role + ' aboard', general ? 'Crew' : 'Crew · ' + role];
  const columns = [[], [], [], []];
  for (const name of (names[role] ?? role).split('|')) {
    columns[0].push('@ is the ' + name + ' of #', '@ serves as ' + name + ' aboard #', '@ is #’s ' + name,
      '@ works as ' + name + ' on #', '@ serves aboard # as ' + name, '@ is ' + name + ' on the spacecraft #');
    columns[1].push('@’s ' + name + ' is #', '@ has # as ' + name, 'aboard @ # serves as ' + name);
    columns[2].push('what ship is @ ' + name + ' of', 'which vessel does @ serve on as ' + name,
      'aboard which craft is @ the ' + name, 'name the ship where @ is ' + name, 'where does @ serve as ' + name);
    columns[3].push('who is the ' + name + ' of @', 'who serves as ' + name + ' aboard @',
      'who is @’s ' + name, 'name the ' + name + ' on @', 'who is ' + name + ' aboard @');
  }
  for (const verb of verbs[role] ?? []) {
    columns[0].push('@ ' + verb + 's #');
    columns[2].push('which ship does @ ' + verb, 'what vessel does @ ' + verb, 'name the boat @ ' + verb + 's');
    columns[3].push('who ' + verb + 's @');
  }
  if (general) {
    columns[0].push('@ serves aboard #', '@ is on the crew of #', '@ sails aboard #');
    columns[2].push('which ship does @ crew', 'where is @ on the crew', 'which ship does @ serve aboard');
    columns[3].push('who serves aboard @', 'who is on the crew of @');
  }
  if (role === 'captain') {
    columns[1].push('@ is commanded by #', '@ is captained by #');
    columns[2].push('what ship is commanded by @');
    columns[3].push('who is @ captained by');
  }
  lessons.push([...row, ...columns.map(c => c.join('|'))]);
}

export const labels = new Map(lessons.map(([id, out, back]) => [id, [out, back]]));

export function expanded(task) {
  const unique = new Map();
  for (const [label, text] of [...examples(task), ...additions(task)]) {
    if (unique.has(text) && unique.get(text) !== label) throw new Error('Conflicting training labels');
    unique.set(text, label);
  }
  return [...unique].map(([text, label]) => [label, text]);
}

export function examples(task) {
  const pairs = [];
  for (const [, out, back, a, b, q, r] of lessons) {
    for (const [label, texts] of [[out, task === 'draft' ? a : q], [back, task === 'draft' ? b : r]]) {
      for (const text of texts.split('|').filter(Boolean)) pairs.push([label, text]);
    }
  }
  // Contrast direct assertions with mentions of a third party holding the role.
  if (task === 'draft') {
    for (const role of ['captain', 'chief engineer', 'pilot', 'medic', 'executive officer', 'parent', 'guardian', 'partner', 'member']) {
      for (const verb of ['meets', 'talks to', 'knows', 'asks']) pairs.push(['none', '@ ' + verb + ' the ' + role + ' of #']);
    }
  }
  const negatives = task === 'draft'
    ? ['@ meets #', '@ visits #', '@ passes #', '@ is near #', '@ sees #', '@ visits the home of #', '@ inspects the device #', '@ lives near #', '@ looks like #', '@ admires #', '@ is mentioned with #',
      '@ looks at #', '@ talks to #', '@ travels to #', '@ hears about #', '@ stands beside #', '@ considers joining #',
      '@ hopes to command #', '@ wants to use #', '@ resembles #', '@ carries #', '@ owns #', '@ holds #', '@ is acquainted with #', '@ sails past #', '@ is a passenger aboard #', '@ visits the guild #',
      '@ walks past the valley #', '@ knows a member of #', '@ reads about the spell #', '@ is near the captain of #', '@ photographs #']
    : ['when was @ born', 'where was @ born', 'what is @ age', 'what is @ nickname', 'who is @', 'how tall is @',
      'who owns @', 'where is @ from', 'what color is @', 'who met @', 'what does @ like', 'where did @ go',
      'what is the name of @', 'who created @', 'who met the captain of @', 'who is the friend of @', 'what is @ famous for', 'what is the job of @', 'who discovered @', 'who leads @', 'where did @ visit',
      'which place does @ visit', 'which ship did @ board', 'what does @ own', 'what does @ carry', 'where is @',
      'who taught @ to pilot', 'what spell did @ invent', 'who was the captain near @', 'which group met @'];
  return [...pairs, ...negatives.map(text => ['none', text])];
}
