// Copy the selected OPDS shelf onto a mounted Kobo. Node 24+. Library generates the
// Atom subset below. Never follow arbitrary links, redirects or a fallback full catalog.
import { createHash, randomUUID } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { lstat, mkdir, open, realpath, rename, unlink } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const guid = '[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}';
const requireValid = value => { if (!value) throw Error('Invalid reader transfer'); };
const sha = () => createHash('sha256');

function atomText(value) {
  const entities = { amp: '&', lt: '<', gt: '>', apos: "'", quot: '"' };
  return value?.replace(/&(amp|lt|gt|apos|quot);/g, (_, key) => entities[key]).trim();
}

export function selectedPage(xml, comics = false, metadata = false) {
  requireValid(Buffer.byteLength(xml) <= 1024*1024 && !xml.includes('<!') &&
    /<feed\b[^>]*xmlns="http:\/\/www.w3.org\/2005\/Atom"/.test(xml) &&
    /<title>Reader shelf<\/title>/.test(xml) && xml.trimEnd().endsWith('</feed>'));
  const feed = xml.match(new RegExp('<id>urn:uuid:('+guid+')</id>'))?.[1];
  requireValid(feed);
  const books = [];
  for (const [,entry] of xml.matchAll(/<entry>([\s\S]*?)<\/entry>/g)) {
    const id = entry.match(new RegExp('<id>urn:uuid:('+guid+')</id>'))?.[1];
    requireValid(id);
    const href = entry.match(/<link rel="http:\/\/opds-spec.org\/acquisition" href="([^"]+)"/)?.[1];
    requireValid(href?.startsWith(id + '/file.'));
    if (href === id + '/file.epub' || href === id + '/file.pdf' || (comics && href === id + '/file.cbz')) {
      const book = {id, href};
      if (metadata) {
        book.title = atomText(entry.match(/<title>([^<]+)<\/title>/)?.[1]);
        book.author = atomText(entry.match(/<author>\s*<name>([^<]+)<\/name>/)?.[1]);
        book.updated = entry.match(/<updated>([^<]+)<\/updated>/)?.[1];
        requireValid(book.title && Number.isFinite(Date.parse(book.updated)));
      }
      books.push(book);
    }
  }
  const cursor = xml.match(new RegExp('<link rel="next" href="opds\\?shelf=selected&amp;after=('+guid+')"'))?.[1];
  requireValid(cursor || !xml.includes('rel="next"'));
  return { feed, books, cursor };
}

async function safeDirectory(path) {
  await mkdir(path).catch(e => { if (e.code !== 'EEXIST') throw e; });
  const info = await lstat(path);
  requireValid(info.isDirectory() && !info.isSymbolicLink() && await realpath(path) === path);
}

async function hashFile(path) {
  const hash = sha();
  for await (const chunk of createReadStream(path)) hash.update(chunk);
  return hash.digest('hex');
}

export async function syncShelf(address, password, root, send = fetch) {
  return transfer(address, password, root, send, true);
}

export async function syncFolder(address, password, root, send = fetch) {
  return transfer(address, password, root, send, false);
}

async function transfer(address, password, root, send, kobo) {
  const base = new URL(address);
  requireValid(base.protocol === 'https:' && !base.username && !base.password &&
    !base.search && !base.hash && base.pathname.endsWith('/reader-catalog/opds') && password);
  const mount = await realpath(root);
  if (kobo) requireValid((await lstat(join(mount,'.kobo','KoboReader.sqlite'))).isFile());
  else requireValid((await lstat(resolve(root))).isDirectory());
  const folder = join(mount,'Tuvima');
  const request = async (path, digest) => {
    const url = new URL(path, base);
    requireValid(url.origin === base.origin);
    const response = await send(url, {redirect:'error',signal:AbortSignal.timeout(120000),
      headers:{...(digest ? {'If-None-Match':JSON.stringify(digest)} : {}),Authorization:'Basic '+Buffer.from('tuvima:'+password).toString('base64')}});
    if (digest && response.status === 304) {
      requireValid(response.headers.get('etag') === JSON.stringify(digest));
      return null;
    }
    requireValid(response.status === 200);
    return response;
  };
  const seen = new Set(), pages = new Set();
  const totals = { copied:0, unchanged:0, different:0 };
  let cursor, feed;
  do {
    requireValid(!pages.has(cursor) && pages.size < 500);
    pages.add(cursor);
    const response = await request('opds?shelf=selected'+(cursor ? '&after='+cursor : ''));
    const chunks = [];
    let size = 0;
    for await (const part of response.body) {
      size += part.length;
      requireValid(size <= 1024*1024);
      chunks.push(part);
    }
    const page = selectedPage(Buffer.concat(chunks).toString('utf8'), !kobo);
    feed ??= page.feed;
    requireValid(feed === page.feed);
    await safeDirectory(folder);
    const destination = join(folder, feed);
    await safeDirectory(destination);
    for (const {id,href} of page.books) {
      if (seen.has(id)) continue;
      seen.add(id);
      const ext = href.slice(href.lastIndexOf('.'));
      const target = join(destination,id+ext);
      const previous = await lstat(target).catch(e => {if (e.code !== 'ENOENT') throw e;});
      requireValid(!previous || previous.isFile());
      const digest = previous ? await hashFile(target) : null;
      const file = await request(href, digest);
      if (!file) {
        const current = await lstat(target);
        requireValid(current.isFile() && current.size === previous.size && current.mtimeMs === previous.mtimeMs);
        totals.unchanged++;
        continue;
      }
      const length = Number(file.headers.get('content-length'));
      requireValid(Number.isSafeInteger(length) && length > 0 && length < 2**32);
      const tmp = join(destination,'.'+randomUUID()+'.part');
      const hash = sha();
      let received = 0, start = Buffer.alloc(0);
      const stream = previous ? null : await open(tmp,'wx',0o600);
      try {
        for await (const bytes of file.body) {
          received += bytes.length;
          requireValid(received <= length);
          if (start.length < 5) start = Buffer.concat([start,bytes.slice(0,5-start.length)]);
          hash.update(bytes);
          if (stream) await stream.writeFile(bytes);
        }
        requireValid(received === length && (ext === '.pdf' ? start.toString() === '%PDF-' :
          start.readUInt32LE(0) === 0x04034b50));
        if (previous) {
          totals[digest === hash.digest('hex') ? 'unchanged' : 'different']++;
        } else {
          await stream.sync();
          await stream.close();
          requireValid(await hashFile(tmp) === hash.digest('hex'));
          // Never replace an existing edition, even when a second run started concurrently.
          const reservation = await open(target,'wx',0o600);
          await reservation.close();
          try { await rename(tmp,target); }
          catch (err) { await unlink(target); throw err; }
          totals.copied++;
        }
      } finally {
        if (stream) {
          await stream.close();
          await unlink(tmp).catch(e => {if (e.code !== 'ENOENT') throw e;});
        }
      }
    }
    cursor = page.cursor;
  } while (cursor);
  return totals;
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  try {
    requireValid(process.argv.length === 4 || (process.argv.length === 5 && process.argv[4] === '--folder'));
    const sync = process.argv[4] === '--folder' ? syncFolder : syncShelf;
    const result = await sync(process.argv[2], process.env.TUVIMA_READER_PASSWORD, process.argv[3]);
    console.log(JSON.stringify(result));
    if (result.different) process.exitCode = 2;
  } catch {
    console.error('Shelf sync stopped. Check HTTPS pairing, reader connection and free space. Existing editions were retained.');
    process.exitCode = 1;
  }
}
