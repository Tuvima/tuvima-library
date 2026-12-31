// Local bridge for sideloaded books. Input is always read-only. Never replace a reader database.
import { DatabaseSync, backup } from 'node:sqlite';
import { createHash } from 'node:crypto';
import { closeSync, createReadStream, openSync, readFileSync, realpathSync, statSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const digest = value => createHash('sha256').update(JSON.stringify(value)).digest('hex');
const check = ok => { if (!ok) throw new Error('Unsupported or ambiguous Kobo snapshot'); };
const visible = "lower(coalesce(cast(Hidden as text),'false')) in ('false','0')";
const prefix = 'file:///mnt/onboard/';
const max = 2 * 1024 * 1024;

// Older exports have only the versioned external ID. New imports also carry the
// original device file's digest, even if Library now has a different copy.
function noteId(item, sha) {
  const { contentHash, externalId } = item.original;
  if (contentHash != null) check(typeof contentHash === 'string' && contentHash.toLowerCase() === sha);
  return externalId;
}

async function fileHash(file) {
  check(statSync(file).isFile());
  const hash = createHash('sha256');
  for await (const bytes of createReadStream(file)) hash.update(bytes);
  return hash.digest('hex');
}

export async function snapshot(db, relative, book) {
  check(typeof relative === 'string' && /\.(epub|pdf)$/i.test(relative)
    && !relative.split('/').some(x => !x || x === '.' || x === '..') && !/[\\\x00-\x1f]/.test(relative));
  check(realpathSync(book).replaceAll('\\','/').endsWith('/' + relative));
  const volume = prefix + relative;
  const rows = db.prepare('SELECT Title, ReadStatus, ___PercentRead, ChapterIDBookmarked FROM content WHERE ContentID=? AND ContentType=6 LIMIT 2').all(volume);
  check(rows.length === 1);
  const row = rows[0];
  const sha = await fileHash(book);
  const title = row.Title;
  check(typeof title === 'string' && title.length > 0 && title.length <= 500);
  const ids = new Set();
  const entries = db.prepare('SELECT BookmarkID, Text, Annotation, StartContainerPath, EndContainerPath, StartOffset, EndOffset, DateModified FROM Bookmark WHERE VolumeID=? AND ' + visible + ' ORDER BY BookmarkID LIMIT 501')
    .all(volume).map(b => {
      check(typeof b.BookmarkID === 'string' && b.BookmarkID && !ids.has(b.BookmarkID));
      ids.add(b.BookmarkID);
      const text = b.Text ?? '', note = b.Annotation ?? '';
      const start = b.StartContainerPath ?? '', end = b.EndContainerPath ?? '';
      check([text,note,start,end].every(x => typeof x === 'string') && text.length <= 4000
        && note.length <= 4000 && start.length + end.length <= 3900);
      const key = digest([sha, relative, b.BookmarkID]);
      const version = digest([key,text,note,start,end,b.StartOffset,b.EndOffset,b.DateModified]);
      return { id: key + '.' + version, text, note, pos0: start, pos1: end,
        startOffset: b.StartOffset, endOffset: b.EndOffset };
    });
  check(entries.length <= 500);
  const progress = { percent: row.___PercentRead, status: row.ReadStatus,
    chapter: row.ChapterIDBookmarked?.replace(volume, '') ?? null };
  const shelves = db.prepare("SELECT DISTINCT ShelfName FROM ShelfContent WHERE ContentId=? AND lower(cast(_IsDeleted as text)) in ('0','false') ORDER BY ShelfName LIMIT 501").all(volume).map(s => s.ShelfName);
  check(shelves.length <= 500);
  return { format: 'tuvima-kobo-1', sha, volumeKey: digest(volume), title, entries, progress, shelves };
}

// Compare a saved import with a fresh copy. A missing row is never a deletion instruction.
// The output contains only counts and decisions. No paths, titles, positions or text.
export function review(previous, current, notebook) {
  check(previous?.format === 'tuvima-kobo-1' && current?.format === previous.format &&
    previous.sha === current.sha && previous.volumeKey && current.volumeKey === previous.volumeKey);
  check(Array.isArray(notebook) && notebook.length <= 5000);
  function index(view) {
    check(Array.isArray(view.entries) && view.entries.length <= 500 && Array.isArray(view.shelves));
    const map = new Map();
    for (const entry of view.entries) {
      check(/^[a-f0-9]{64}\.[a-f0-9]{64}$/.test(entry.id));
      const key = entry.id.slice(0,64);
      check(!map.has(key));
      map.set(key,entry);
    }
    return map;
  }
  const before = index(previous), after = index(current);
  const edits = new Map();
  for (const item of notebook) {
    if (item?.original?.source !== 'Kobo') continue;
    const id = noteId(item, previous.sha);
    check(typeof id === 'string' && before.get(id.slice(0,64))?.id === id && !edits.has(id));
    edits.set(id,item.details?.note ?? '');
  }
  const notes = { unchanged:0, incoming:0, outgoing:0, conflict:0, missing:0, converged:0 };
  for (const [key,prior] of before) {
    const next = after.get(key);
    const changed = edits.has(prior.id) && edits.get(prior.id) !== prior.note;
    if (!next) notes.missing++;
    else if (!changed) notes[next.id === prior.id ? 'unchanged' : 'incoming']++;
    else if (edits.get(prior.id) === next.note) notes.converged++;
    else if (!edits.get(prior.id)?.trim() || next.id !== prior.id) notes.conflict++;
    else notes.outgoing++;
  }
  for (const key of after.keys()) if (!before.has(key)) notes.incoming++;
  const shelves = { added:current.shelves.filter(s=>!previous.shelves.includes(s)).length,
    missing:previous.shelves.filter(s=>!current.shelves.includes(s)).length };
  return { notes, shelves, progressChanged:digest(previous.progress)!==digest(current.progress),
    requireReview:!!(notes.conflict || notes.missing || shelves.missing) };
}

// Reconcile only explicit edited notes on existing, still-visible highlights. Never manufacture anchors.
export async function stage(source, relative, book, exported, output) {
  check(Array.isArray(exported) && exported.length <= 5000);
  const original = await snapshot(source, relative, book);
  const edits = new Map();
  for (const item of exported) {
    if (item?.original?.source !== 'Kobo') continue;
    const id = noteId(item, original.sha);
    const note = item.details?.note;
    if (note == null || note === original.entries.find(e => e.id === id)?.note) continue;
    check(typeof note === 'string' && note.trim() && note.length <= 4000 && !edits.has(id));
    edits.set(id, note);
  }
  check(edits.size && [...edits.keys()].every(id => original.entries.some(e => e.id === id)));
  check(!/KoboReader\.sqlite$/i.test(output) && !/[/\\]\.kobo[/\\]/i.test(resolve(output))
    && !/[/\\]\.kobo([/\\]|$)/i.test(realpathSync(dirname(output))));
  closeSync(openSync(output, 'wx', 0o600));
  await backup(source, output);
  const db = new DatabaseSync(output);
  try {
    db.exec('PRAGMA trusted_schema=OFF; BEGIN IMMEDIATE');
    check(!db.prepare("SELECT 1 FROM sqlite_schema WHERE type='trigger' AND lower(tbl_name)='bookmark'").get());
    check(db.prepare("SELECT type FROM sqlite_schema WHERE lower(name)='bookmark'").get()?.type === 'table');
    const current = await snapshot(db, relative, book);
    check(digest(current) === digest(original));
    const ids = db.prepare('SELECT BookmarkID FROM Bookmark WHERE VolumeID=? AND ' + visible + ' ORDER BY BookmarkID').all(prefix + relative);
    const update = db.prepare('UPDATE Bookmark SET Annotation=?, DateModified=? WHERE VolumeID=? AND BookmarkID=? AND ' + visible);
    for (const [i, e] of current.entries.entries()) {
      if (edits.has(e.id)) check(update.run(edits.get(e.id), new Date().toISOString(), prefix + relative, ids[i].BookmarkID).changes === 1);
    }
    check(db.prepare('PRAGMA quick_check').get().quick_check === 'ok');
    db.exec('COMMIT');
    return edits.size;
  } finally { db.close(); }
}

async function run([command, input, relative, book, output, notebook]) {
  check(['export','stage','review'].includes(command));
  const db = new DatabaseSync(input, {readOnly:true});
  try {
    db.exec('PRAGMA trusted_schema=OFF; PRAGMA query_only=ON');
    if (command === 'export') {
      const data = await snapshot(db, relative, book);
      const json = JSON.stringify(data);
      check(Buffer.byteLength(json) <= max);
      writeFileSync(output, json, {flag:'wx', mode:0o600});
      console.log('Exported entries:', data.entries.length);
    } else if (command === 'review') {
      check(statSync(output).size <= max && statSync(notebook).size <= max * 16);
      const result = review(JSON.parse(readFileSync(output,'utf8')), await snapshot(db,relative,book),
        JSON.parse(readFileSync(notebook,'utf8')));
      console.log(JSON.stringify(result));
      if (result.requireReview) process.exitCode = 2;
    } else {
      check(statSync(notebook).size <= max * 16);
      const count = await stage(db, relative, book, JSON.parse(readFileSync(notebook, 'utf8')), output);
      console.log('Staged edits:', count);
    }
  } finally { db.close(); }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  run(process.argv.slice(2)).catch(() => {
    console.error('Kobo exchange stopped. Check the snapshot, edition, notes and new output path. Discard incomplete output.');
    process.exitCode = 1;
  });
}
