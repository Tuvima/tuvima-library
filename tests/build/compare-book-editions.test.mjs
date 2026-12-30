import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { compare } from '../../tools/compare-book-editions.mjs';

const sample = JSON.parse(readFileSync(new URL('../../engineering/validation/book-edition-observations.json',import.meta.url)));
test('reviewed public records disagree on lengths even with matching print ISBNs',()=>{
  const { rows, disagreements, coverage } = compare(sample);
  assert.deepEqual(disagreements,['clean','volume-1','volume-2']);
  assert.deepEqual(rows.filter(r=>r.length==='agrees').map(r=>r.source),['google_books']);
  assert.equal(rows.filter(r=>r.length==='conflict').length,1);
  assert.equal(rows.filter(r=>r.length==='unverified').length,4);
  assert.equal(rows.filter(r=>r.series==='agrees').length,2);
  assert.equal(rows.find(r=>r.source==='apple_api').length,'withheld');
  assert.equal(rows.filter(r=>r.subjects==='review').length,1);
  assert.ok(coverage.find(r=>r.source==='kobo').observed===0);
  assert.ok(rows.every(r=>r.cover==='unverified'));
  for (const source of coverage) {
    for (const counts of Object.values(source.fields)) {
      assert.equal(Object.values(counts).reduce((a,b)=>a+b),sample.targets.length);
    }
  }
  assert.equal(coverage.find(s=>s.source==='openlibrary').fields.length.rejected,1);
  assert.equal(coverage.find(s=>s.source==='google_books').fields.length.uncertain,2);
  assert.equal(coverage.find(s=>s.source==='audnexus').fields.cover.unobserved,3);
});

test('no inferred edition, bridge, artwork or synopsis credit from a work or a retail blurb',()=>{
  const row=sample.observations[0];
  const run=o=>compare({targets:sample.targets,observations:[{...row,...o}]}).rows[0];
  for(const fields of [{format:'ebook'},{work:'Q501514'},{isbn:'9780786838653'}]) {
    const result=run({...fields,legibleAt175:true,correctJacket:true,jacketReviewed:true,width:400,height:650});
    assert.equal(result.length,'withheld');
    assert.equal(result.cover,'unverified');
  }
  const ok=run({work:'Q190192',jacketReviewed:true,legibleAt175:true,correctJacket:true,width:450,height:690,spoilerReviewed:true});
  assert.equal(ok.cover,'reviewed');
  assert.equal(ok.bridge,'work-confirmed');
  assert.equal(ok.synopsis,'promotional');
  assert.throws(()=>run({isbn:'9780441013590'}));
  assert.throws(()=>compare({targets:sample.targets,observations:[row,row]}));
  assert.ok(!JSON.stringify(run({description:'Private words'})).includes('Private words'));
});

test('publisher lengths are specific to the verified ebook', () => {
  const target = { id: 'messiah', isbn: '9781101157879', format: 'ebook' };
  const run = (changes, overrides = {}) => compare({
    targets: [{...target, ...overrides}],
    observations: [{...target, source: 'apple_api', pages: 336, ...changes}],
  }).rows[0];
  assert.equal(run({}).length, 'agrees');
  assert.equal(run({ pages: 288 }).length, 'conflict');
  assert.equal(run({ isbn: '9780593548448' }).length, 'withheld');
  assert.throws(() => run({}, { format: 'print' }));
  assert.throws(() => run({}, { pages: 288 }));
});

test('a work-level Wikidata page count cannot qualify an ebook length', () => {
  const target = { id: 'hail', isbn: '9780593135211', format: 'ebook' };
  const run = fields => compare({
    targets: [target],
    observations: [{ ...target, source: 'wikidata', work: 'Q106852836', pages: 496, ...fields }],
  }).rows[0];
  assert.equal(run({}).length, 'withheld');
  assert.equal(run({ edition: 'Q106852836' }).identity, 'wrong-edition');
  assert.equal(run({ edition: 'Q107545754' }).length, 'agrees');
});
