import test from 'node:test';
import { createHash } from 'node:crypto';
import assert from 'node:assert/strict';
import { mkdtempSync, mkdirSync, writeFileSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { syncShelf, syncFolder, selectedPage } from '../../tools/kobo-shelf.mjs';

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

test('repeat sync verifies local bytes without redownloading across pages',async t=>{
  const root=device(t);
  const data=Buffer.concat([Buffer.from('%PDF-1.7\n'),Buffer.alloc(1024*1024+37),Buffer.from('%%EOF')]);
  const tag=JSON.stringify(createHash('sha256').update(data).digest('hex'));
  const full=server(data);
  let transfers=0;
  const send=async (url, options)=>{
    if (!url.href.endsWith('/file.pdf')) return full(url,options);
    if (options.headers['If-None-Match']===tag) return new Response(null,{status:304,headers:{etag:tag}});
    transfers++;
    return full(url,options);
  };
  await syncShelf(base,'sample',root,send);
  assert.equal((await syncShelf(base,'sample',root,send)).unchanged,1);
  assert.equal(transfers,1);
  await assert.rejects(syncShelf(base,'sample',root,(url,options)=>url.href.endsWith('/file.pdf')
    ? new Response(null,{status:304,headers:{etag:'"stale"'}}) : full(url,options)));
  const path=join(root,'Tuvima',feed,id+'.pdf');
  const edited=Buffer.from(data);
  edited[512*1024]=1;
  writeFileSync(path,edited);
  assert.equal((await syncShelf(base,'sample',root,send)).different,1);
  assert.equal(transfers,2);
  assert.deepEqual(readFileSync(path),edited);
});

test('explicit folder handoff adds comics without widening the Kobo format list', async t=>{
  const root=mkdtempSync(join(tmpdir(),'reader-folder-'));
  t.after(()=>rmSync(root,{recursive:true}));
  const catalog=page().replace('file.pdf','file.cbz').replace('application/pdf','application/vnd.comicbook+zip');
  const data=Buffer.from([80,75,3,4,0,0]);
  const send=async url=>url.href===base+'?shelf=selected' ? new Response(catalog) :
    new Response(data,{headers:{'content-length':String(data.length)}});
  assert.equal(selectedPage(catalog).books.length,0);
  await assert.rejects(syncShelf(base,'sample',root,send));
  assert.equal((await syncFolder(base,'sample',root,send)).copied,1);
  assert.deepEqual(readFileSync(join(root,'Tuvima',feed,id+'.cbz')),data);
});
