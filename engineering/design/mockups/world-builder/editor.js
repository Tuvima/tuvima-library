// Standalone review. The Library and subscriber previews use separate in-memory records.
const $ = s=>document.querySelector(s), $$ = s=>[...document.querySelectorAll(s)]
const root=$('.tl-editor-dialog'), workspace=$('#workspace'), promptBox=$('#prompt')
const book=data.books.find(b=>b.name==='Leviathan Wakes')
const cover=b=>b.formats.find(f=>f.kind==='Book')?.art||b.formats[0]?.art
const esc=t=>String(t??'').replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;').replaceAll('"','&quot;')
const image=(b,cls='cover')=>cover(b)?'<img class="'+cls+'" alt="" src="'+cover(b)+'">':'<span class="'+cls+' fallback">LW</span>'
const btn=(title,key,css='action')=>'<button type="button" class="'+css+'" data-do="'+esc(key)+'">'+title+'</button>'
const note=s=>'<p class="sub">'+s+'</p>'
const heading=(a,b)=>'<div class="line"><h2>'+a+'</h2>'+(b||'')+'</div>'
const roles=['Executive officer','Chief engineer','Pilot','Engineer','Medic']
const names=['Jim Holden','Naomi Nagata','Alex Kamal','Amos Burton','Shed Garvey']
const initials=n=>n.split(' ').map(s=>s[0]).join('').slice(0,2)
const avatar=n=>'<span class="initials tone'+(names.indexOf(n)+1)+'">'+esc(initials(n))+'</span>'
const eventName='A distress signal'
const eventText='The Canterbury receives a distress signal on the way to Ceres. Five crew members leave the ship to investigate.'
function makeWorld(ready){
 return {ship:ready?'Canterbury':'',description:ready?'An ice hauler carrying cargo from Saturn’s rings to Ceres.':'',
  people:ready?[...data.people,names[4]]:[...data.people],
  crew:ready?Object.fromEntries(names.map((n,i)=>[n,roles[i]])):{},event:ready?eventText:'',notes:{},audio:null}
}
const state=[false,true].map(ready=>({base:makeWorld(ready),saved:{},history:[]}))
let plus=seeded, audience='Save for me', draft, page='World', focus='', tabNames=['Overview','Media','World','Stories','Sources','History']
const current=()=>state[+plus], saved=()=>current().saved[audience]||current().saved['Save for my Library']||current().base
const clone=x=>structuredClone(x)
function differences(a,b){
 const rows=[]
 if(a.ship!==b.ship)rows.push('Spacecraft · '+a.ship)
 if(a.description!==b.description)rows.push('Ship description')
 for(const n of a.people)if(!b.people.includes(n))rows.push('New character · '+n)
 for(const n of new Set([...Object.keys(a.crew),...Object.keys(b.crew)]))
  if(a.crew[n]!==b.crew[n])rows.push(n+' · '+(a.crew[n]||'Removed from crew'))
 for(const n of Object.keys(a.notes))if((a.notes[n]||'')!==(b.notes[n]||''))rows.push('Introduction · '+n)
 if(a.event!==b.event)rows.push('Story · '+eventName)
 if(a.audio!==b.audio)rows.push('Audio bookmark · '+(a.audio||'Detached'))
 return rows
}
const changes=()=>differences(draft,saved())
function footer(){
 const n=changes().length
 $('.tl-editor-window__changes').textContent=n?n+' unsaved change'+(n===1?'':'s'):'No changes yet'
 $('.tl-editor-window__save').disabled=!n
 $('#audience').innerHTML=btn(esc(audience)+' ⌄','audience','quiet')+btn('Preview','preview','quiet')
}
function modal(title,body){
 promptBox.innerHTML='<div class="line"><h2 id="question">'+title+'</h2>'+btn('×','dismiss','x')+'</div>'+body
 if(!promptBox.open)promptBox.showModal()
 promptBox.scrollTop=0
}
function guard(key){
 if(!changes().length)return act(key)
 modal('Discard unsaved changes?',note('This clears the current draft. Your library and other preview are unchanged.')+'<div class="end">'+btn('Keep editing','dismiss')+btn('Discard',key,'primary')+'</div>')
}
function header(){
 $('#identity').innerHTML=image(book,'jacket')+'<div class="head"><div class="tag">World Builder</div><h1>The Expanse</h1><div class="meta">'+data.books.length+' titles　·　'+draft.people.length+' characters　·　'+(draft.ship?'1 object':'0 objects')+'</div></div>'+
 '<div class="mode"><div class="switch">'+btn('Local','switch0',!plus?'chosen':'')+btn('Tuvima+','switch1',plus?'chosen':'')+'</div><small>AI off　·　Offline mockup</small></div>'
}
function openEdit(name='World',who=''){
 draft=clone(saved());page=name;focus=who
 if(!root.open){root.showModal();$('.tl-editor-panel').tabIndex=-1;$('.tl-editor-panel').focus()}
 render()
}
function render(){
 header();footer()
 const ix=tabNames.indexOf(page),panels=$$('[role=tabpanel]')
 $$('[role=tab]').forEach((b,i)=>{
  b.classList.toggle('tl-tab-active',ix===i);b.setAttribute('aria-selected',ix===i)
  b.tabIndex=i===ix?0:-1;panels[i].hidden=i!==ix
 })
 const body=$('.tl-editor-panel__body')
 $('.tl-tab-active').scrollIntoView({block:'nearest',inline:'nearest'})
 panels[ix].append(body);body.scrollTop=0
 $('.tl-editor-window').dataset.tool=page.toLowerCase()
 workspace.innerHTML=({Overview:overview,Media:media,World:world,Stories:stories,Sources:sources,History:historyPage})[page]()
}
const personRow=(n,role)=>btn(avatar(n)+'<span>'+esc(n)+'<small>'+esc(role)+'</small></span><b>›</b>','person:'+n,'entry')
function source(){
 return '<aside class="source"><div class="tag">Source · Book synopsis</div><div class="sourcebook">'+image(book)+'<div><strong>Leviathan Wakes</strong><small>James S. A. Corey</small><small>The Expanse · Book 1</small></div></div>'+
 '<p class="quote">The ice hauler <mark>Canterbury</mark> picks up a distress signal. Among the five sent to investigate are <mark>Jim Holden</mark>, the executive officer, and <mark>Naomi Nagata</mark>, the chief engineer.</p>'+
 note('Paraphrased for this preview. The synopsis names the crew but gives no exact reading position.')+btn('Review all five references →','sources','textlink')+'</aside>'
}
function overview(){
 return heading('World overview',btn('Preview as a reader','preview'))+note(plus?'Illustrative shared edition · No live service is connected.':'Local edition · Changes stay in this tab until reload.')+
 '<div class="split"><div><h3>People</h3>'+draft.people.map(n=>personRow(n,draft.crew[n]||'Character')).join('')+'</div><div><h3>Objects</h3>'+btn(esc(draft.ship||'Create the Canterbury')+' →','ship')+'<h3>Stories</h3>'+btn((draft.event?eventName:'Add a story event')+' →','stories')+'<h3>Connected media</h3>'+btn(data.books.length+' titles →','media')+'</div></div>'
}
function media(){
 return heading('Media')+note('The Expanse · '+data.books.length+' books · '+data.books.filter(b=>b.formats.some(f=>f.kind==='Audiobook')).length+' matching recordings. Select a title to inspect the match.')+
 '<div class="bookgrid">'+data.books.map((b,i)=>btn(image(b)+esc(b.name)+'<small>'+b.formats.map(x=>x.kind).join(' + ')+'</small>','book:'+i,'book')).join('')+'</div>'
}
function world(){
 const w=draft
 const rail='<div class="rail">'+btn('Characters　'+w.people.length+' ⌄','people',focus?'chosen':'')+btn('Objects　'+(w.ship?1:0)+' ⌄','objects',!focus?'chosen':'')+btn('Events　'+(w.event?1:0)+' ↗','stories')+'</div>'
 if(focus)return rail+btn('‹ '+esc(w.ship||'Canterbury draft'),'ship','textlink')+
 '<div class="who">'+avatar(focus)+'<div><h2>'+esc(focus)+'</h2><small>'+(data.people.includes(focus)?'Linked character · The Expanse':'Local character · No external match')+'</small></div></div>'+
 '<div class="split"><div><label>Introduction<textarea id="note" rows="3" maxlength="600" placeholder="Write a short, spoiler-conscious introduction…">'+esc(w.notes[focus])+'</textarea></label><h3>Relationships</h3>'+
 (w.crew[focus]?btn(esc(w.ship)+' · '+esc(w.crew[focus])+' →','ship')+' '+btn('Edit role','edit:'+focus,'textlink'):btn('Add crew assignment','edit:'+focus))+
 '<h3>Portrayals</h3>'+note('No verified performer portrait in this snapshot. Initials are shown.')+'</div><div><h3>Other crew members</h3>'+
 (w.crew[focus]?Object.entries(w.crew).filter(([n])=>n!==focus).map(([n,r])=>personRow(n,r)).join('')||note('No other crew linked.'):note('Link a ship to see crewmates.'))+'</div></div>'
 return rail+'<div class="split"><div>'+heading(esc(w.ship||'Canterbury'),w.ship?btn('Edit ship','shipForm'):'<span class="badge">Suggested object</span>')+
 (w.ship?note('Spacecraft　/　Novels　·　'+(plus?'Shared example':'Local entry'))+(w.description?'<p>'+esc(w.description)+'</p>':''):
 note('Add the ice hauler from Leviathan Wakes, then link the crew from the same source.')+btn('+ Create ship','shipForm','primary'))+
 '<div class="line crewtitle"><h3>Crew <span class="count">'+Object.keys(w.crew).length+'</span></h3>'+btn('+ Add crew','add','textlink')+'</div>'+
 Object.entries(w.crew).map(([n,r])=>'<div class="line crewrow">'+personRow(n,r)+btn('Edit','edit:'+n,'textlink')+'</div>').join('')+
 (names.some(n=>!w.crew[n])?'<div class="line candidates"><strong>From the synopsis</strong>'+btn('Review together','batch','textlink')+'</div>'+
 names.map((n,i)=>w.crew[n]?'':'<div class="line crewrow">'+avatar(n)+'<div class="grow">'+esc(n)+(w.people.includes(n)?'':' <span class="badge">New</span>')+'<small>'+roles[i]+'</small></div>'+btn('Add','edit:'+n)+'</div>').join(''):'')+
 '</div><div>'+source()+note(plus?'Sample of a reviewed download. Edits stay local until you choose to contribute.':'These suggestions are prepared for this walkthrough. Nothing is extracted by AI.')+'</div></div>'
}
function stories(){
 return heading('Stories')+note('Novels　/　Leviathan Wakes')+
 '<div class="split"><div><h3>'+eventName+'</h3><label>Event explanation<textarea id="event" maxlength="700" rows="4" placeholder="What happens here?">'+esc(draft.event)+'</textarea></label>'+
 btn('Use example text','example','textlink')+
 '<h3>Edition bookmarks</h3>'+note('Book · Unmatched<br>Audiobook · '+(draft.audio||'Unmatched'))+
 btn('Set audio position','place')+' '+btn('Test companion','test','textlink')+
 note('No bookmarks were found in this snapshot. A position you enter is a simulation for this recording only.')+
 '</div>'+source()+'</div>'
}
function sources(){
 return heading('Sources')+'<div class="split"><div><h3>Canterbury crew references</h3>'+
 names.map((n,i)=>'<div class="line crewrow">'+avatar(n)+'<span class="grow">'+n+'<small>'+roles[i]+'</small></span>'+btn(draft.crew[n]?'Linked ›':'Review',draft.crew[n]?'person:'+n:'edit:'+n,'textlink')+'</div>').join('')+
 note('Crew roles come from the book synopsis. They do not establish TV roles, relationships outside this ship or exact appearances.')+btn('Review crew together','batch')+'</div>'+source()+'</div>'
}
function historyPage(){
 return heading('History')+note('This session only · '+(plus?'Tuvima+ sample':'Local'))+
 current().history.map(x=>'<h3>'+esc(x.label)+'</h3>'+note(x.rows.map(esc).join('<br>'))).join('')+
 '<h3>Starting record</h3>'+note(plus?'Illustrative shared revision · Canterbury, five crew assignments and one event.':'Library snapshot · Six linked characters, no ship or crew links.')
}
function shipForm(next){
 const w=draft
 modal(w.ship?'Edit spacecraft':'Create spacecraft',
 '<label>Name<input id="vessel" maxlength="60" value="'+esc(w.ship||'Canterbury')+'"></label><div class="line"><span>Object · Spacecraft</span><span>Novels</span></div>'+
 '<label>Description<textarea id="description" rows="3" maxlength="600">'+esc(w.ship?w.description:'An ice hauler carrying cargo from Saturn’s rings to Ceres.')+'</textarea></label>'+
 note('Source · Leviathan Wakes synopsis. Creating an entry stages it in your draft.')+
 '<div class="end">'+btn('Cancel','dismiss')+btn(w.ship?'Apply changes':'Create ship','make:'+next,'primary')+'</div>')
}
function crewForm(n){
 const role=draft.crew[n]||roles[names.indexOf(n)]||''
 modal(draft.crew[n]?'Edit crew assignment':'Add crew member',
 '<label>Character<input id="crewName" list="matches" autocomplete="off" maxlength="70" placeholder="Find or create a character" value="'+esc(n)+'" '+(draft.crew[n]?'readonly':'')+'></label>'+
 '<datalist id="matches">'+draft.people.map(v=>'<option value="'+esc(v)+'"></option>').join('')+'</datalist><small id="matchNotice"></small>'+
 '<label>Role aboard '+esc(draft.ship)+'<input maxlength="60" id="job" value="'+esc(role)+'"></label>'+
 note('Novels · Leviathan Wakes. This link appears on the character and ship pages.')+
 '<div class="end">'+(draft.crew[n]?btn('Remove link','remove:'+n,'textlink'):'')+btn('Cancel','dismiss')+btn('Apply','assign','primary')+'</div>')
 match()
}
function match(){
 const n=$('#crewName').value.trim()
 $('#matchNotice').textContent=!n?'Choose an existing character or type a new name.':draft.people.some(x=>x.toLowerCase()===n.toLowerCase())?'Existing character · The Expanse':'Will create a local character with this name.'
}
function batch(){
 const pending=names.filter(n=>!draft.crew[n])
 if(!pending.length)return modal('Crew linked',note('All five crew references have been linked.')+btn('Open ship','ship'))
 modal('Review crew assignments',note('Select the links you want to add to '+esc(draft.ship)+'. Each one also appears on the character page.')+
 pending.map(n=>'<label class="choose"><input type="checkbox" checked value="'+n+'"><span>'+n+(draft.people.includes(n)?'':' · New character')+'<small>'+roles[names.indexOf(n)]+'</small></span></label>').join('')+
 note('Source · Leviathan Wakes synopsis　/　Novels')+'<div class="end">'+btn('Cancel','dismiss')+btn('Add selected','applyBatch','primary')+'</div>')
}
function testMoment(after){
 const w=draft
 modal('Companion · Playback test',note('Leviathan Wakes · Audiobook · AI off')+
 (!w.event||!w.audio?note('Add an event explanation and a test position to preview the reveal.')+btn('Go to Stories','stories'):
 '<div class="rail">'+btn('Before bookmark','before',after?'':'chosen')+btn('At bookmark','after',after?'chosen':'')+'</div>'+
 (after?'<div class="tag">'+w.audio+' · Test position</div><h3>'+eventName+'</h3><p>'+esc(w.event)+'</p>'+
 (w.ship?btn('Explore '+esc(w.ship),'ship'):''):note('No story details revealed yet. Playback continues.')))+
 note('This test does not seek or change playback. No reading position is inferred.'))
}
function audienceForm(){
 modal('Who can see these changes?',note('Choose where to save this draft. The preview never writes to your library.')+
 ['Save for me','Save for my Library'].map((a,i)=>btn('<strong>'+a+(a===audience?' ✓':'')+'</strong><small>'+(i?'Household profiles with access to this title.':'Only this profile. Personal changes take priority.')+'</small>','scope'+i,'option')).join('')+
 (plus?btn('<strong>Contribute to Tuvima</strong><small>Preview a separate community submission.</small>','submit','option'):note('Community submissions are available in the Tuvima+ preview.')))
}
function contribute(){
 const rows=names.filter(n=>draft.crew[n]===roles[names.indexOf(n)]&&draft.ship==='Canterbury')
 modal('Contribution preview',note('Only these matching facts would be eligible for source review. Private notes and positions stay here.')+
 rows.map(n=>'<label class="choose"><input type="checkbox" value="'+n+'">'+n+' · '+esc(draft.crew[n])+'</label>').join('')+
 note('No public reference has been verified. Submission is unavailable in this offline preview.')+btn('Back','audience'))
}
function readerPage(w){
 $('#reader').innerHTML='<div class="readerTop">'+image(book,'jacket')+'<div><div class="tag">The Expanse · '+(plus?'Tuvima+ sample':'Local')+'</div><h1>'+esc(w.ship||'The Expanse')+'</h1>'+note(w.ship?'Spacecraft　·　Leviathan Wakes':'Six characters · Library snapshot')+'</div></div>'+
 '<div class="line">'+btn('Edit world','open','primary')+btn(plus?'Try local build':'See Tuvima+ example',plus?'switch0':'switch1')+'</div>'+
 '<p>'+esc(w.description)+'</p>'+heading(w.ship?'Crew':'Characters')+
 (w.ship?Object.entries(w.crew):w.people.map(n=>[n,'Character'])).map(([n,r])=>personRow(n,r)).join('')+
 (w.event?'<h3>'+eventName+'</h3><p>'+esc(w.event)+'</p>'+note('Guide entry only · No confirmed playback position'):'')+
 note('Illustrative reader view · AI off · No network or library changes. Reload to reset.')
}
function preview(){
 modal('Reader preview',note('The Expanse · Novels · '+esc(audience))+'<h3>'+esc(draft.ship||'No ship yet')+'</h3><p>'+esc(draft.description)+'</p>'+
 Object.entries(draft.crew).map(([n,r])=>personRow(n,r)).join('')+
 (draft.event?'<h3>'+eventName+'</h3><p>'+esc(draft.event)+'</p>':'')+note(draft.audio?'Simulated audio bookmark · '+draft.audio:'Live companion · No confirmed positions. No scene details will appear automatically.')+btn('Back to editor','dismiss'))
}
function act(key){
 const k=key.split(':')[0],v=key.slice(k.length+1)
 if(k==='attach'){
  const at=$('#position').value.trim()
  if(!/^\d\d:[0-5]\d:[0-5]\d$/.test(at))return $('#timeError').textContent='Enter hours, minutes and seconds as HH:MM:SS.'
  draft.audio=at
 }
 if(k==='detach')draft.audio=null
 if(k==='assign'){
  let n=$('#crewName').value.trim(),r=$('#job').value.trim()
  if(!n||!r||Object.hasOwn(Object.prototype,n)){ $('#matchNotice').textContent='Enter a valid name and role.';return}
  n=draft.people.find(x=>x.toLowerCase()===n.toLowerCase())||n
  if(!draft.people.includes(n))draft.people.push(n)
  draft.crew[n]=r
 }
 if(k==='make'){
  if(!$('#vessel').value.trim())return $('#vessel').focus()
  draft.ship=$('#vessel').value.trim();draft.description=$('#description').value.trim()
 }
 if(k==='applyBatch')for(const el of $$('.choose input:checked')){
  const n=el.value
  if(!draft.people.includes(n))draft.people.push(n)
  draft.crew[n]=roles[names.indexOf(n)]
 }
 if(k==='scope0'||k==='scope1'){
  const target=k==='scope1'?'Save for my Library':'Save for me'
  if(target!==audience&&changes().length&&JSON.stringify(saved())!==JSON.stringify(current().saved[target]||current().saved['Save for my Library']||current().base))
   return modal('Different saved versions',note('Save or discard this draft before switching audiences. This keeps private changes out of the household copy.')+btn('Return','dismiss'))
  const dirty=changes().length
  audience=target
  if(!dirty)draft=clone(saved())
  if(!draft.people.includes(focus))focus=''
 }
 if(promptBox.open)promptBox.close()
 if(k==='dismiss')return
 if(k==='test'||k==='before'||k==='after')return testMoment(k==='after')
 if(k==='place')return modal('Simulate an audio bookmark',note('Leviathan Wakes · Jefferson Mays. Choose a test time on the whole recording.')+
 '<label>Position<input id="position" placeholder="HH:MM:SS" maxlength="8" value="'+(draft.audio||'')+'"></label><small role="status" id="timeError"></small><div class="end">'+(draft.audio?btn('Detach','detach'):'')+btn('Cancel','dismiss')+btn('Use test time','attach','primary')+'</div>')
 if(k==='switch0'||k==='switch1'){
  if(plus===(k==='switch1'))return
  return guard('use:'+k.slice(-1))
 }
 if(k==='use'){plus=v==='1';audience='Save for me';return openEdit()}
 if(k==='save'){
  const rows=changes()
  if(!rows.length)return
  return modal('Review changes',note(esc(audience)+' · Preview session only')+'<ul>'+rows.map(x=>'<li>'+esc(x)+'</li>').join('')+
  note('Nothing will be published or written to your library.')+'<div class="end">'+btn('Back','dismiss')+btn('Save preview','commit','primary')+'</div>')
 }
 if(k==='commit'){
  current().history.unshift({label:audience,rows:changes()})
  current().saved[audience]=clone(draft)
  return act('close')
 }
 if(k==='close'){draft=clone(saved());root.close();return readerPage(saved())}
 if(k==='reset')return openEdit()
 if(k==='open')return openEdit()
 if(k==='preview')return preview()
 if(k==='audience')return audienceForm()
 if(k==='submit')return contribute()
 if(k==='people')return modal('Characters',draft.people.map(n=>personRow(n,draft.crew[n]||'Character')).join(''))
 if(k==='objects')return modal('Objects',btn(esc(draft.ship||'+ Create spacecraft'),draft.ship?'ship':'shipForm','option'))
 if(k==='book'){
  const b=data.books[+v]
  return modal(esc(b.name),b.formats.map(f=>'<div class="sourcebook">'+(f.art?'<img class="cover" alt="" src="'+f.art+'">':'')+'<strong>'+f.kind+'</strong></div>').join('')+note('No verified event positions in this snapshot.')+btn('Back','dismiss'))
 }
 if(k==='shipForm')return shipForm('')
 if(['batch','add','edit'].includes(k)){
  if(!draft.ship)return shipForm(key)
  return k==='batch'?batch():crewForm(v)
 }
 if(k==='make'&&v){render();return act(v)}
 if(k==='remove')delete draft.crew[v]
 if(k==='example'){draft.event=eventText}
 if(k==='person'){if(!root.open)return openEdit('World',v);focus=v;page='World'}
 if(k==='media'||k==='stories'||k==='sources')page=k[0].toUpperCase()+k.slice(1)
 if(['ship','make','assign','applyBatch','remove'].includes(k)){page='World';focus=''}
 render()
}
function tab(i){page=tabNames[i];render();$$('[role=tab]')[i].focus()}
document.addEventListener('click',e=>{
 const b=e.target.closest('button')
 if(!b)return
 if(b.dataset.do)return act(b.dataset.do)
 if(b.matches('[role=tab]'))return tab($$('[role=tab]').indexOf(b))
 if(b.matches('.tl-editor-window__save'))act('save')
 if(b.matches('.tl-editor-window__cancel'))guard('reset')
 if(b.matches('.tl-editor-window__close'))guard('close')
})
root.addEventListener('cancel',e=>{e.preventDefault();guard('close')})
document.addEventListener('keydown',e=>{
 if(!e.target.matches('[role=tab]'))return
 const d={ArrowUp:-1,ArrowLeft:-1,ArrowDown:1,ArrowRight:1}[e.key]
 if(d){e.preventDefault();tab((tabNames.indexOf(page)+d+6)%6)}
})
document.addEventListener('input',e=>{
 if(e.target.id==='crewName')return match()
 if(e.target.id==='note')draft.notes[focus]=e.target.value
 if(e.target.id==='event')draft.event=e.target.value
 footer()
})
if(cover(book))document.documentElement.style.setProperty('--art','url('+cover(book)+')')
if(plus){draft=clone(saved());readerPage(draft)}else openEdit()
