const {test} = require('node:test');
const assert = require('node:assert/strict');
const {chooseBackdrop, planCrop, sceneProfile, excludedRegions, textRegions} = require('./policy.cjs');

const energy = new Float64Array(240).fill(1/240);
function crop(faces=[], regions=[]) {
  return planCrop({faces, regions, energy, dark:0, subject:{strength:0}});
}

test('keep the shared artwork even when a different crop scores higher', () => {
  const preferred = {key:'shared', lettering:true, crop:{score:1}};
  const other = {key:'extra', lettering:false, crop:{score:9}};
  assert.equal(chooseBackdrop([other,preferred], 'shared'), preferred);
  const blocked = {...preferred,crop:null};
  assert.equal(chooseBackdrop([blocked,other], 'shared'), other);
  assert.equal(chooseBackdrop([blocked], 'shared'), null);
});

test('a centered title across the frame leaves no usable crop', () => {
  assert.equal(crop([], [{x:.18,w:.64}]),null);
});

test('a short prefix and a padded side logo stay outside the visible frame', () => {
  const regions = excludedRegions([{x:.48,w:.05,y:.4,h:.06},{x:.54,w:.38,y:.4,h:.06}]);
  assert.equal(regions.length,2);
  const result = crop([{x:.14,w:.15}],regions);
  assert.ok(result.left+result.width <= .44);
  assert.ok(result.left<=.14 && result.left+result.width>=.29);
  assert.ok(Math.abs(result.focus*(1-result.width)/100-result.left)<1e-8);
});

test('decline an empty view or a crop that would remove the only face', () => {
  assert.equal(crop([{x:.67,w:.12}],[{x:.64,w:.3}]),null);
  const blank = sceneProfile(new Uint8Array(240*135),240,135);
  assert.equal(planCrop({...blank,faces:[],regions:[]}),null);
});

test('isolated figures on a low-detail background stay in view', () => {
  const pixels = new Uint8Array(240*135).fill(215);
  for(let y=22;y<117;y++) pixels.fill(20,y*240+198,y*240+208);
  const result=planCrop({...sceneProfile(pixels,240,135),faces:[],regions:[]});
  assert.ok(result.left < 198/240 && result.left+result.width > 208/240);
});

test('a word core is detected without OCR characters, and expanded at both ends', () => {
  const bytes=new Uint8Array(320*192);
  for(let y=50;y<63;y++) bytes.fill(225,y*320+65,y*320+215);
  const [region]=textRegions(bytes,320,192);
  assert.ok(region.x-region.pad < 65/320 && region.x+region.w+region.pad > 215/320);
});
