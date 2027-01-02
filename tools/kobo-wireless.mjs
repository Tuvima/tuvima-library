// Opt-in, one-reader HTTPS adapter. It never contacts the Kobo store or serves a local cache.
import { createHash, randomBytes, randomUUID, timingSafeEqual } from 'node:crypto';
import { readFileSync, lstatSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:https';
import { Readable } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import { pathToFileURL } from 'node:url';
import { resolve, join } from 'node:path';
import { selectedPage } from './kobo-shelf.mjs';

const requireValid = ok => { if (!ok) throw new Error('Wireless reader unavailable'); };
const nonce = () => randomBytes(32).toString('base64url');
const fingerprint = (...values) => createHash('sha256').update(JSON.stringify(values)).digest('hex');
const json = (value, headers = {}) => Response.json(value, {headers});
const unavailable = () => new Response(null, {status:404});
const resources = (base, capture) => ({
  ...(capture ? {reading_state:base + '/v1/library/{Ids}/state'} : {}),
  library_sync: base + '/v1/library/sync',
  library_metadata: base + '/v1/library/{Ids}/metadata',
  device_auth: base + '/v1/auth/device',
  device_refresh: base + '/v1/auth/refresh',
});

async function page(response) {
  const chunks = [];
  let size = 0;
  for await (const part of response.body) {
    size += part.byteLength;
    requireValid(size <= 1024 * 1024);
    chunks.push(part);
  }
  return selectedPage(Buffer.concat(chunks).toString('utf8'), false, true);
}

function entitlement(book, base) {
  const {id, title, author, length, version} = book;
  const timestamp = new Date(book.updated).toISOString();
  const metadata = {
    Title:title, RevisionId:id, CrossRevisionId:id, EntitlementId:id, WorkId:id,
    Contributors:author ? [author] : [], ContributorRoles:author ? [{Name:author}] : [],
    IsPreOrder:false, IsSocialEnabled:false, Categories:[], ExternalIds:[],
    DownloadUrls:['EPUB3','EPUB'].map(Format => ({
      Format, Platform:'Generic', Size:length, Url:base + '/files/' + id + '/' + version + '.epub'
    }))
  };
  return {
    BookMetadata:metadata,
    BookEntitlement:{
      Id:id, RevisionId:id, CrossRevisionId:id, Created:timestamp, LastModified:timestamp,
      ActivePeriod:{From:timestamp}, OriginCategory:'Imported', Accessibility:'Full',
      Status:'Active', IsLocked:false, IsRemoved:false, IsHiddenFromArchive:false,
    }
  };
}

export function wireless({catalog, password, origin, secret, saveProgress}, send = fetch) {
  const url = new URL(catalog);
  requireValid(url.protocol === 'https:' && !url.username && !url.password && !url.hash && !url.search &&
    url.pathname.endsWith('/reader-catalog/opds') && password && typeof secret === 'string' && /^[-_A-Za-z0-9]{43}$/.test(secret) &&
    new URL(origin).origin === origin && origin.startsWith('https://') && password !== secret);
  const base = origin + '/' + secret;
  const snapshots = new Map(), deliveries = new Map(), assets = new Map();
  const authorization = 'Basic ' + Buffer.from('tuvima:' + password).toString('base64');
  let pinnedFeed;

  async function request(path, method = 'GET', extra = {}) {
    const target = new URL(path, url);
    requireValid(target.origin === url.origin);
    const response = await send(target, {method, redirect:'error', signal:AbortSignal.timeout(120000),
      headers:{Authorization:authorization, 'Accept-Encoding':'identity', ...extra}});
    if (![200,206].includes(response.status)) {
      await response.body?.cancel();
      throw Error('Unavailable');
    }
    return response;
  }

  async function shelf() {
    const books = new Map(), visited = new Set();
    let after;
    do {
      requireValid(!visited.has(after) && visited.size < 500);
      visited.add(after);
      const batch = await page(await request('opds?shelf=selected' + (after ? '&after=' + after : '')));
      pinnedFeed ??= batch.feed;
      requireValid(batch.feed === pinnedFeed);
      for (const book of batch.books) {
        if (book.href.endsWith('.epub')) books.set(book.id, book);
      }
      after = batch.cursor;
    } while (after);
    return books;
  }

  async function describe(book) {
    const probe = await request(book.href, 'HEAD');
    const tag = probe.headers.get('etag');
    const length = Number(probe.headers.get('content-length'));
    requireValid(/^"[a-fA-F0-9-]{1,128}"$/.test(tag) && Number.isSafeInteger(length) && length > 0);
    const version = fingerprint(pinnedFeed, book.id, tag, length);
    // Keep a replacement edition separate from every older Kobo position.
    const id = [version.slice(0,8),version.slice(8,12),'8'+version.slice(13,16),
      'a'+version.slice(17,20),version.slice(20,32)].join('-');
    return {...book, id, tag, length, version};
  }

  async function sync(books, token) {
    const previous = snapshots.get(token);
    const current = new Map(), issued = new Map(), changes = [];
    // A missing entry is never an instruction to delete a device copy.
    for (const book of books.values()) {
      const details = await describe(book);
      const value = fingerprint(details.version, book.title, book.author, book.updated);
      issued.set(details.id, book.id);
      current.set(details.id, value);
      if (previous?.get(details.id) === value) continue;
      const action = previous?.has(details.id) ? 'ChangedEntitlement' : 'NewEntitlement';
      changes.push({[action]:entitlement(details, base)});
    }
    for (const [id, asset] of issued) assets.set(id, asset);
    for (const id of assets.keys()) {
      if (!current.has(id)) { assets.delete(id); deliveries.delete(id); }
    }
    if (current.size && (!previous || current.size !== previous.size || [...current.keys()].some(id => !previous.has(id)))) {
      const latest = new Date(Array.from(books.values()).reduce((max, b) => Math.max(max, Date.parse(b.updated)), 0)).toISOString();
      const tag = {Id:pinnedFeed, Name:'Tuvima', Type:'UserTag', Created:latest, LastModified:latest,
        Items:Array.from(current.keys(), RevisionId => ({RevisionId, Type:'ProductRevisionTagItem'}))};
      changes.push({[previous ? 'ChangedTag' : 'NewTag']:{Tag:tag}});
    }
    const next = nonce();
    snapshots.set(next, current);
    if (snapshots.size > 8) snapshots.delete(snapshots.keys().next().value);
    return json(changes, {'x-kobo-synctoken':next});
  }

  return async function handle(method, path, headers = {}, readBody) {
    const match = /^\/([-_A-Za-z0-9]{43})(\/[^?#]*)$/.exec(path.split('?', 1)[0]);
    if (!match || !timingSafeEqual(Buffer.from(match[1]), Buffer.from(secret))) return unavailable();
    const route = match[2].endsWith('/') ? match[2].slice(0,-1) : match[2];
    if (method === 'GET' && route === '/v1/initialization') {
      await shelf();
      return json({Resources:resources(base, saveProgress)}, {'x-kobo-apitoken':'e30='});
    }
    if (method === 'POST' && ['/v1/auth/device','/v1/auth/refresh'].includes(route)) {
      await shelf();
      return json({AccessToken:nonce(), RefreshToken:nonce(), TokenType:'Bearer', TrackingId:randomUUID(), UserKey:pinnedFeed});
    }
    if (method === 'GET' && route === '/v1/library/sync') return sync(await shelf(), headers['x-kobo-synctoken']);
    const state = /^\/v1\/library\/([a-f0-9-]{36})\/state$/.exec(route);
    if (saveProgress && method === 'PUT' && state) {
      const id = state[1];
      const delivery = deliveries.get(id);
      if (!delivery) return unavailable();
      const input = await readBody();
      const change = input?.ReadingStates?.[0];
      const percent = change?.CurrentBookmark?.ProgressPercent;
      const status = ['ReadyToRead','Reading','Finished'].indexOf(change?.StatusInfo?.Status);
      if (!Array.isArray(input?.ReadingStates) || input.ReadingStates.length !== 1 ||
          (change?.EntitlementId != null && change.EntitlementId !== id) ||
          !Number.isFinite(percent) || percent < 0 || percent > 100 || status < 0) {
        return new Response(null, {status:400});
      }
      const candidate = (await shelf()).get(assets.get(id));
      if (!candidate || (await describe(candidate)).version !== delivery.version) return unavailable();
      const item = {format:'tuvima-kobo-1', sha:delivery.sha, title:candidate.title, progress:{percent,status}};
      if (candidate.title.length > 500) return unavailable();
      await saveProgress(item);
      return json({RequestResult:'Success', UpdateResults:[{EntitlementId:id,
        CurrentBookmarkResult:{Result:'Success'}, StatusInfoResult:{Result:'Success'}, LastModified:new Date().toISOString()}]});
    }
    const metadata = /^\/v1\/library\/([a-f0-9-]{36})\/metadata$/.exec(route);
    const file = /^\/files\/([a-f0-9-]{36})\/([a-f0-9]{64})\.epub$/.exec(route);
    if (!(method === 'GET' && metadata) && !(['GET','HEAD'].includes(method) && file)) return unavailable();
    const id = (metadata ?? file)[1];
    const candidate = (await shelf()).get(assets.get(id));
    if (!candidate) return unavailable();
    const book = await describe(candidate);
    if (book.id !== id) return unavailable();
    if (metadata) return json([entitlement(book, base).BookMetadata]);
    if (book.version !== file[2]) return unavailable();
    const range = headers.range;
    if (range && !/^bytes=(?:\d{1,18}-\d{0,18}|-\d{1,18})$/.test(range)) return new Response(null,{status:416});
    const result = await request(book.href, method, {'If-Match':book.tag, ...(range ? {Range:range} : {})});
    if (result.headers.get('etag') !== book.tag || (range && result.status !== 206) ||
        (!range && Number(result.headers.get('content-length')) !== book.length)) {
      await result.body?.cancel();
      return unavailable();
    }
    if (saveProgress && method === 'GET' && !range && result.status === 200) {
      // Record evidence only once the complete, version-checked body has passed through.
      const hash = createHash('sha256');
      let length = 0;
      const body = result.body.pipeThrough(new TransformStream({
        transform(chunk, controller) {
          hash.update(chunk);
          length += chunk.byteLength;
          controller.enqueue(chunk);
        },
        flush() {
          requireValid(length === book.length);
          deliveries.set(book.id, {version:book.version, sha:hash.digest('hex')});
        }
      }));
      return new Response(body, {headers:result.headers});
    }
    return result;
  };
}

export function listener(handle) {
  return async (request, response) => {
    // Never forward the device's cookies, vendor headers, request body or credentials.
    if (request.method !== 'PUT') request.resume();
    response.setHeader('cache-control','private, no-store');
    response.setHeader('referrer-policy','no-referrer');
    try {
      const result = await handle(request.method, request.url, request.headers, async () => {
        let size = 0;
        const chunks = [];
        for await (const chunk of request) {
          size += chunk.length;
          requireValid(size <= 16384);
          chunks.push(chunk);
        }
        return JSON.parse(Buffer.concat(chunks).toString('utf8'));
      });
      request.resume();
      response.statusCode = result.status;
      for (const key of ['x-kobo-apitoken','x-kobo-synctoken','content-type','content-length',
        'content-range','accept-ranges','etag','last-modified']) {
        if (result.headers.has(key)) response.setHeader(key,result.headers.get(key));
      }
      if (result.body && request.method !== 'HEAD') await pipeline(Readable.fromWeb(result.body),response);
      else response.end();
    } catch {
      if (response.headersSent) response.destroy();
      else response.writeHead(503).end();
    }
  };
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  try {
    const [, , catalog, origin, address, certificate, key] = process.argv;
    const octets = address.split('.').map(Number);
    requireValid(octets.length === 4 && octets.join('.') === address && octets.every(n => n >= 0 && n <= 255) &&
      (octets[0] === 127 || octets[0] === 10 || (octets[0] === 192 && octets[1] === 168) ||
       (octets[0] === 172 && octets[1] >= 16 && octets[1] <= 31)));
    const folder = process.env.TUVIMA_KOBO_REVIEW;
    if (folder) requireValid(lstatSync(folder).isDirectory());
    const saveProgress = folder ? item => {
      const path = join(folder, fingerprint(item) + '.json');
      const body = JSON.stringify(item);
      try { writeFileSync(path,body,{flag:'wx',mode:0o600}); }
      catch (e) {
        if (e.code !== 'EEXIST' || !lstatSync(path).isFile() || readFileSync(path,'utf8') !== body) throw e;
      }
    } : undefined;
    const handle = wireless({catalog, origin, saveProgress, password:process.env.TUVIMA_READER_PASSWORD, secret:process.env.TUVIMA_KOBO_KEY});
    const server = createServer({cert:readFileSync(certificate), key:readFileSync(key), minVersion:'TLSv1.2'}, listener(handle));
    server.on('error', () => { console.error('Cannot start the private HTTPS listener.'); process.exitCode = 1; });
    server.listen(Number(new URL(origin).port || 443), address, () => console.log('Private Kobo adapter ready.'));
  } catch {
    console.error('Check catalog, HTTPS origin, private bind address, certificate, key and pairing settings.');
    process.exitCode = 1;
  }
}
