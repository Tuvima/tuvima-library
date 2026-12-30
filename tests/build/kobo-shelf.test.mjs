import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { syncShelf, selectedPage } from '../../tools/kobo-shelf.mjs';

const base = 'https://library.invalid/home/reader-catalog/opds';
const feed = '12345678-0123-4567-89ab-0123456789ab';
const id = '12345678-0123-4567-89ab-0123456789ac';
function page(next = false) {
  return `<feed xmlns="http://www.w3.org/2005/Atom"><id>urn:uuid:${feed}</id><title>Reader shelf</title>
  ${next ? '<link rel="next" href="opds?shelf=selected&amp;after='+id+'" />' : ''}
  <entry><id>urn:uuid:${id}</id><title>Volume</title>
  <link rel="http://opds-spec.org/acquisition" href="${id}/file.pdf" type="application/pdf" /></entry></feed>`;
}
function device(t) {
  const root = mkdtempSync(join(tmpdir(),'kobo-shelf-'));
  t.after(()=>rmSync(root,{recursive:true}));
  mkdirSync(join(root,'.kobo'));
  writeFileSync(join(root,'.kobo','KoboReader.sqlite'),'untouched');
  return root;
}
function server(data, size = data.length) {
  return async (url,options) => {
    assert.equal(options.redirect,'error');
    assert.ok(options.headers.Authorization.startsWith('Basic '));
    if (url.href === base+'?shelf=selected') return new Response(page(true));
    if (url.href === base+'?shelf=selected&after='+id) return new Response(page());
    assert.equal(url.href,base.replace('/opds','/'+id+'/file.pdf'));
    return new Response(data,{headers:{'content-length':String(size)}});
  };
}
test('selected shelf handles pagination, repeated books and replacements without overwriting', async t=>{
  const mount=device(t);
  const sync = data=>syncShelf(base,'sample',mount,server(data));
  assert.equal((await sync('%PDF-1')).copied,1);
  assert.equal((await sync('%PDF-1')).unchanged,1);
  assert.equal((await sync('%PDF-2')).different,1);
  assert.equal(readFileSync(join(mount,'Tuvima',feed,id+'.pdf'),'utf8'),'%PDF-1');
  assert.equal(readFileSync(join(mount,'.kobo','KoboReader.sqlite'),'utf8'),'untouched');
});
test('truncation, invalid content and revocation leave no publication or partial file',async t=>{
  const root=device(t);
  for (const send of [server('%PDF-1',25),server('error!'),async()=>new Response('',{status:401})]) {
    await assert.rejects(syncShelf(base,'sample',root,send));
  }
  assert.deepEqual(readdirSync(join(root,'Tuvima',feed)),[]);
});
test('only same-origin selected shelf links are accepted',async t=>{
  assert.throws(()=>selectedPage(page().replace('Reader shelf','Library')));
  assert.throws(()=>selectedPage(page().replace(id+'/file.pdf','https://other.invalid/a')));
  assert.throws(()=>selectedPage(page(true).replace('opds?shelf=selected','opds?all=1')));
  await assert.rejects(syncShelf(base.replace('https','http'),'sample',device(t),server('%PDF-1')));
});
