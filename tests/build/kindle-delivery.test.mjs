import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { deliver } from '../../tools/kindle-delivery.mjs';

const base = 'https://library.invalid/home/reader-catalog/opds';
const feed = '12345678-0123-4567-89ab-0123456789ab';
const id = '12345678-0123-4567-89ab-0123456789ac';
const env = { TUVIMA_READER_PASSWORD:'reader', TUVIMA_KINDLE_TO:'fixture@kindle.com',
  TUVIMA_SMTP_HOST:'smtp.invalid', TUVIMA_SMTP_USER:'user', TUVIMA_SMTP_PASSWORD:'mail',
  TUVIMA_SMTP_FROM:'fixture@example.invalid' };

function setup(t, { ext='pdf', data='%PDF-test', withdraw=false, size=data.length } = {}) {
  const root = mkdtempSync(join(tmpdir(),'kindle-delivery-'));
  t.after(()=>rmSync(root,{recursive:true}));
  let passes = 0;
  const out = [];
  const request = async (url, options) => {
    assert.equal(options.redirect,'error');
    assert.equal(options.headers.Authorization,'Basic '+Buffer.from('tuvima:reader').toString('base64'));
    if (url.href === base+'?shelf=selected') {
      passes++;
      return new Response(`<feed xmlns="http://www.w3.org/2005/Atom"><id>urn:uuid:${feed}</id><title>Reader shelf</title>
        <link rel="next" href="opds?shelf=selected&amp;after=${feed}"/></feed>`);
    }
    if (url.href === base+'?shelf=selected&after='+feed) {
      const entry = `<entry><id>urn:uuid:${id}</id><title>Book &amp; More</title><updated>2026-11-20T00:00:00Z</updated>
        <link rel="http://opds-spec.org/acquisition" href="${id}/file.${ext}" /></entry>`;
      return new Response(`<feed xmlns="http://www.w3.org/2005/Atom"><id>urn:uuid:${feed}</id>
        <title>Reader shelf</title>${withdraw && passes > 1 ? '' : entry}</feed>`);
    }
    assert.equal(url.href,new URL(id+'/file.'+ext,base).href);
    return new Response(data,{headers:{'content-length':String(size)}});
  };
  return { root,out, run:(asset,settings=env,send=async m=>out.push(m))=>
    deliver(base,root,asset,settings,request,send) };
}

test('preview needs no mail credentials and does not submit', async t=>{
  const {run,out} = setup(t);
  assert.deepEqual(await run(undefined,{TUVIMA_READER_PASSWORD:'reader'}),[[id,'pdf','Book & More','']]);
  assert.equal(out.length,0);
});

for (const [ext,data] of [['pdf','%PDF-test'],['epub','PK\x03\x04test']]) {
  test(ext+' delivery preserves bytes and rejects replay', async t=>{
    const {run,out,root} = setup(t,{ext,data});
    assert.match(await run(id),/^Submitted/);
    assert.match(await run(id),/^Already/);
    assert.equal(out.length,1);
    assert.equal(out[0].name,'Book & More.'+ext);
    assert.equal(Buffer.from(out[0].data,'base64').toString(),data);
    assert.deepEqual(readdirSync(root).map(name=>name.slice(64)),['.submitted']);
  });
}

test('withdrawn, corrupt, oversized and unsupported files never reach email',async t=>{
  for (const options of [{withdraw:true},{data:'bad data'},{size:30},{size:40000000},{ext:'cbz'}]) {
    const {run,out} = setup(t,options);
    await assert.rejects(run(id));
    assert.equal(out.length,0);
  }
});

test('reject unselected assets and extra recipients, hold uncertain submissions',async t=>{
  const {run,out,root} = setup(t);
  await assert.rejects(run(feed));
  for (const to of ['a@example.invalid','a@kindle.com,b@kindle.com','a@kindle.com\r\nBcc:b@kindle.com']) {
    await assert.rejects(run(id,{...env,TUVIMA_KINDLE_TO:to}));
  }
  await assert.rejects(run(id,env,async()=>{throw Error('timeout');}));
  await assert.rejects(run(id),/Pending/);
  assert.equal(out.length,0);
  assert.deepEqual(readdirSync(root).map(name=>name.slice(64)),['.pending']);
});
