import { test } from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { join } from 'node:path';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { review, snapshot, stage } from '../../tools/kobo-notebook.mjs';

function fixture(t) {
  const dir = mkdtempSync(join(tmpdir(), 'kobo-test-'));
  const book = join(dir, 'one.epub');
  const output = join(dir, 'preview.sqlite');
  writeFileSync(book, 'original');
  const db = new DatabaseSync(':memory:');
  t.after(() => { db.close(); rmSync(dir, {recursive:true}); });
  db.exec(`
    CREATE TABLE content(ContentID,ContentType,Title,ReadStatus,___PercentRead,ChapterIDBookmarked);
    INSERT INTO content VALUES('file:///mnt/onboard/one.epub',6,'One',1,37,'chapter1');
    CREATE TABLE ShelfContent(ContentId,ShelfName,_IsDeleted);
    INSERT INTO ShelfContent VALUES('file:///mnt/onboard/one.epub','Reading',0),('file:///mnt/onboard/one.epub','Gone',1);
    CREATE TABLE Bookmark(VolumeID,BookmarkID,Text,Annotation,StartContainerPath,EndContainerPath,StartOffset,EndOffset,DateModified,Hidden);
    INSERT INTO Bookmark VALUES
      ('file:///mnt/onboard/one.epub','a','Again','First','x','y',1,2,'today',0),
      ('file:///mnt/onboard/one.epub','b','Again','Second','z','w',1,2,'today','false'),
      ('file:///mnt/onboard/one.epub','c','Private','Gone','x','y',1,2,'today','true'),
      ('file:///mnt/onboard/two.epub','d','Other','Other','x','y',1,2,'today',0);
  `);
  return {db, book, output, args:[db,'one.epub',book]};
}

const edited = id => [{original:{source:'Kobo', externalId:id}, details:{note:'Revised'}}];

test('native snapshot is per book, preserves distinct highlights, active shelves and progress', async t => {
  const {args} = fixture(t);
  const view = await snapshot(...args);
  assert.deepEqual(view, await snapshot(...args));
  assert.deepEqual(view.shelves, ['Reading']);
  assert.equal(view.progress.percent,37);
  assert.deepEqual(view.entries.map(e=>e.note),['First','Second']);
  assert.notEqual(view.entries[0].id,view.entries[1].id);
});

test('review and staging respect the original device copy even if the selected Library file changed', async t => {
  const {args, output} = fixture(t);
  const before = await snapshot(...args);
  const edits = edited(before.entries[0].id);
  edits[0].originalHash = '0'.repeat(64);
  edits[0].original.contentHash = edits[0].originalHash;
  assert.throws(() => review(before, before, edits));
  await assert.rejects(stage(...args, edits, output));
  edits[0].original.contentHash = before.sha;
  edits[0].originalHash = before.sha;
  assert.equal(review(before, before, edits).notes.outgoing, 1);
  assert.equal(await stage(...args, edits, output), 1);
  assert.deepEqual(before, await snapshot(...args));
});

test('Notebook returns a selected edit to a new copy only, preserving all other records', async t => {
  const {args, output} = fixture(t);
  const before = await snapshot(...args);
  const edits = edited(before.entries[1].id);
  assert.equal(await stage(...args, edits, output),1);
  assert.deepEqual(before,await snapshot(...args));
  const copy = new DatabaseSync(output,{readOnly:true});
  try {
    assert.deepEqual(copy.prepare('SELECT Annotation FROM Bookmark ORDER BY BookmarkID').all().map(b=>b.Annotation),
      ['First','Revised','Gone','Other']);
    assert.deepEqual((await snapshot(copy,...args.slice(1))).progress,before.progress);
  } finally { copy.close(); }
  await assert.rejects(stage(...args, edits, output));
});

test('offline review retains missing notes and shelves and flags two-sided edits without logging text', async t=>{
  const {args,db}=fixture(t);
  const before=await snapshot(...args);
  const edits=edited(before.entries[0].id);
  assert.equal(review(before,before,edits).notes.outgoing,1);
  db.exec("UPDATE Bookmark SET Annotation='Different' WHERE BookmarkID='a'; DELETE FROM Bookmark WHERE BookmarkID='b'; DELETE FROM ShelfContent; UPDATE content SET ___PercentRead=8");
  const current=await snapshot(...args);
  const result=review(before,current,edits);
  assert.ok(result.requireReview && result.progressChanged);
  assert.equal(result.shelves.missing,1);
  assert.equal(result.notes.conflict,1);
  assert.equal(result.notes.missing,1);
  assert.doesNotMatch(JSON.stringify(result),/Different|Revised|Reading|one.epub/);
  assert.throws(()=>review(before,{...current,sha:'replacement'},edits));
  assert.throws(()=>review(before,{...current,volumeKey:'other'},edits));
  assert.throws(()=>review(before,current,[...edits,...edits]));
  db.exec("UPDATE Bookmark SET Annotation='Revised'");
  assert.equal(review(before,await snapshot(...args),edits).notes.converged,1);
});

test('stale, ambiguous, missing or replaced copies never receive an edit',async t=>{
  const {args,db,book,output}=fixture(t);
  const edits=edited((await snapshot(...args)).entries[0].id);
  await assert.rejects(stage(...args,[...edits,...edits],output));
  writeFileSync(book,'revised');
  await assert.rejects(stage(...args,edits,output));
  writeFileSync(book,'original');
  db.exec("UPDATE Bookmark SET Annotation='Changed' WHERE BookmarkID='a'");
  await assert.rejects(stage(...args,edits,output));
  db.exec("DELETE FROM Bookmark WHERE BookmarkID='a'");
  await assert.rejects(stage(...args,edits,output));
  await assert.rejects(snapshot(db,'../one.epub',book));
});
