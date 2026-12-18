// Behaviour checks for Watch Together on the TV web client (spec watch-together-v5, packet WT5-WP7): an invitation appears,
// joining starts playback at the room's place, pause, play, seek and an episode change from the room are followed, a person's own
// pause is told to the room, leaving works, and a room that ended is said in plain words. Two layers, both against a stand-in
// Engine that keeps the room's clock and answers the real routes (/invites, /sessions/{id}, /join, /decline, /leave, /control,
// /report) the way WatchTogetherEndpoints does:
//   1. watch-together.js on its own (advice mapping, the person-or-room rule, the invitation watcher, the follower), and
//   2. the whole page: app.js and player.js on a small fake page with a fake video, so the window, Join, the player's start
//      position, following and Leave are checked through the real code. Plain Node, no packages.
'use strict';

const assert = require('assert');
const path = require('path');

globalThis.window = globalThis;

/* ---- a fake clock: the follower, the player's timers and the Engine all read it ---- */

const clock = { ms: Date.parse('2026-12-10T20:00:00Z') };
const realNow = Date.now;
Date.now = () => clock.ms;
const iso = () => new Date(clock.ms).toISOString();

// The page's timers are captured so the test drives them by hand, in order, with the clock moving.
const intervals = [];
globalThis.setInterval = (fn, ms) => { intervals.push({ fn, ms }); return intervals.length; };
globalThis.clearInterval = (id) => { if (intervals[id - 1]) { intervals[id - 1].fn = null; } };

const store = new Map();
globalThis.localStorage = {
  getItem: (k) => (store.has(k) ? store.get(k) : null),
  setItem: (k, v) => store.set(k, String(v)),
  removeItem: (k) => store.delete(k)
};
store.set('tuvima.tv.server', 'http://nas.local');
store.set('tuvima.tv.tokens', JSON.stringify({ access: 'a', refresh: 'r', expiresAt: clock.ms + 3600000, deviceId: 'd', profileId: 'me' }));

/* ---- the stand-in Engine ---- */

const ME = { profileId: 'me', displayName: 'Sam' };
const ALEX = { profileId: 'alex', displayName: 'Alex' };

class FakeEngine {
  constructor() { this.rooms = new Map(); this.calls = []; this.refuseJoin = null; this.joinedOnce = {}; }

  room({ id, host, assetId, workId = null, state = 'playing', position = 0, hostOnly = false }) {
    const r = {
      id, assetId, workId, state, position, at: clock.ms, rate: 1, version: 1, hostOnly,
      members: [host], invited: [ME.profileId], lastAction: null
    };
    this.rooms.set(id, r);
    return r;
  }

  now(r) { return r.state === 'playing' ? r.position + (clock.ms - r.at) / 1000 * r.rate : r.position; }

  dto(r) {
    return {
      sessionId: r.id, assetId: r.assetId, workId: r.workId, state: r.state, positionSeconds: this.now(r), rate: r.rate,
      serverTimeUtc: iso(), version: r.version, hostOnlyControl: r.hostOnly, waitingForProfileId: null,
      members: r.members.map((m) => ({ profileId: m.profileId, displayName: m.displayName, isHost: m === r.members[0], isBuffering: false, isBehind: false })),
      lastAction: r.lastAction
    };
  }

  // Somebody in the room did something: the room's clock is re-anchored here, like the Engine does.
  act(r, by, action, patch) {
    r.position = this.now(r);
    r.at = clock.ms;
    Object.assign(r, patch);
    r.version++;
    r.lastAction = { profileId: by.profileId, displayName: by.displayName, action, atUtc: iso() };
  }

  // The report's answer (watch-together spec section 4): within 1.5 s do nothing, up to 3 s nudge, beyond that jump; a paused room holds.
  advice(r, position) {
    const target = this.now(r);
    const drift = position - target;
    const base = { targetPositionSeconds: target, speedFactor: r.rate, driftSeconds: drift, showCatchingUp: Math.abs(drift) > 3, suggestLowerQuality: false, state: r.state, rate: r.rate, version: r.version };
    if (r.state !== 'playing') { return Object.assign(base, { action: 'hold' }); }
    if (Math.abs(drift) <= 1.5) { return Object.assign(base, { action: 'none' }); }
    if (Math.abs(drift) <= 3) { return Object.assign(base, { action: 'nudge', speedFactor: r.rate * (drift > 0 ? 0.95 : 1.05) }); }
    return Object.assign(base, { action: 'seek' });
  }

  problem(status, code, detail) { return { status, body: { title: 'x', detail, code } }; }

  handle(method, url, body) {
    const m = /\/api\/v1\/watch-together(\/[^?]*)/.exec(url);
    if (!m) { return null; }
    const route = m[1];
    this.calls.push(method + ' ' + route + (body ? ' ' + JSON.stringify(body) : ''));
    if (route === '/invites') {
      const invites = [...this.rooms.values()]
        .filter((r) => r.invited.includes(ME.profileId) && !r.members.includes(ME))
        .map((r) => ({ sessionId: r.id, assetId: r.assetId, workId: r.workId, hostDisplayName: r.members[0].displayName, invitedAtUtc: iso() }));
      return { status: 200, body: { invites } };
    }
    const s = /^\/sessions\/([^/]+)(?:\/(\w+))?$/.exec(route);
    const r = s && this.rooms.get(s[1].toLowerCase());
    if (!r) { return this.problem(404, undefined, 'There is no such session.'); }
    const verb = s[2] || 'get';
    if (verb === 'join') {
      if (this.refuseJoin) { return this.problem(403, this.refuseJoin.code, this.refuseJoin.message); }
      if (!r.members.includes(ME)) {
        if (!r.invited.includes(ME.profileId)) { return this.problem(403, 'not-invited', 'You need an invitation.'); }
        r.invited = r.invited.filter((p) => p !== ME.profileId);
        r.members.push(ME);
        r.version++;
      }
      return { status: 200, body: this.dto(r) };
    }
    if (verb === 'decline') { r.invited = r.invited.filter((p) => p !== ME.profileId); return { status: 204 }; }
    if (!r.members.includes(ME)) { return this.problem(403, 'not-member', 'You are not in this session.'); }
    if (verb === 'get') { return { status: 200, body: this.dto(r) }; }
    if (verb === 'leave') {
      r.members = r.members.filter((x) => x !== ME);
      if (!r.members.length) { this.rooms.delete(r.id); }
      return { status: 204 };
    }
    if (verb === 'report') { return { status: 200, body: this.advice(r, body.positionSeconds) }; }
    if (verb === 'control') {
      if (r.hostOnly && r.members[0] !== ME) { return this.problem(403, 'host-only', 'Only Alex can pause or skip in this room.'); }
      if (body.action === 'pause') { this.act(r, ME, 'pause', { state: 'paused' }); }
      else if (body.action === 'play') { this.act(r, ME, 'play', { state: 'playing' }); }
      else if (body.action === 'seek') { this.act(r, ME, 'seek', { position: body.positionSeconds }); r.at = clock.ms; }
      else if (body.action === 'speed') { this.act(r, ME, 'speed', { rate: body.rate }); }
      return { status: 200, body: this.dto(r) };
    }
    return this.problem(400, undefined, 'Unknown.');
  }
}

function reply(result) {
  const status = result.status;
  const text = result.body === undefined ? '' : JSON.stringify(result.body);
  return { ok: status >= 200 && status < 300, status, headers: { get: () => null }, text: async () => text, json: async () => JSON.parse(text) };
}

const tests = [];
function test(name, fn) { tests.push([name, fn]); }
const tick = () => new Promise((resolve) => setImmediate(resolve));
async function flush() { for (let i = 0; i < 6; i++) { await tick(); } }

/* ================================================================== 1. watch-together.js on its own ================== */

const WT = (() => {
  require(path.join(__dirname, '..', '..', 'clients', 'tv-web', 'watch-together.js'));
  return window.TV.watchTogether;
})();

class FakePlayer {
  constructor(assetId, position = 0, playing = true) {
    this.assetId = assetId; this.pos = position; this.playing = playing; this.speed = 1; this.buffering = false; this.isReady = true; this.log = [];
  }
  ready() { return this.isReady; }
  isPlaying() { return this.playing; }
  position() { return this.pos; }
  rate() { return this.speed; }
  isBuffering() { return this.buffering; }
  play() { this.playing = true; this.log.push('play'); }
  pause() { this.playing = false; this.log.push('pause'); }
  seek(s) { this.pos = s; this.log.push('seek ' + Math.round(s)); }
  setRate(r) { this.speed = r; this.log.push('rate ' + r); }
  // Playing moves the picture on with the clock.
  run(ms) { if (this.playing) { this.pos += ms / 1000 * this.speed; } }
}

// Drives the follower the way the player does (every 500 ms), with the clock, the fake player and the Engine moving together.
async function drive(follower, player, ms) {
  for (let spent = 0; spent < ms; spent += 500) {
    clock.ms += 500;
    player.run(500);
    await follower.step();
  }
}

function makeFollower(engine, room, player, extra) {
  const events = { title: [], ended: [], views: [] };
  const follower = WT.createFollower(Object.assign({
    api: {
      session: async (id) => reply2(engine.handle('GET', '/api/v1/watch-together/sessions/' + id)),
      report: async (id, body) => reply2(engine.handle('POST', '/api/v1/watch-together/sessions/' + id + '/report', body)),
      control: async (id, body) => reply2(engine.handle('POST', '/api/v1/watch-together/sessions/' + id + '/control', body)),
      leave: async (id) => reply2(engine.handle('POST', '/api/v1/watch-together/sessions/' + id + '/leave'))
    },
    session: engine.dto(room), selfProfileId: 'me', player,
    onTitle: (s) => events.title.push(s), onEnded: (m) => events.ended.push(m), onChange: (v) => events.views.push(v)
  }, extra || {}));
  return { follower, events };
}

// The stand-in's answer as the real api layer would give it: the body, or an ApiError.
function reply2(result) {
  if (result.status >= 200 && result.status < 300) { return result.body === undefined ? null : result.body; }
  const error = new Error((result.body && result.body.detail) || 'failed');
  error.name = 'ApiError'; error.status = result.status; error.code = result.body && result.body.code;
  throw error;
}

test('the advice maps to the few things a player does, exactly as the Dashboard does', () => {
  const at = (p, playing, rate) => ({ position: p, isPlaying: playing, rate: rate || 1 });
  assert.deepStrictEqual(WT.adviceSteps({ action: 'hold', targetPositionSeconds: 100, rate: 1 }, at(100.2, true)), [{ kind: 'pause' }]);
  assert.deepStrictEqual(WT.adviceSteps({ action: 'hold', targetPositionSeconds: 100, rate: 1 }, at(90, false)), [{ kind: 'seek', value: 100 }]);
  assert.deepStrictEqual(WT.adviceSteps({ action: 'seek', targetPositionSeconds: 300, rate: 1 }, at(10, false)), [{ kind: 'seek', value: 300 }, { kind: 'play' }]);
  assert.deepStrictEqual(WT.adviceSteps({ action: 'nudge', speedFactor: 1.05, rate: 1 }, at(10, true)), [{ kind: 'rate', value: 1.05 }]);
  assert.deepStrictEqual(WT.adviceSteps({ action: 'none', rate: 1 }, at(10, true, 1.05)), [{ kind: 'rate', value: 1 }]);
  assert.deepStrictEqual(WT.adviceSteps({ action: 'none', rate: 1 }, at(10, true)), [], 'a settled room costs nothing');
});

test('a person who paused, played, jumped or changed speed is told apart from the room doing it', () => {
  const d = WT.createLocalActionDetector();
  const s = (at, playing, position, rate) => ({ at, isPlaying: playing, position, rate: rate || 1 });
  assert.strictEqual(d.observe(s(0, true, 10)), null, 'the first look only records');
  assert.strictEqual(d.observe(s(500, true, 10.5)), null);
  assert.strictEqual(d.observe(s(1000, false, 11)).action, 'pause');
  assert.strictEqual(d.observe(s(1500, true, 11)).action, 'play');
  assert.strictEqual(d.observe(s(2000, true, 90)).action, 'seek');
  assert.strictEqual(d.observe(s(2500, true, 90.5, 1.25)).action, 'speed');
  d.applied(s(3000, false, 90.5, 1.25));
  assert.strictEqual(d.observe(s(3500, true, 91)), null, 'what the room just made the player do settles quietly');
});

test('an invitation is shown once, newest first, only when the page may show it, and not again after Not now', async () => {
  const shown = []; const gone = []; let allowed = false; let waiting = [];
  const watcher = WT.createInviteWatcher({
    invites: async () => ({ invites: waiting }), canPrompt: () => allowed, onInvite: (i) => shown.push(i.sessionId), onGone: (i) => gone.push(i.sessionId)
  });
  waiting = [{ sessionId: 'old', hostDisplayName: 'Jo', invitedAtUtc: '2026-12-10T19:00:00Z' }, { sessionId: 'new', hostDisplayName: 'Alex', invitedAtUtc: '2026-12-10T19:30:00Z' }];
  await watcher.poll();
  assert.deepStrictEqual(shown, [], 'a film is playing: the invitation waits');
  allowed = true;
  await watcher.poll();
  assert.deepStrictEqual(shown, ['new']);
  await watcher.poll();
  assert.deepStrictEqual(shown, ['new'], 'it is not shown twice while it is on screen');
  watcher.handled({ sessionId: 'new' });
  await watcher.poll();
  assert.deepStrictEqual(shown, ['new', 'old'], 'the next one comes after the first is answered');
  waiting = [];
  await watcher.poll();
  assert.deepStrictEqual(gone, ['old'], 'an invitation the Engine no longer lists is taken down');
});

test('a new profile ignores the old poll and can still see the same room after the first profile skipped it', async () => {
  const shown = [];
  let complete;
  let stall = false;
  const watcher = WT.createInviteWatcher({
    invites: async () => stall ? new Promise((resolve) => { complete = resolve; }) : { invites: [{ sessionId: 'same' }] },
    onInvite: (invite) => shown.push(invite.sessionId)
  });
  await watcher.poll();
  watcher.handled({ sessionId: 'same' });
  stall = true;
  const previous = watcher.poll();
  watcher.reset();
  stall = false;
  await watcher.poll();
  assert.deepStrictEqual(shown, ['same', 'same']);
  complete({ invites: [{ sessionId: 'private' }] });
  await previous;
  assert.deepStrictEqual(shown, ['same', 'same']);
  assert.strictEqual(watcher.shown().sessionId, 'same');
});

test('the follower pauses, plays, jumps and follows the room, and says who did it for three seconds', async () => {
  const engine = new FakeEngine();
  const room = engine.room({ id: 's1', host: ALEX, assetId: 'a1', position: 600 });
  room.members.push(ME);
  const player = new FakePlayer('a1', 600, true);
  const { follower, events } = makeFollower(engine, room, player);

  await drive(follower, player, 4000);
  assert.deepStrictEqual(player.log, [], 'in step: nothing to do');

  engine.act(room, ALEX, 'pause', { state: 'paused' });
  await drive(follower, player, 4000);
  assert.strictEqual(player.playing, false, 'the room paused, so the player pauses');
  assert.ok(Math.abs(player.pos - engine.now(room)) < 1, 'and holds where the room is');
  assert.ok(events.views.some((v) => v.action === 'Alex paused'), 'Alex paused is shown');
  assert.ok(!engine.calls.some((c) => c.indexOf('/control') >= 0), 'the pause the room caused is never sent back');

  engine.act(room, ALEX, 'play', { state: 'playing' });
  await drive(follower, player, 4000);
  assert.strictEqual(player.playing, true, 'the room played, so the player plays');

  engine.act(room, ALEX, 'seek', { position: 1800 });
  await drive(follower, player, 4000);
  assert.ok(Math.abs(player.pos - engine.now(room)) < 2, 'the room jumped, so the player jumped: ' + player.pos + ' vs ' + engine.now(room));
  assert.ok(!engine.calls.some((c) => c.indexOf('/control') >= 0), 'following never answers back');
  const last = events.views[events.views.length - 1];
  assert.strictEqual(last.action, '', 'the label is gone after three seconds');
});

test('a person who pauses their own player tells the room, and a refusal is said in the room\'s words', async () => {
  const engine = new FakeEngine();
  const room = engine.room({ id: 's2', host: ALEX, assetId: 'a1', position: 50 });
  room.members.push(ME);
  const player = new FakePlayer('a1', 50, true);
  const { follower, events } = makeFollower(engine, room, player);
  await drive(follower, player, 3000);
  player.playing = false;
  await drive(follower, player, 1000);
  assert.ok(engine.calls.includes('POST /sessions/s2/control {"action":"pause"}'), engine.calls.join(' | '));
  assert.strictEqual(room.state, 'paused');

  // A host-only room refuses a guest, and the player is put back in step by the next report.
  const only = engine.room({ id: 's3', host: ALEX, assetId: 'a1', position: 50, hostOnly: true });
  only.members.push(ME);
  const p2 = new FakePlayer('a1', 50, true);
  const second = makeFollower(engine, only, p2);
  await drive(second.follower, p2, 3000);
  p2.playing = false;
  await drive(second.follower, p2, 1000);
  assert.ok(second.events.views.some((v) => v.notice === 'Only Alex can pause or skip in this room.'));
  await drive(second.follower, p2, 3000);
  assert.strictEqual(p2.playing, true, 'the room never paused, so this player plays again');
});

test('a room read returning after Leave cannot reopen the player on another episode', async () => {
  const engine = new FakeEngine();
  const room = engine.room({ id: 'leaving', host: ALEX, assetId: 'episode-1' });
  room.members.push(ME);
  let finish;
  const pending = new Promise((resolve) => { finish = resolve; });
  const player = new FakePlayer(room.assetId);
  const { follower, events } = makeFollower(engine, room, player, {
    api: {
      session: () => pending,
      leave: async (id) => reply2(engine.handle('POST', '/api/v1/watch-together/sessions/' + id + '/leave'))
    }
  });
  clock.ms += WT.POLL_MS;
  const read = follower.step();
  engine.act(room, ALEX, 'changeTitle', { assetId: 'episode-2' });
  const delayed = engine.dto(room);
  await follower.leave();
  finish(delayed);
  await read;
  assert.ok(!room.members.includes(ME));
  assert.deepStrictEqual(events.title, []);
  assert.deepStrictEqual(events.views, []);
});

test('reconnection ignores stale advice and follows the latest room position without echoing it', async () => {
  const engine = new FakeEngine();
  const room = engine.room({ id: 'recover', host: ALEX, assetId: 'film', position: 5 });
  room.members.push(ME);
  const player = new FakePlayer(room.assetId, 5);
  let offline = true;
  let delayed = engine.advice(room, 100);
  const { follower } = makeFollower(engine, room, player, {
    api: {
      session: async () => {
        if (offline) { throw new TypeError('Offline'); }
        return engine.dto(room);
      },
      report: async (id, body) => {
        if (offline) { throw new TypeError('Offline'); }
        if (delayed) { const answer = delayed; delayed = null; return answer; }
        return engine.advice(room, body.positionSeconds);
      },
      control: async () => { player.log.push('unexpected control'); }
    }
  });
  await drive(follower, player, 3500);
  // Let the next room read succeed before the delayed report comes back.
  engine.act(room, ALEX, 'pause', { state: 'paused', position: 81 });
  offline = false;
  await drive(follower, player, 2500);
  assert.deepStrictEqual(player.log, [], 'a late seek from an earlier version was discarded');
  await drive(follower, player, 4000);
  assert.strictEqual(player.pos, 81);
  assert.strictEqual(player.playing, false);
  assert.ok(!player.log.includes('unexpected control'));
});

test('the follower says the room moved to another file, and ends when the room is gone; Leave tells the Engine', async () => {
  const engine = new FakeEngine();
  const room = engine.room({ id: 's4', host: ALEX, assetId: 'a1', position: 10 });
  room.members.push(ME);
  const player = new FakePlayer('a1', 10, true);
  const { follower, events } = makeFollower(engine, room, player);
  engine.act(room, ALEX, 'changeTitle', { assetId: 'a2', position: 0 });
  await drive(follower, player, 3000);
  assert.strictEqual(events.title.length, 1);
  assert.strictEqual(events.title[0].assetId, 'a2');
  await drive(follower, player, 2000);
  assert.strictEqual(events.title.length, 1, 'a follower that moved on stops looking');

  const room2 = engine.room({ id: 's5', host: ALEX, assetId: 'a1', position: 10 });
  room2.members.push(ME);
  const p2 = new FakePlayer('a1', 10, true);
  const second = makeFollower(engine, room2, p2);
  engine.rooms.delete('s5');
  await drive(second.follower, p2, 3000);
  assert.deepStrictEqual(second.events.ended, ['The session ended.']);

  const room3 = engine.room({ id: 's6', host: ALEX, assetId: 'a1', position: 10 });
  room3.members.push(ME);
  const third = makeFollower(engine, room3, new FakePlayer('a1', 10, true));
  await third.follower.leave();
  assert.ok(engine.calls.includes('POST /sessions/s6/leave'));
  assert.ok(!room3.members.includes(ME));
});

/* ================================================================== 2. the whole page ================================= */

function fakeElement(tag) {
  const classes = new Set();
  const node = {
    tagName: String(tag).toUpperCase(), children: [], parentNode: null, attrs: {}, style: {}, hidden: false, listeners: {}, _text: '',
    classList: {
      add: (c) => classes.add(c), remove: (c) => classes.delete(c), contains: (c) => classes.has(c), has: (c) => classes.has(c),
      toggle: (c, on) => { if (on === undefined ? !classes.has(c) : on) { classes.add(c); } else { classes.delete(c); } }
    },
    set className(v) { classes.clear(); String(v).split(/\s+/).filter(Boolean).forEach((c) => classes.add(c)); },
    get className() { return Array.from(classes).join(' '); },
    set textContent(v) { node.children.forEach((c) => { c.parentNode = null; }); node.children = []; node._text = String(v); },
    get textContent() { return node._text + node.children.map((c) => c.textContent).join(''); },
    appendChild(child) { child.parentNode = node; node.children.push(child); return child; },
    removeChild(child) { node.children = node.children.filter((c) => c !== child); child.parentNode = null; return child; },
    replaceChild(next, old) { node.children = node.children.map((c) => (c === old ? next : c)); next.parentNode = node; old.parentNode = null; return old; },
    get firstChild() { return node.children[0] || null; },
    setAttribute(k, v) { node.attrs[k] = String(v); },
    getAttribute(k) { return k in node.attrs ? node.attrs[k] : null; },
    hasAttribute(k) { return k in node.attrs; },
    removeAttribute(k) { delete node.attrs[k]; },
    addEventListener(type, fn) { (node.listeners[type] = node.listeners[type] || []).push(fn); },
    removeEventListener(type, fn) { node.listeners[type] = (node.listeners[type] || []).filter((f) => f !== fn); },
    click() { (node.listeners.click || []).forEach((fn) => fn({})); },
    emit(type) { (node.listeners[type] || []).forEach((fn) => fn({})); },
    focus() { globalThis.document.activeElement = node; }, blur() {}, scrollIntoView() {},
    getBoundingClientRect() { return node._rect || { left: 0, right: 100, top: 0, bottom: 50, width: 100, height: 50 }; },
    contains(other) { for (let n = other; n; n = n.parentNode) { if (n === node) { return true; } } return false; },
    all() { return node.children.reduce((list, c) => list.concat([c], c.all()), []); },
    querySelectorAll(selector) {
      const wanted = selector.replace(/^\./, '').split('.');
      return node.all().filter((n) => wanted.every((c) => n.classList.has(c)));
    },
    querySelector(selector) {
      const key = /^\[data-key="(.+)"\]$/.exec(selector);
      if (key) { return node.all().find((n) => n.getAttribute('data-key') === key[1]) || null; }
      return node.querySelectorAll(selector)[0] || null;
    }
  };
  if (String(tag) === 'video') {
    Object.assign(node, { paused: true, ended: false, currentTime: 0, playbackRate: 1, readyState: 0, duration: NaN, textTracks: [] });
    node.canPlayType = () => '';
    node.load = () => {};
    node.play = () => { if (node.paused) { node.paused = false; node.emit('play'); node.emit('playing'); } return Promise.resolve(); };
    node.pause = () => { if (!node.paused) { node.paused = true; node.emit('pause'); } };
  }
  return node;
}

const byId = {};
['topnav', 'screen', 'dialog', 'toast'].forEach((id) => { byId[id] = fakeElement(id === 'topnav' ? 'header' : 'div'); });
byId.dialog.hidden = true; // the page starts with the dialog hidden
const bodyNode = fakeElement('body');
const headNode = fakeElement('head');
let keydown = null;
globalThis.document = {
  activeElement: null, body: bodyNode, head: headNode,
  getElementById: (id) => byId[id] || null,
  createElement: (tag) => fakeElement(tag),
  createElementNS: (ns, tag) => fakeElement(tag),
  addEventListener(type, fn) { if (type === 'keydown') { keydown = fn; } },
  querySelectorAll() { return []; },
  querySelector(selector) {
    if (selector !== '.focusable.focused') { return null; }
    const all = pageRoots().reduce((l, n) => l.concat(n.all()), []);
    return all.find((n) => n.classList.has('focusable') && n.classList.has('focused')) || null;
  }
};
// The player is a child of the body; the focusable controls under it, the dialog, the screen and the top bar are the page.
function pageRoots() { return [byId.topnav, byId.screen, byId.dialog].concat(bodyNode.children.filter((c) => c.classList.has('player'))); }
bodyNode.contains = (node) => pageRoots().some((root) => root === node || root.contains(node));
document.querySelectorAll = (selector) => pageRoots().reduce((l, n) => l.concat(n.querySelectorAll(selector)), []);
globalThis.getComputedStyle = () => ({ visibility: 'visible' });
globalThis.requestAnimationFrame = undefined;
globalThis.URL = Object.assign(globalThis.URL, { createObjectURL: () => 'blob:x', revokeObjectURL: () => {} });

// A fake hls.js: it starts at the position it was given, then plays, like the real one after the manifest is read.
const hlsStarts = [];
globalThis.Hls = class {
  constructor(config) { this.config = config; this.handlers = {}; this.levels = []; hlsStarts.push(config.startPosition); }
  static isSupported() { return true; }
  on(name, fn) { this.handlers[name] = fn; }
  loadSource(url) { this.url = url; }
  attachMedia(video) {
    Promise.resolve().then(() => {
      video.readyState = 1;
      if (this.config.startPosition > 0) { video.currentTime = this.config.startPosition; }
      if (this.handlers.hlsManifestParsed) { this.handlers.hlsManifestParsed(); }
    });
  }
  destroy() {}
};
Hls.Events = { MANIFEST_PARSED: 'hlsManifestParsed', ERROR: 'hlsError' };
Hls.ErrorTypes = { NETWORK_ERROR: 'networkError', MEDIA_ERROR: 'mediaError' };

const engine = new FakeEngine();
const requested = [];
globalThis.fetch = async (url, init) => {
  const u = String(url);
  const method = (init && init.method) || 'GET';
  requested.push(method + ' ' + u);
  const body = init && init.body ? JSON.parse(init.body) : undefined;
  if (u.endsWith('/devices/current/profiles')) {
    return reply({ status: 200, body: { profiles: [{ profile_id: 'other', display_name: 'Other' }] } });
  }
  if (u.endsWith('/switch-profile')) {
    return reply({ status: 200, body: { access_token: 'test', profile_id: body.profile_id } });
  }
  const watching = engine.handle(method, u, body);
  if (watching) { return reply(watching); }
  if (u.indexOf('.well-known/tuvima') >= 0) { return reply({ status: 200, body: { supported_api_versions: ['1'] } }); }
  if (/\/api\/v1\/playback\/([^/]+)\/manifest/.test(u)) {
    const asset = /\/playback\/([^/]+)\/manifest/.exec(u)[1];
    return reply({ status: 200, body: { assetId: asset, mediaType: 'TV', recommendedDelivery: 'hls', hlsUrl: '/hls/' + asset + '/master.m3u8', hlsStatus: 'ready', resume: { positionSeconds: 5000, durationSeconds: 7000 }, subtitleTracks: [], audioTracks: [] } });
  }
  if (u.indexOf('/api/v1/display/home') >= 0) { return reply({ status: 200, body: { shelves: [] } }); }
  return reply({ status: 200, body: {} });
};

const client = path.join(__dirname, '..', '..', 'clients', 'tv-web');
['api.js', 'tv-rules.js', 'perf.js', 'universe.js', 'nav.js', 'find-another.js', 'watch-together.js', 'watch-together-chat.js', 'player-logic.js', 'player.js'].forEach((f) => require(path.join(client, f)));

// Runs the captured 500 ms timers (the player's look at itself) with the clock, the fake video and the Engine moving together.
async function driveClock(ms) {
  for (let spent = 0; spent < ms; spent += 500) {
    clock.ms += 500;
    document.querySelectorAll('.player-video').forEach((v) => { if (!v.paused) { v.currentTime += 0.5 * v.playbackRate; } });
    for (const t of intervals.slice()) { if (t.fn && t.ms === 500) { t.fn(); } }
    await flush();
  }
}
const dialogText = () => (byId.dialog.hidden ? '' : byId.dialog.textContent);
const dialogButton = (key) => byId.dialog.all().find((n) => n.getAttribute('data-key') === key);
const players = () => bodyNode.children.filter((c) => c.classList.has('player'));
const videoOf = () => players()[0] && players()[0].all().find((n) => n.tagName === 'VIDEO');
const leaves = () => engine.calls.filter((c) => c.indexOf('/leave') >= 0);

(async () => {
  window.tizen = { application: { getCurrentApplication: () => ({ exit() {} }) } };
  require(path.join(client, 'app.js'));
  await flush(); await flush();
  const app = window.TV.app;

  const room = engine.room({ id: 'room-1', host: ALEX, assetId: 'episode-1', workId: null, state: 'playing', position: 600 });

  test('an invitation from the Dashboard appears as a window naming who invited you, with Join and Not now', async () => {
    assert.strictEqual(byId.dialog.hidden, true, 'nothing is showing before the first look');
    await app.watchTogether.pollInvites();
    assert.ok(dialogText().indexOf('Alex invited you to watch together') >= 0, dialogText());
    assert.ok(dialogButton('watch-join') && dialogButton('watch-join').textContent === 'Join');
    assert.ok(dialogButton('watch-decline') && dialogButton('watch-decline').textContent === 'Not now');
    assert.strictEqual(byId.toast.textContent, '', 'no toast: the invitation is a window');
  });

  test('a refused join is said in the window itself, with the Engine\'s own sentence', async () => {
    engine.refuseJoin = { code: 'no-access-to-title', message: 'This profile cannot watch this title.' };
    dialogButton('watch-join').click();
    await flush();
    assert.ok(dialogText().indexOf('This profile cannot watch this title.') >= 0, dialogText());
    assert.ok(dialogButton('watch-join'), 'the window stays so the person can try again or say Not now');
    assert.strictEqual(players().length, 0);
    engine.refuseJoin = null;
  });

  test('joining starts the player at the room\'s place, playing, on the room\'s file, with who is here', async () => {
    clock.ms += 2000; // the room has moved on since the invitation was read; the join answer carries where it is now
    dialogButton('watch-join').click();
    await flush(); await flush();
    assert.strictEqual(byId.dialog.hidden, true, 'the window closed');
    assert.strictEqual(players().length, 1, 'the player opened');
    assert.ok(requested.some((r) => r.indexOf('/api/v1/playback/episode-1/manifest') >= 0), 'it asked for the room\'s file');
    const started = hlsStarts[hlsStarts.length - 1];
    assert.ok(Math.abs(started - engine.now(room)) < 1, 'it started at the room\'s place, not at the saved resume point 5000: ' + started + ' vs ' + engine.now(room));
    assert.strictEqual(videoOf().paused, false, 'the room is playing, so it plays');
    assert.ok(players()[0].textContent.indexOf('Together') >= 0);
    assert.ok(players()[0].textContent.indexOf('With Alex') >= 0);
    assert.ok(engine.calls.includes('POST /sessions/room-1/join'));
  });

  test('the room pausing pauses this TV, and it never sends that pause back', async () => {
    await driveClock(2000);
    engine.act(room, ALEX, 'pause', { state: 'paused' });
    await driveClock(2500);
    assert.ok(players()[0].textContent.indexOf('Alex paused') >= 0, 'who paused is shown: ' + players()[0].textContent);
    await driveClock(2000);
    assert.strictEqual(videoOf().paused, true);
    assert.ok(Math.abs(videoOf().currentTime - engine.now(room)) < 1.5, videoOf().currentTime + ' vs ' + engine.now(room));
    assert.ok(engine.calls.some((c) => c.indexOf('/report') >= 0), 'the place was reported');
    assert.ok(!engine.calls.some((c) => c.indexOf('/control') >= 0));
  });

  test('the room playing again, then someone jumping, is followed', async () => {
    engine.act(room, ALEX, 'play', { state: 'playing' });
    await driveClock(4000);
    assert.strictEqual(videoOf().paused, false);
    engine.act(room, ALEX, 'seek', { position: 2400 });
    await driveClock(4000);
    assert.ok(Math.abs(videoOf().currentTime - engine.now(room)) < 2, videoOf().currentTime + ' vs ' + engine.now(room));
    assert.ok(!engine.calls.some((c) => c.indexOf('/control') >= 0), 'following never answers back');
  });

  test('the room moving to another episode opens that episode here, from the room\'s place, still in the room', async () => {
    const before = hlsStarts.length;
    engine.act(room, ALEX, 'changeTitle', { assetId: 'episode-2', position: 0 });
    await driveClock(4000);
    assert.ok(requested.some((r) => r.indexOf('/api/v1/playback/episode-2/manifest') >= 0), 'the new file was asked for');
    assert.strictEqual(hlsStarts.length, before + 1, 'one new player started');
    assert.ok(hlsStarts[hlsStarts.length - 1] < 5, 'at the beginning of the new episode: ' + hlsStarts[hlsStarts.length - 1]);
    assert.strictEqual(players().length, 1, 'one player on screen');
    assert.deepStrictEqual(leaves(), [], 'changing episode is not leaving');
    assert.ok(room.members.includes(ME));
    await driveClock(3000);
    assert.ok(Math.abs(videoOf().currentTime - engine.now(room)) < 2.5);
  });

  test('a person pausing on this TV tells the room', async () => {
    videoOf().pause();
    await driveClock(1000);
    assert.ok(engine.calls.some((c) => c.indexOf('POST /sessions/room-1/control {"action":"pause"}') === 0 || c === 'POST /sessions/room-1/control {"action":"pause"}'), engine.calls.join(' | '));
    assert.strictEqual(room.state, 'paused');
  });

  test('Leave leaves the room and closes the player', async () => {
    const leave = players()[0].all().find((n) => n.getAttribute('data-key') === 'watch-leave');
    assert.ok(leave, 'the player has a Leave button');
    assert.strictEqual(leave.textContent, 'Leave');
    leave.click();
    await flush();
    assert.strictEqual(players().length, 0, 'the player closed');
    assert.deepStrictEqual(leaves(), ['POST /sessions/room-1/leave']);
    assert.ok(!room.members.includes(ME));
  });

  test('Not now turns the invitation down and it does not come back', async () => {
    const other = engine.room({ id: 'room-2', host: ALEX, assetId: 'episode-9', state: 'playing', position: 5 });
    await app.watchTogether.pollInvites();
    assert.ok(dialogText().indexOf('Alex invited you') >= 0);
    dialogButton('watch-decline').click();
    await flush();
    assert.ok(engine.calls.includes('POST /sessions/room-2/decline'));
    assert.strictEqual(byId.dialog.hidden, true);
    await app.watchTogether.pollInvites();
    assert.strictEqual(byId.dialog.hidden, true, 'it is not offered again');
    assert.ok(other);
  });

  // Deliver the request to the Engine but hold the response while the next invitation poll runs.
  async function holdJoin(id) {
    const joining = engine.room({ id, host: ALEX, assetId: 'episode-6', position: 45 });
    await app.watchTogether.pollInvites();
    let deliver;
    const network = globalThis.fetch;
    globalThis.fetch = async (url, init) => {
      const answer = await network(url, init);
      if (!url.endsWith('/join')) { return answer; }
      return new Promise((resolve, reject) => {
        deliver = (result) => {
          if (result === 'lost') { reject(new TypeError('Connection lost')); }
          else { resolve(result || answer); }
        };
      });
    };
    try {
      dialogButton('watch-join').click();
      dialogButton('watch-join').click();
      await flush();
    } finally {
      globalThis.fetch = network;
    }
    assert.strictEqual(engine.calls.filter((c) => c === 'POST /sessions/' + id + '/join').length, 1);
    assert.ok(joining.members.includes(ME));
    return { joining, deliver };
  }

  test('a poll after the Engine has accepted Join cannot dismiss a delayed success', async () => {
    const { joining, deliver } = await holdJoin('slow');
    clock.ms += WT.POLL_MS;
    await app.watchTogether.pollInvites();
    // A compatible v1 server may omit optional fields, add others and format GUIDs differently.
    const answer = engine.dto(joining);
    delete answer.workId;
    answer.sessionId = answer.sessionId.toUpperCase();
    answer.futureField = 'ignored';
    deliver(reply({ status: 200, body: answer }));
    await flush();
    assert.strictEqual(players().length, 1, 'the accepted invitation opened one player');
    players()[0].all().find((n) => n.getAttribute('data-key') === 'watch-leave').click();
    await flush();
  });

  test('after a lost Join answer, another poll leaves a manual retry at the current room position', async () => {
    const { joining, deliver } = await holdJoin('lost');
    deliver('lost');
    await flush();
    clock.ms += WT.POLL_MS;
    await app.watchTogether.pollInvites();
    assert.ok(dialogButton('watch-join'), 'the consumed invitation still has a retry');
    assert.match(dialogText(), /connection/i);
    assert.strictEqual(players().length, 0);
    assert.strictEqual(engine.calls.filter((c) => c === 'POST /sessions/lost/join').length, 1);
    engine.act(joining, ALEX, 'seek', { position: 315 });
    dialogButton('watch-join').click();
    await flush();
    assert.strictEqual(players().length, 1);
    assert.strictEqual(hlsStarts[hlsStarts.length - 1], 315);
    assert.strictEqual(joining.members.length, 2);
    players()[0].all().find((n) => n.getAttribute('data-key') === 'watch-leave').click();
    await flush();
  });

  test('a retry after the Engine removed a silent member asks for a fresh invitation', async () => {
    const { joining, deliver } = await holdJoin('expired');
    deliver('lost');
    await flush();
    joining.members = [ALEX];
    await app.watchTogether.pollInvites();
    dialogButton('watch-join').click();
    await flush();
    assert.match(dialogText(), /new invitation/);
    assert.strictEqual(players().length, 0);
    dialogButton('dialog-ok').click();
    await flush();
  });

  test('Back during Join protects the next dialog from a late reply', async () => {
    const { deliver } = await holdJoin('cancelled');
    keydown({ key: 'Escape', keyCode: 27, preventDefault() {} });
    await flush();
    engine.room({ id: 'new', host: { profileId: 'jo', displayName: 'Jo' }, assetId: 'episode-7' });
    await app.watchTogether.pollInvites();
    assert.match(dialogText(), /Jo invited/);
    deliver();
    await flush();
    assert.strictEqual(players().length, 0);
    assert.match(dialogText(), /Jo invited/);
    dialogButton('watch-decline').click();
    await flush();
  });

  test('a mismatched room answer never opens the wrong title, and retry still respects a refusal', async () => {
    const { deliver } = await holdJoin('incompatible');
    deliver(reply({ status: 200, body: { sessionId: 'other', assetId: 'other' } }));
    await flush();
    await app.watchTogether.pollInvites();
    assert.match(dialogText(), /updates/);
    engine.refuseJoin = { code: 'kid-not-allowed', message: 'A parent needs to allow this.' };
    dialogButton('watch-join').click();
    await flush();
    engine.refuseJoin = null;
    assert.match(dialogText(), /parent/);
    assert.strictEqual(players().length, 0);
    dialogButton('watch-decline').click();
    await flush();
  });

  test('a Join answer from an earlier profile never starts playback for another profile', async () => {
    const { deliver } = await holdJoin('switched');
    await window.TV.api.switchProfile('other');
    deliver();
    await flush();
    assert.strictEqual(players().length, 0);
    assert.strictEqual(byId.dialog.hidden, true);
    await window.TV.api.switchProfile(ME.profileId);
  });

  test('no invitation interrupts a playing picture; it is shown when the player closes', async () => {
    const later = engine.room({ id: 'room-3', host: ALEX, assetId: 'episode-3', state: 'playing', position: 0 });
    later.members.push(ME);
    app.watchTogether.playTogether(engine.dto(later));
    await flush(); await flush();
    assert.strictEqual(players().length, 1);
    engine.room({ id: 'room-4', host: ALEX, assetId: 'episode-4', state: 'playing', position: 0 });
    await app.watchTogether.pollInvites();
    assert.strictEqual(byId.dialog.hidden, true, 'the player is open, so the invitation waits');
    const leave = players()[0].all().find((n) => n.getAttribute('data-key') === 'watch-leave');
    leave.click();
    await flush();
    await app.watchTogether.pollInvites();
    assert.ok(dialogText().indexOf('Alex invited you') >= 0, 'now it shows');
    dialogButton('watch-decline').click();
    await flush();
  });

  test('a room that ends while this TV watches closes the player and says so in plain words, without leaving', async () => {
    const ending = engine.room({ id: 'room-5', host: ALEX, assetId: 'episode-5', state: 'playing', position: 0 });
    ending.members.push(ME);
    const callsBefore = leaves().length;
    app.watchTogether.playTogether(engine.dto(ending));
    await driveClock(1500);
    assert.strictEqual(players().length, 1);
    engine.rooms.delete('room-5');
    await driveClock(3000);
    assert.strictEqual(players().length, 0, 'the player closed');
    assert.ok(dialogText().indexOf('The session ended.') >= 0, dialogText());
    assert.strictEqual(leaves().length, callsBefore, 'the room was already gone: no leave sent');
  });

  // Hold a device response while the previous credentials still work and a new invitation arrives.
  async function holdDeviceRequest(path, activate) {
    let deliver;
    const network = globalThis.fetch;
    globalThis.fetch = async (url, init) => {
      const answer = await network(url, init);
      if (!url.endsWith(path)) { return answer; }
      return new Promise((resolve) => { deliver = () => resolve(answer); });
    };
    try {
      activate();
      await flush();
      assert.ok(deliver, 'the device request reached the Engine');
      return deliver;
    } finally {
      globalThis.fetch = network;
    }
  }

  const screenButton = (key) => byId.screen.all().find((n) => n.getAttribute('data-key') === key);

  test('an invitation cannot open while changing profiles, and polling resumes for the new profile', async () => {
    dialogButton('dialog-ok').click();
    app.go('profiles');
    await flush();
    const deliver = await holdDeviceRequest('/switch-profile', () => screenButton('profile:other').click());
    engine.room({ id: 'old-profile', host: ALEX, assetId: 'episode-6' });
    await app.watchTogether.pollInvites();
    const duringSwitch = dialogText();
    engine.rooms.delete('old-profile');
    deliver();
    await flush();
    assert.strictEqual(window.TV.api.profileId(), 'other');
    assert.strictEqual(duringSwitch, '');
    engine.room({ id: 'new-profile', host: ALEX, assetId: 'episode-7' });
    await app.watchTogether.pollInvites();
    assert.match(dialogText(), /Alex invited/);
    dialogButton('watch-decline').click();
    await flush();
  });

  test('a slow device removal cannot show the signed-out profile’s invitation on the pairing screen', async () => {
    app.go('settings');
    await flush();
    screenButton('signout').click();
    const deliver = await holdDeviceRequest('/devices/d', () => dialogButton('dialog-ok').click());
    engine.room({ id: 'sign-out', host: ALEX, assetId: 'episode-8' });
    await app.watchTogether.pollInvites();
    const duringRemoval = dialogText();
    deliver();
    await flush();
    assert.strictEqual(window.TV.api.isSignedIn(), false);
    assert.strictEqual(dialogText(), '');
    assert.strictEqual(duringRemoval, '');
  });

  let failed = 0;
  for (const [name, fn] of tests) {
    try { await fn(); console.log('ok   - ' + name); } catch (e) { failed++; console.error('FAIL ' + name + '\n  ' + (e && e.stack)); }
  }
  Date.now = realNow;
  if (failed) { process.exit(1); }
  console.log(tests.length + ' passed');
  process.exit(0);
})().catch((e) => { console.error(e); process.exit(1); });
