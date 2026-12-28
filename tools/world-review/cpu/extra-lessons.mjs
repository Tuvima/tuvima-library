// Independent synthetic training language. Never generated from review keys.
// A row contains one visible direction and two sets of paraphrases.
const extra = [
  ['Lives in',
    '@ has settled in #|@ has always lived in #|@ resides in the town of #|@ lives at # with family|@ now lives in #|@ has a permanent residence in #|@ makes their home at #|@ moved to # and lives there|@ calls the village of # home|@ has an apartment in #|@ lives in the city of #|@ is based at #',
    'in which town does @ live|what place is home to @|which place has @ as a resident|name the residence of @|where has @ settled|where is @ based|in what city is @ a resident|where does @ make their home|which location is @ home|what is the place @ inhabits'],
  ['Home to',
    '@ is where # lives|@ is the residence of #|@ is home to the character #|@ has a resident named #|@ is home for #',
    'which person lives at @|who has a home in @|name a resident of @|who makes their home in @|whose home is @|which character has settled in @'],
  ['Protects',
    '@ keeps # out of danger|@ protects # from attack|@ is assigned to protect #|@ is the personal guard of #|@ acts as a shield for #|@ shields # from danger|@ defends # against attackers|@ serves as protector of #|@ is responsible for the safety of #',
    'who is under the protection of @|whose safety does @ ensure|who has @ as a protector|name the character @ defends|who is shielded by @|whom is @ protecting|who is guarded by @'],
  ['Protected by',
    '@ has # for a protector|@ is kept safe by #|@ relies on # for protection|@ is protected from danger by #|@ has a bodyguard named #',
    'who provides protection for @|who is responsible for the safety of @|who looks after @|name the character protecting @|who is @’s bodyguard|by whom is @ defended'],
  ['Watches over',
    '@ keeps vigil over #|@ guards the town of #|@ maintains a watch over #|@ is charged with guarding #|@ keeps an eye on #|@ serves as guardian of the valley #|@ watches over the village of #|@ is the warden of #',
    'name the location @ watches over|which place is under the watch of @|where does @ stand guard|what is @ guarding|which place has @ as guardian|which site does @ keep watch over'],
  ['Watched over by',
    '@ is under the guardianship of #|@ is watched by #|@ has # watching over it|@ is patrolled by #',
    'whose watch is @ under|who is on guard at @|who has the task of watching over @|name the guardian of @|which character guards @'],
  ['Parent of',
    '@ is #’s father|@ is the mother of #|@ is a parent to #|@ is the biological parent of #|@ has a daughter named #|@’s son is #|@ is dad to #|@ is listed as the parent of #',
    'name a child of @|which person is the child of @|who calls @ a parent|who is @’s son|who is the daughter of @|which child has @ as a parent|who has @ for a father'],
  ['Child of',
    '@ is a daughter of #|@ is #’s son|@ is the son of #|@ has a parent named #|@ is a child of #|@ has # as a parent|@ is the daughter of #',
    'who is the mother of @|name the father of @|who is @’s father|who is listed as parent of @|who is a parent to @|who has @ as their child|which character is @’s parent'],
  ['Sibling',
    '@ and # are brother and sister|@ has a brother named #|@ is brother to #|@ has a sibling called #|@’s sister is #|@ is the brother of #|@ and # are sisters|@ is #’s sibling',
    'who is a sibling of @|name the sister of @|who is @’s brother|which sibling does @ have|identify @’s sibling'],
  ['Partner',
    '@ and # are a couple|@ is a partner to #|@ is the spouse of #|@ and # are married|@ has a partner named #|@ is partnered with # in the story',
    'who is @’s spouse|name the partner of @|who is in a partnership with @|who is partnered with @|who is @ married to'],
  ['Member of',
    '@ is a member of the guild #|@ belongs to the organization #|@ is in the ranks of #|@ signs up as a member of #|@ is affiliated with the guild #|@ is one of the members of #|@ holds a membership in #|@ belongs to the faction #|@ is listed as a member of #|@ has joined #',
    'what is the name of @’s guild|which organization did @ join|what is @ a member of|to which group does @ belong|name a guild that @ belongs to|which faction claims @ as a member|in which organization does @ hold membership|what association is @ part of|what team is @ on'],
  ['Member',
    '@ has # on its membership list|@ admits # as a member|@ has # as a member|@ includes # as a member',
    'name someone in the ranks of @|which person has membership in @|who is on the roster of @|who is part of the guild @'],
  ['Belongs to',
    '@ is an example of the species #|@ is a creature of the species #|@ is of species #|@ is classified in the species #|@ is a dragon of the species #|@ belongs to the mythical species #|@ is one of the species #',
    'name @’s species|to which species does @ belong|what type of creature is @|what species is @ classified as|which species counts @ as an individual|what is the species of @'],
  ['Known individual',
    '@ is the species to which # belongs|@ includes # as a known individual|@ is represented by an individual named #',
    'who is a known individual belonging to @|name one individual of the species @|which character belongs to the species @|who is classified as a member of species @'],
  ['Uses',
    '@ uses the tool #|@ wields the weapon #|@ handles the instrument #|@ invokes the spell #|@ makes use of the device #|@ plays the instrument #|@ uses # during the battle|@ employs # to escape|@ casts # to open the door|@ operates # by hand|@ uses a spell called #|@ activates the device #',
    'which object does @ use|name the spell used by @|what item is wielded by @|which device does @ activate|what tool is @ using|what does @ cast|name the object @ wields|what is the name of the spell @ invokes|which instrument does @ use|what item does @ make use of'],
  ['Used by',
    '@ is the tool used by #|@ is a spell cast by #|@ is a device operated by #|@ is employed by #|@ is activated by #',
    'who makes use of @|by whom is @ wielded|name the caster of @|which person uses @|who is the operator of @|who is @ cast by'],
  ['Depicts',
    '@ is a figure of #|@ is a representation of #|@ is sculpted in the likeness of #|@ is a figurine depicting #|@ shows a picture of #|@ is an image of #|@ bears a portrait of #',
    'who is represented by @|which character appears on @|who is portrayed in @|whose image is on @|which individual does @ show|what does @ depict'],
  ['Depicted in',
    '@ is the subject of the figurine #|@ is portrayed on #|@ is pictured in #|@ is depicted on #',
    'what object depicts @|which figure represents @|in what is @ shown|name the figurine depicting @|on which object is @ pictured'],
  ['Participates in',
    '@ is among the participants in #|@ participates in the event #|@ is one of the competitors in #|@ takes part in the voyage #|@ is an entrant in #|@ competed in #|@ participates in # as a contestant',
    'in which event does @ participate|which event lists @ as a participant|what event is @ part of|which competition does @ enter|name the event @ takes part in|where does @ compete'],
  ['Participant',
    '@ includes # as a participant|@ lists # among the participants|@ involves # as an entrant',
    'who took part in @|name someone involved in @|which person participates in @|name a participant in @'],
  ['Takes place at',
    '@ takes place in the valley #|@ is hosted at #|@ is held aboard #|@ is set at #|@ happens in the town of #|@ is staged in #|@ occurs at #|@ is held in #',
    'which location is the setting of @|in what place is @ held|at which site does @ occur|what is the location of @|where was @ staged|what place is @ set in|what is the site of @'],
  ['Event',
    '@ serves as the location of #|@ is the setting for #|@ is the host site for #',
    'what event is held in @|what happens aboard @|which event is set in @|what takes place in @'],
  ['Crew member of',
    '@ is on board # as crew|@ is a member of the crew aboard #|@ is part of the crew of #|@ serves in the crew of #|@ is a crew member aboard #',
    'which vessel has @ on its crew|what ship does @ serve on|name the ship @ is a crew member of|which boat does @ sail on'],
  ['Crew',
    '@ has # in its crew|@ counts # among the crew|@ has a crew member named #',
    'name a crew member of @|who crews @|who is serving aboard @|who sails aboard @'],
  ['captain aboard',
    '@ is in command of #|@ commands the spacecraft #|@ captains the sailboat #|@ takes command of #|@ is captain aboard #|@ commands # as captain',
    'what does @ command|name the vessel captained by @|which craft is under @’s command|what ship does @ captain|which vessel has @ as captain'],
  ['Crew · captain',
    '@ is under the command of #|@ has a captain called #|@ sails under the command of #',
    'who is in command of @|who captains the vessel @|who commands the ship @|who is captain of @'],
  ['pilot aboard', '@ flies #|@ pilots the spacecraft #', 'what craft does @ fly|which ship has @ as pilot'],
  ['Crew · pilot', '@ is flown by #|@ is piloted by #', 'who flies @|who pilots the ship @'],
  ['none',
    '@ and # are friends|@ passes through #|@ used to live in #|@ is outside #|@ is visiting #|@ reads a book about #|@ owns the device #|@ has heard of #|@ is a passenger on #|@ walks past #|@ was born in #|@ and # share a surname|@ is a guest of #|@ is a rival of #|@ admires the figurine #|@ bought #|@ is from #|@ is photographed near #|@ is mistaken for #|@ is looking for #|@ is near the home of #',
    'where is @ now|who is the friend of @|who is the enemy of @|what is @’s profession|who is related to @|where did @ grow up|who wrote @|what is the role of @|which vessel did @ travel on|which place does @ come from|who is the owner of @|who designed @|which organization did @ found|which person hired @|who lives near @|where did @ go to school|who was born at @|what is @ holding|who taught @|what ship did @ visit|what is @ carrying']
];

export function additions(task) {
  const rows = [];
  for (const [label, statements, questions] of extra) {
    const texts = task === 'draft' ? statements : questions;
    for (const text of texts.split('|')) rows.push([label, text]);
  }
  for (const role of ['captain', 'medic', 'pilot', 'engineer', 'chief engineer', 'executive officer']) {
    const forward = role + ' aboard', reverse = 'Crew · ' + role;
    const draft = task === 'draft';
    for (const ship of ['airship', 'submarine', 'sailboat', 'spacecraft']) {
      rows.push([forward, draft ? '@ is the ' + role + ' aboard the ' + ship + ' #'
        : 'which ' + ship + ' does @ serve aboard as ' + role]);
      rows.push([reverse, draft ? 'the ' + ship + ' @ has # as its ' + role
        : 'who is the ' + role + ' of the ' + ship + ' @']);
    }
  }
  if (task === 'draft') {
    for (const verb of ['saw', 'greets', 'follows', 'speaks with']) {
      for (const role of ['captain', 'pilot', 'medic', 'chief engineer', 'parent', 'guardian', 'partner']) {
        rows.push(['none', '@ ' + verb + ' the ' + role + ' of #']);
      }
    }
  }
  return rows;
}
