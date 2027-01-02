import assert from 'node:assert/strict';
import { test } from 'node:test';
import { randomBytes, createHash } from 'node:crypto';
import { createServer } from 'node:http';
import { once } from 'node:events';
import { wireless, listener } from '../../tools/kobo-wireless.mjs';
import { sample } from '../../tools/reading-sample.mjs';

const content = sample().files.get('Ledger.epub');
const catalog = 'https://library.test/base/reader-catalog/opds';
const origin = 'https://private.test:8443';
const secret = randomBytes(32).toString('base64url');
const password = randomBytes(20).toString('hex');
const feed = '12345678-abcd-4321-9876-123456789abc';
const asset = '12345678-abcd-4321-9876-123456789abd';
const path = '/' + secret + '/v1/';
function setup(capture = false) {
  const mock = {tag:'"aba-123"', selected:true, saved:[], calls:0};
  mock.handle = wireless({catalog, origin, password, secret,
    saveProgress:capture ? item => mock.saved.push(item) : undefined}, async (url, options) => {
    mock.calls++;
    assert.equal(options.redirect,'error');
    assert.equal(options.headers.Authorization,'Basic ' + Buffer.from('tuvima:' + password).toString('base64'));
    assert.equal(options.headers.cookie,undefined);
    if (mock.revoked) return new Response(null,{status:401});
    if (url.href === catalog + '?shelf=selected') {
      const entry = '<entry><id>urn:uuid:' + asset + '</id><title>Sea &amp; Sky</title>' +
        '<author><name>Mira Lake</name></author><updated>2026-01-01T00:00:00Z</updated>' +
        '<link rel="http://opds-spec.org/acquisition" href="' + asset + '/file.epub" /></entry>';
      return new Response('<feed xmlns="http://www.w3.org/2005/Atom"><id>urn:uuid:' + feed +
        '</id><title>Reader shelf</title>' + (mock.selected ? entry : '') + '</feed>');
    }
    assert.equal(url.href,catalog.replace('opds',asset + '/file.epub'));
    const headers = {'content-length':String(content.length),etag:mock.tag};
    if (options.method === 'HEAD') return new Response(null,{headers});
    assert.equal(options.headers['If-Match'],mock.tag);
    if (options.headers.Range) return new Response(content.subarray(0,8),
      {status:206,headers:{...headers,'content-length':'8','content-range':'bytes 0-7/' + content.length}});
    if (mock.race) headers.etag = '"abc-987"';
    return new Response(content,{headers});
  });
  mock.sync = token => mock.handle('GET',path+'library/sync',{'x-kobo-synctoken':token});
  return mock;
}

test('native initialization, shelf membership, metadata and unchanged sync use only the paired catalog',async () => {
  const m = setup();
  assert.equal((await m.handle('GET',path.replace(secret,'z'.repeat(43))+'initialization')).status,404);
  assert.equal(m.calls,0);
  const init = await (await m.handle('GET',path+'initialization',{cookie:'not forwarded'})).json();
  assert.equal(init.Resources.library_sync,origin+path+'library/sync');
  assert.equal(init.Resources.reading_state,undefined);
  const first = await m.sync();
  const token = first.headers.get('x-kobo-synctoken');
  const [added,collection] = await first.json();
  const book = added.NewEntitlement.BookMetadata;
  assert.equal(book.Title,'Sea & Sky');
  assert.deepEqual(book.Contributors,['Mira Lake']);
  assert.equal(collection.NewTag.Tag.Items[0].RevisionId,book.RevisionId);
  assert.ok(!JSON.stringify(added).includes(password));
  const meta = await m.handle('GET',path+'library/'+book.RevisionId+'/metadata');
  assert.deepEqual(await meta.json(),[book]);
  assert.deepEqual(await (await m.sync(token)).json(),[]);
  m.tag = '"cdf-999"';
  const [replacement] = await (await m.sync(token)).json();
  assert.notEqual(replacement.NewEntitlement.BookMetadata.RevisionId,book.RevisionId);
  assert.equal((await m.handle('GET',new URL(book.DownloadUrls[0].Url).pathname)).status,404);
});

test('range transfer, changed bytes, removed shelf entry and revocation all recheck access', async () => {
  const m = setup();
  const [entry] = await (await m.sync()).json();
  const file = new URL(entry.NewEntitlement.BookMetadata.DownloadUrls[0].Url).pathname;
  const range = await m.handle('GET',file,{range:'bytes=0-7'});
  assert.equal(range.status,206);
  assert.deepEqual(Buffer.from(await range.arrayBuffer()),content.subarray(0,8));
  m.race = true;
  assert.equal((await m.handle('GET',file)).status,404);
  m.selected = false;
  assert.equal((await m.handle('GET',file)).status,404);
  assert.deepEqual(await (await m.sync()).json(),[]);
  m.revoked = true;
  await assert.rejects(m.handle('GET',file));
});

test('progress staging requires explicit capture and a matching full transfer',async () => {
  const m = setup(true);
  const [entry] = await (await m.sync()).json();
  const book = entry.NewEntitlement.BookMetadata;
  const file = new URL(book.DownloadUrls[0].Url).pathname;
  const stage = percent => m.handle('PUT',path+'library/'+book.RevisionId+'/state',{},async () => ({
    ReadingStates:[{CurrentBookmark:{ProgressPercent:percent},StatusInfo:{Status:'Reading'}}]
  }));
  await (await m.handle('GET',file,{range:'bytes=0-7'})).arrayBuffer();
  assert.equal((await stage(10)).status,404);
  await (await m.handle('GET',file)).arrayBuffer();
  assert.equal((await stage(101)).status,400);
  assert.equal((await stage(42.5)).status,200);
  assert.deepEqual(m.saved,[{format:'tuvima-kobo-1', title:'Sea & Sky',
    sha:createHash('sha256').update(content).digest('hex'), progress:{percent:42.5,status:1}}]);
  m.tag = '"eee-123"';
  assert.equal((await stage(52)).status,404);
  assert.equal(m.saved.length,1);
});

test('HTTP boundary streams the generated EPUB and accepts only explicit progress evidence', async t => {
  const m = setup(true);
  const server = createServer(listener(m.handle));
  server.listen(0,'127.0.0.1');
  await once(server,'listening');
  t.after(async () => {
    server.closeAllConnections();
    await new Promise(resolve => server.close(resolve));
  });
  const root = 'http://127.0.0.1:' + server.address().port;
  const first = await fetch(root + path + 'library/sync/?client=test');
  assert.equal(first.status,200);
  assert.equal(first.headers.get('cache-control'),'private, no-store');
  const [entry] = await first.json();
  const book = entry.NewEntitlement.BookMetadata;
  const file = new URL(book.DownloadUrls[0].Url).pathname;
  const download = await fetch(root + file);
  assert.deepEqual(Buffer.from(await download.arrayBuffer()),content);
  const sent = await fetch(root + path + 'library/' + book.RevisionId + '/state',{
    method:'PUT', body:JSON.stringify({ReadingStates:[{
      CurrentBookmark:{ProgressPercent:100},StatusInfo:{Status:'Finished'}
    }]})
  });
  assert.equal(sent.status,200);
  assert.deepEqual(m.saved[0].progress,{percent:100,status:2});
  m.revoked = true;
  assert.equal((await fetch(root+file)).status,503);
});
