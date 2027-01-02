// Personal, delivery-only adapter. No server SMTP credentials or background sends.
import { createHash } from 'node:crypto';
import { spawn } from 'node:child_process';
import { open, realpath, rename, stat, unlink } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { selectedPage } from './kobo-shelf.mjs';

const check = ok => { if (!ok) throw Error('Invalid delivery'); };
const hash = value => createHash('sha256').update(value).digest('hex');
const mailbox = /^[a-z0-9][a-z0-9._+-]*@[a-z0-9.-]+\.[a-z]{2,}$/i;
const clean = value => value.replace(/[\p{C}\p{Z}<>:"/\\|?*]+/gu, ' ').trim().slice(0, 100);

async function read(response, limit) {
  const chunks = [];
  let size = 0;
  for await (const part of response.body) {
    size += part.length;
    check(size <= limit);
    chunks.push(part);
  }
  return Buffer.concat(chunks);
}

export function mailSettings(env) {
  const { TUVIMA_KINDLE_TO: to, TUVIMA_SMTP_FROM: from, TUVIMA_SMTP_HOST: host,
    TUVIMA_SMTP_USER: user, TUVIMA_SMTP_PASSWORD: password } = env;
  check(mailbox.test(to) && /@kindle\.com$/i.test(to) && mailbox.test(from) &&
    host && /^[a-z0-9.-]+$/i.test(host) && user && password);
  return { to, from, host, user, password };
}

function submit(message) {
  // Private pipe, no credentials or filenames in process arguments, no staging files.
  return new Promise((resolve, reject) => {
    const child = spawn('pwsh', ['-NoLogo','-NoProfile','-NonInteractive','-File',
      fileURLToPath(new URL('./kindle-mail.ps1', import.meta.url))], {
      windowsHide:true, stdio:['pipe','ignore','ignore'], timeout:120000,
      env:{ PATH:process.env.PATH, SystemRoot:process.env.SystemRoot, HOME:process.env.HOME,
        USERPROFILE:process.env.USERPROFILE, TEMP:process.env.TEMP, TMP:process.env.TMP }
    });
    child.on('error', reject);
    child.stdin.on('error', reject);
    child.on('close', code => code === 0 ? resolve() : reject(Error('Mail submission uncertain')));
    child.stdin.end(JSON.stringify(message));
  });
}

export async function deliver(address, directory, asset, env = process.env, request = fetch, send = submit) {
  const base = new URL(address);
  const password = env.TUVIMA_READER_PASSWORD;
  check(base.protocol === 'https:' && !base.username && !base.password && !base.search &&
    !base.hash && base.pathname.endsWith('/reader-catalog/opds') && password);
  const get = async path => {
    const url = new URL(path, base);
    check(url.origin === base.origin);
    const result = await request(url, { redirect:'error', signal:AbortSignal.timeout(120000),
      headers:{ Authorization:'Basic '+Buffer.from('tuvima:'+password).toString('base64') } });
    check(result.status === 200);
    return result;
  };
  const selected = async () => {
    const seen = new Set(), books = new Map();
    let cursor, feed;
    do {
      check(!seen.has(cursor) && seen.size < 500);
      seen.add(cursor);
      const response = await get('opds?shelf=selected'+(cursor ? '&after='+cursor : ''));
      const page = selectedPage((await read(response, 1024*1024)).toString('utf8'), false, true);
      feed ??= page.feed;
      check(feed === page.feed);
      for (const book of page.books) books.set(book.id, book);
      cursor = page.cursor;
    } while (cursor);
    return { feed, books };
  };
  const { feed, books } = await selected();
  if (asset === undefined) {
    return Array.from(books.values(), b => [b.id, b.href.split('.').at(-1), clean(b.title), clean(b.author ?? '')]);
  }
  const settings = mailSettings(env);
  const root = await realpath(directory);
  const book = books.get(asset);
  check(book && (await stat(root)).isDirectory());
  const file = await get(book.href);
  const size = Number(file.headers.get('content-length'));
  check(Number.isSafeInteger(size) && size > 4 && size <= 32*1024*1024);
  const bytes = await read(file, size);
  const ext = book.href.endsWith('.pdf') ? 'pdf' : 'epub';
  check(size === bytes.length && (ext === 'pdf' ? bytes.subarray(0,5).toString() === '%PDF-' :
    bytes.readUInt32LE(0) === 0x04034b50));
  const key = hash(JSON.stringify([base.href, settings.to.toLowerCase(), hash(bytes)]));
  const marker = join(root, key);
  const current = await selected();
  const same = current.books.get(asset);
  check(current.feed === feed && same?.href === book.href && same.updated === book.updated && same.title === book.title);
  // Exclusive claim before SMTP. Never automatically retry an ambiguous submission.
  const claim = await open(marker+'.pending','wx',0o600).catch(e => {
    if (e.code !== 'EEXIST') throw e;
  });
  if (!claim) throw Error('Pending submission '+key);
  await claim.close();
  const sent = await stat(marker+'.submitted').catch(e => { if (e.code !== 'ENOENT') throw e; });
  if (sent) {
    await unlink(marker+'.pending');
    return 'Already submitted.';
  }
  await send({ ...settings, name:(clean(book.title) || 'Book')+'.'+ext, data:bytes.toString('base64') });
  await rename(marker+'.pending', marker+'.submitted');
  return 'Submitted to mail server. Kindle receipt is unconfirmed.';
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    const [, , address, directory, action, asset] = process.argv;
    check(process.argv.length === 4 || (process.argv.length === 6 && action === '--send' && asset));
    const result = await deliver(address, directory, asset);
    if (Array.isArray(result)) console.table(result);
    else console.log(result);
  } catch (error) {
    if (/^Pending submission [a-f0-9]{64}$/.test(error.message)) console.error(error.message);
    console.error('Delivery stopped. Check the shelf, file, settings and pending receipts before retrying.');
    process.exitCode = 1;
  }
}
