// Behaviour checks for Watch Together chat on the TV web client (spec watch-together-v5, packet WT5-WP10). A television only reads the
// room and reacts: nothing at all is drawn unless the Engine says chat is available (the TV is paired with Tuvima ID), the first-use
// card comes from the Engine, the chat pass comes before the seat ticket, the first frame to Tuvima Social is
// { t: 'join', ticket, pass }, and nothing is kept once the room is left. Stand-ins for the Engine, the Social socket and Tuvima ID
// (the device sign-in) answer the way the contract describes (engineering/contracts/self-hosted-apps-contract.md section 14).
// Plain Node, no packages.
'use strict';

const assert = require('assert');
const path = require('path');

globalThis.window = globalThis;
globalThis.TV = {};

require(path.join(__dirname, '../../clients/tv-web/watch-together-chat.js'));
require(path.join(__dirname, '../../clients/tv-web/player-logic.js'));

const C = globalThis.TV.watchTogetherChat;
const L = globalThis.TV.playerLogic || globalThis.TV.player_logic || null;

/* ---- stand-ins ---- */

const CARD = { title: 'Chat while you watch', points: ['Messages are not kept.', 'Only people in the room see them.'], accept: 'Chat', decline: 'Not now', agreed: false };
const CAPS = { people: 25, chars: 500, rooms: 3 };
const status = (patch) => Object.assign({ sessionId: 's1', available: true, on: true, reason: '', heading: 'Movie night', caps: CAPS }, patch);

function apiError(statusCode, code) {
  const e = new Error(code || 'error');
  e.name = 'ApiError';
  e.status = statusCode;
  e.code = code || '';
  return e;
}

class FakeEngine {
  constructor() {
    this.status = status();
    this.card = Object.assign({}, CARD);
    this.calls = [];
    this.seatError = null;
    this.statusError = null;
    this.seatCount = 0;
  }
  api() {
    return {
      chatStatus: async (id) => { this.calls.push('status:' + id); if (this.statusError) { throw this.statusError; } return this.status; },
      setChat: async (id, on) => { this.calls.push('setChat:' + id + ':' + on); this.status = Object.assign({}, this.status, { on }); return this.status; },
      chatSeat: async (id) => {
        this.calls.push('seat:' + id);
        if (this.seatError) { throw this.seatError; }
        this.seatCount++;
        return { ticket: 'ticket-' + this.seatCount, address: 'wss://social.example/rooms/abc', heading: 'Movie night', seat: 'seat-me', caps: CAPS };
      },
      chatCard: async () => { this.calls.push('card'); return this.card; },
      setChatCard: async (agreed) => { this.calls.push('putCard:' + agreed); this.card = Object.assign({}, this.card, { agreed }); return this.card; }
    };
  }
}

class FakeSocket {
  constructor(address) { this.address = address; this.sent = []; this.closed = false; FakeSocket.all.push(this); }
  send(text) { this.sent.push(JSON.parse(text)); }
  close() { this.closed = true; }
  open() { if (this.onopen) { this.onopen(); } }
  receive(frame) { if (this.onmessage) { this.onmessage({ data: typeof frame === 'string' ? frame : JSON.stringify(frame) }); } }
  drop() { if (this.onclose) { this.onclose(); } }
}
FakeSocket.all = [];

class FakePass {
  constructor(initial) {
    this.pass = initial || null; this.had = !!initial; this.begins = 0; this.waits = 0; this.forgotten = false; this.unavailable = false;
    this.release = null; this.learned = [];
  }
  learn(address, clientId) { this.learned.push({ address, clientId }); }
  held() { return this.pass; }
  hadPass() { return this.had; }
  async begin() { this.begins++; return this.unavailable ? { unavailable: true } : { code: { deviceCode: 'dev', userCode: 'WXYZ-1234', verificationUri: 'https://id.example/device', expiresIn: 600, interval: 5 } }; }
  wait() { this.waits++; return new Promise((resolve) => { this.release = (outcome) => { if (outcome === 'approved') { this.pass = 'pass-1'; this.had = true; } resolve(outcome); }; }); }
  forget() { this.pass = null; this.had = false; this.forgotten = true; }
}

const flush = async () => { for (let i = 0; i < 6; i++) { await new Promise((r) => setImmediate(r)); } };

function build(options) {
  const o = options || {};
  const engine = o.engine || new FakeEngine();
  const pass = o.pass || new FakePass('pass-1');
  const clock = { ms: 1000000 };
  const timers = [];
  const changes = [];
  const chat = C.createChat({
    api: engine.api(),
    pass,
    openSocket: (address) => new FakeSocket(address),
    now: () => clock.ms,
    setTimer: (fn, ms) => { timers.push({ fn, ms, live: true }); return timers.length; },
    clearTimer: (id) => { if (timers[id - 1]) { timers[id - 1].live = false; } },
    onChange: (state) => changes.push(state),
    autoRefresh: false
  });
  return { chat, engine, pass, clock, timers, changes, socket: () => FakeSocket.all[FakeSocket.all.length - 1] };
}

// A room with chat joined: follow, agree, open the panel, let the socket open and the room answer.
async function joined(options) {
  const h = build(options);
  h.engine.card = Object.assign({}, CARD, { agreed: true });
  h.chat.follow('s1');
  await flush();
  h.chat.openPanel();
  await flush();
  const socket = h.socket();
  socket.open();
  socket.receive({ t: 'joined', seat: 'seat-me', here: [{ seat: 'seat-me', name: 'Sam' }, { seat: 'seat-al', name: 'Alex' }], space: { name: 'Movie night' } });
  await flush();
  return Object.assign(h, { sock: socket });
}

const tests = [];
const test = (name, fn) => tests.push([name, fn]);

/* ---- what is drawn ---- */

test('chat is drawn only when the Engine says it is available (or the plan lapsed after agreeing)', () => {
  assert.strictEqual(C.surfaceOf(null, true), 'nothing');
  assert.strictEqual(C.surfaceOf(status({ available: false, reason: 'hidden' }), true), 'nothing');
  assert.strictEqual(C.surfaceOf(status({ available: false, reason: 'unavailable' }), true), 'nothing');
  assert.strictEqual(C.surfaceOf(status({ available: false, reason: 'off' }), true), 'nothing');
  assert.strictEqual(C.surfaceOf(status({ available: false, reason: 'not_in_plan' }), false), 'nothing');
  assert.strictEqual(C.surfaceOf(status({ available: false, reason: 'not_in_plan' }), true), 'paused');
  assert.strictEqual(C.surfaceOf(status(), false), 'chat');
});

test('a TV not paired with Tuvima ID draws nothing and asks nothing more of the Engine', async () => {
  const h = build();
  h.engine.status = status({ available: false, on: false, reason: 'hidden' });
  h.chat.follow('s1');
  await flush();
  assert.strictEqual(h.chat.surface(), 'nothing');
  assert.deepStrictEqual(h.engine.calls, ['status:s1'], 'no card, no seat');
  h.chat.openPanel();
  await flush();
  assert.strictEqual(h.chat.state().panelOpen, false);
  assert.strictEqual(C.panelModel(h.chat.state()).items.length, 0);
  assert.deepStrictEqual(C.stripLines(h.chat.state()), []);
  assert.strictEqual(FakeSocket.all.length, 0);
});

test('an Engine that cannot be reached leaves chat undrawn and throws nothing', async () => {
  const h = build();
  h.engine.statusError = new TypeError('network down');
  h.chat.follow('s1');
  await flush();
  assert.strictEqual(h.chat.surface(), 'nothing');
});

test('a lapsed plan after agreeing shows the quiet "Chat is paused" card and no controls', async () => {
  const h = build();
  h.engine.status = status({ available: false, on: false, reason: 'not_in_plan' });
  h.engine.card = Object.assign({}, CARD, { agreed: true });
  h.chat.follow('s1');
  await flush();
  assert.strictEqual(h.chat.surface(), 'paused');
  const model = C.panelModel(h.chat.state());
  assert.strictEqual(model.items[0].text, 'Chat is paused');
  assert.ok(!model.items.some((i) => i.type === 'row' || i.type === 'switch'));
});

test('a lapsed plan for someone who never agreed draws nothing', async () => {
  const h = build();
  h.engine.status = status({ available: false, on: false, reason: 'not_in_plan' });
  h.chat.follow('s1');
  await flush();
  assert.strictEqual(h.chat.surface(), 'nothing');
});

/* ---- the first-use card ---- */

test('the first-use card comes from the Engine, nothing connects until the person chooses Chat, and the answer is kept on the Engine', async () => {
  const h = build();
  h.chat.follow('s1');
  await flush();
  assert.strictEqual(h.chat.state().agreed, false);
  h.chat.openPanel();
  await flush();
  assert.strictEqual(FakeSocket.all.length, 0, 'no seat taken before agreeing');
  assert.ok(!h.engine.calls.some((c) => c.indexOf('seat') === 0));
  const model = C.panelModel(h.chat.state());
  assert.strictEqual(model.items[0].text, CARD.title);
  assert.deepStrictEqual(model.items.filter((i) => i.type === 'row').map((i) => i.text), ['Chat', 'Not now']);
  assert.strictEqual(model.focusKey, 'chat-accept');
  await h.chat.acceptCard();
  await flush();
  assert.ok(h.engine.calls.indexOf('putCard:true') >= 0, 'agreed is stored on the Engine for this profile');
  assert.strictEqual(h.chat.state().agreed, true);
  assert.strictEqual(FakeSocket.all.length, 1, 'the room is joined once the person agreed');
});

/* ---- the room ---- */

test('the chat pass comes first, then the seat ticket, and the first frame is join with the ticket and the pass', async () => {
  const h = await joined();
  assert.deepStrictEqual(h.engine.calls.filter((c) => c.indexOf('seat') === 0), ['seat:s1']);
  assert.strictEqual(h.sock.address, 'wss://social.example/rooms/abc');
  assert.deepStrictEqual(h.sock.sent[0], { t: 'join', ticket: 'ticket-1', pass: 'pass-1' });
  assert.strictEqual(h.chat.state().phase, 'joined');
  assert.strictEqual(h.chat.state().peopleHere, 2);
  assert.strictEqual(h.chat.state().heading, 'Movie night');
});

test('only a web-socket address is ever opened', async () => {
  assert.strictEqual(C.isSocketAddress('wss://social.example/r'), true);
  assert.strictEqual(C.isSocketAddress('ws://social.example/r'), true);
  assert.strictEqual(C.isSocketAddress('https://social.example/r'), false);
  assert.strictEqual(C.isSocketAddress('javascript:alert(1)'), false);
  const engine = new FakeEngine();
  engine.card = Object.assign({}, CARD, { agreed: true });
  const api = engine.api();
  api.chatSeat = async () => ({ ticket: 't', address: 'https://nope', seat: 's' });
  const bad = build({ engine: { api: () => api, status: engine.status, card: engine.card, calls: [] } });
  const socketsBefore = FakeSocket.all.length;
  bad.chat.follow('s1');
  await flush();
  bad.chat.openPanel();
  await flush();
  assert.strictEqual(FakeSocket.all.length, socketsBefore, 'no socket for a bad address');
  assert.strictEqual(bad.chat.state().canRetry, true);
  assert.strictEqual(bad.chat.state().note, 'Chat is unavailable');
});

test('a television reads and reacts only: no write, mute, block or report controls exist', async () => {
  const h = await joined();
  const model = C.panelModel(h.chat.state());
  const rows = model.items.filter((i) => i.type === 'row').map((i) => i.key);
  assert.deepStrictEqual(rows, ['react:laugh', 'react:wow', 'react:heart', 'react:sad']);
  assert.ok(model.items.some((i) => i.text === 'Chat on your phone'));
  assert.ok(!JSON.stringify(model).match(/mute|block|report/i));
  assert.strictEqual(typeof h.chat.say, 'undefined');
});

test('messages, reactions and joins show as plain text rows, and the strip shows the latest three', async () => {
  const h = await joined();
  h.sock.receive({ t: 'said', seat: 'seat-al', name: 'Alex', text: '<b>hi</b>' });
  h.sock.receive({ t: 'said', seat: 'seat-me', name: 'Sam', text: 'hello' });
  h.sock.receive({ t: 'reacted', seat: 'seat-al', r: 'heart' });
  h.sock.receive({ t: 'here', seat: 'seat-jo', name: 'Jo' });
  h.sock.receive({ t: 'left', seat: 'seat-al' });
  const rows = h.chat.state().rows;
  assert.strictEqual(rows[0].text, '<b>hi</b>', 'kept as text; the player only ever sets textContent');
  assert.strictEqual(rows[1].own, true);
  assert.strictEqual(rows[2].text, 'Alex reacted: Heart');
  assert.strictEqual(rows[3].text, 'Jo joined');
  assert.strictEqual(rows[4].text, 'Alex left');
  assert.deepStrictEqual(C.stripLines(h.chat.state()), ['Alex reacted: Heart', 'Jo joined', 'Alex left']);
});

test('frames that are not understood are ignored and the room carries on', async () => {
  const h = await joined();
  h.sock.receive('not json at all');
  h.sock.receive({ t: 'said' });
  h.sock.receive({ t: 'reacted', seat: 'seat-al', r: 'unknown' });
  h.sock.receive({ t: 'mystery' });
  assert.strictEqual(h.chat.state().rows.length, 0);
  assert.strictEqual(h.chat.state().phase, 'joined');
});

test('the room log keeps at most 200 rows', async () => {
  const h = await joined();
  for (let i = 0; i < 250; i++) { h.sock.receive({ t: 'said', seat: 'seat-al', name: 'Alex', text: 'm' + i }); }
  const rows = h.chat.state().rows;
  assert.strictEqual(rows.length, 200);
  assert.strictEqual(rows[199].text, 'm249');
});

test('reactions send the right frame, at most five a second, and only the four known ones', async () => {
  const h = await joined();
  assert.strictEqual(h.chat.react('wow'), true);
  assert.deepStrictEqual(h.sock.sent[1], { t: 'react', r: 'wow' });
  assert.strictEqual(h.chat.react('heart'), false, 'too soon');
  h.clock.ms += 250;
  assert.strictEqual(h.chat.react('heart'), true);
  h.clock.ms += 250;
  assert.strictEqual(h.chat.react('thumbs'), false, 'not one of the four');
  assert.strictEqual(h.sock.sent.length, 3);
});

test('a frame over 4 KB is never sent', () => {
  assert.strictEqual(C.encodeFrame({ t: 'say', text: 'x'.repeat(5000) }), null);
  assert.ok(C.encodeFrame({ t: 'react', r: 'wow' }));
});

/* ---- trouble ---- */

test('try_later asks for a new ticket after 1, 2 and 4 seconds, then stops with a Try again button', async () => {
  const h = await joined();
  const delays = [];
  for (let i = 0; i < 3; i++) {
    h.socket().receive({ t: 'unavailable', reason: 'try_later' });
    const timer = h.timers[h.timers.length - 1];
    delays.push(timer.ms);
    timer.fn();
    await flush();
    h.socket().open();
  }
  assert.deepStrictEqual(delays, [1000, 2000, 4000]);
  h.socket().receive({ t: 'unavailable', reason: 'try_later' });
  assert.strictEqual(h.chat.state().phase, 'stopped');
  assert.strictEqual(h.chat.state().canRetry, true);
  assert.strictEqual(h.chat.state().note, 'Chat is unavailable');
  assert.ok(C.panelModel(h.chat.state()).items.some((i) => i.key === 'chat-retry'));
  assert.strictEqual(h.engine.seatCount, 4, 'a fresh ticket each time');
});

test('server_off, full and not_allowed are never retried and say why in plain words', async () => {
  for (const [reason, expected] of [['server_off', 'Chat is not switched on for this server right now.'], ['full', 'A chat room has 25 seats, and all of them are taken.'], ['not_allowed', 'Chat is not open to you in this room.']]) {
    const h = await joined();
    const timersBefore = h.timers.length;
    h.sock.receive({ t: 'unavailable', reason });
    assert.strictEqual(h.chat.state().phase, 'stopped', reason);
    assert.strictEqual(h.chat.state().note, expected);
    assert.strictEqual(h.timers.length, timersBefore, 'no retry timer for ' + reason);
  }
});

test('a dropped connection is retried like try_later, and being removed or the room closing ends quietly', async () => {
  const h = await joined();
  h.sock.drop();
  assert.strictEqual(h.chat.state().phase, 'connecting');
  const g = await joined();
  g.sock.receive({ t: 'removed' });
  assert.strictEqual(g.chat.state().note, 'You were removed from chat.');
  const k = await joined();
  k.sock.receive({ t: 'closed' });
  assert.strictEqual(k.chat.state().note, 'The chat room has closed.');
  assert.strictEqual(k.chat.state().rows.length, 0, 'nothing is kept');
});

test('a refused seat says why when it should: room limit has a note, hidden says nothing', async () => {
  const h = build();
  h.engine.card = Object.assign({}, CARD, { agreed: true });
  h.engine.seatError = apiError(409, 'chat_room_limit');
  h.chat.follow('s1');
  await flush();
  h.chat.openPanel();
  await flush();
  assert.strictEqual(h.chat.state().note, 'This server can have 3 chat rooms open at once, and they are all in use.');
  const q = build();
  q.engine.card = Object.assign({}, CARD, { agreed: true });
  q.engine.seatError = apiError(403, 'chat_hidden');
  q.chat.follow('s1');
  await flush();
  q.chat.openPanel();
  await flush();
  assert.strictEqual(q.chat.state().note, '');
  const busy = build();
  busy.engine.card = Object.assign({}, CARD, { agreed: true });
  busy.engine.seatError = apiError(503, '');
  busy.chat.follow('s1');
  await flush();
  busy.chat.openPanel();
  await flush();
  assert.strictEqual(busy.timers[busy.timers.length - 1].ms, 1000, 'a busy chat service is retried');
});

/* ---- the chat pass ---- */

test('after the pass ends a quiet line says to sign in again, and nothing else changes', async () => {
  const pass = new FakePass('pass-1');
  const h = await joined({ pass });
  pass.pass = null; // the six hours ended
  await h.chat.refresh();
  assert.strictEqual(h.chat.state().passEnded, true);
  const model = C.panelModel(h.chat.state());
  assert.ok(model.items.some((i) => i.text === 'Sign in again to keep chatting'));
  assert.strictEqual(h.chat.state().phase, 'joined', 'the room already joined carries on');
});

test('with no pass, the large sign-in code shows only while the panel is open and the seat waits until it is approved', async () => {
  const pass = new FakePass(null);
  const h = build({ pass });
  h.engine.card = Object.assign({}, CARD, { agreed: true });
  h.chat.follow('s1');
  await flush();
  assert.strictEqual(pass.begins, 0, 'nobody is looking: no code is started');
  h.chat.openPanel();
  await flush();
  assert.strictEqual(pass.begins, 1);
  assert.strictEqual(h.chat.state().signIn.userCode, 'WXYZ-1234');
  assert.ok(!h.engine.calls.some((c) => c.indexOf('seat') === 0), 'no ticket asked for before the pass exists');
  const model = C.panelModel(h.chat.state());
  const code = model.items.find((i) => i.type === 'code');
  assert.strictEqual(code.text, 'WXYZ-1234');
  assert.ok(model.items.some((i) => i.text === 'Approve this code at Tuvima ID to chat'));
  assert.ok(model.items.some((i) => i.text === 'Open https://id.example/device on your phone or computer'));
  pass.release('approved');
  await flush();
  assert.deepStrictEqual(h.engine.calls.filter((c) => c.indexOf('seat') === 0), ['seat:s1']);
  assert.strictEqual(h.chat.state().signIn, null);
  h.socket().open();
  assert.strictEqual(h.socket().sent[0].pass, 'pass-1');
});

test('when Tuvima ID cannot be reached the panel just says chat is unavailable, with Try again', async () => {
  const pass = new FakePass(null);
  pass.unavailable = true;
  const h = build({ pass });
  h.engine.card = Object.assign({}, CARD, { agreed: true });
  h.chat.follow('s1');
  await flush();
  h.chat.openPanel();
  await flush();
  assert.strictEqual(h.chat.state().note, 'Chat is unavailable');
  assert.strictEqual(h.chat.state().canRetry, true);
});

/* ---- leaving ---- */

test('leaving the room says goodbye, closes the socket and drops every message', async () => {
  const h = await joined();
  h.sock.receive({ t: 'said', seat: 'seat-al', name: 'Alex', text: 'hi' });
  h.chat.follow('');
  assert.deepStrictEqual(h.sock.sent[h.sock.sent.length - 1], { t: 'leave' });
  assert.strictEqual(h.sock.closed, true);
  const state = h.chat.state();
  assert.strictEqual(state.rows.length, 0);
  assert.strictEqual(state.status, null);
  assert.strictEqual(state.sessionId, '');
});

test('a different room starts clean and signing out lets go of the pass', async () => {
  const h = await joined();
  h.chat.follow('s2');
  assert.strictEqual(h.chat.state().rows.length, 0);
  assert.strictEqual(h.chat.state().agreed, false);
  h.chat.reset();
  assert.strictEqual(h.pass.forgotten, true);
});

test('turning chat off for the session closes the room and playback is not involved', async () => {
  const h = await joined();
  await h.chat.setChat(false);
  assert.strictEqual(h.chat.state().started, false);
  assert.strictEqual(h.sock.closed, true);
  assert.ok(C.panelModel(h.chat.state()).items.some((i) => i.type === 'switch' && i.on === false));
});

/* ---- the chat pass (device sign-in) ---- */

function idServer(options) {
  const o = options || {};
  const log = [];
  const clock = { ms: 5000000 };
  let polls = 0;
  const reply = (body, ok = true, statusCode = 200) => ({ ok, status: statusCode, json: async () => body });
  const fetch = async (url, init) => {
    log.push({ url, init });
    if (url === 'https://id.example/.well-known/openid-configuration') {
      return reply({ device_authorization_endpoint: o.deviceEndpoint || 'https://id.example/device/code', token_endpoint: 'https://id.example/token' });
    }
    if (url === 'https://id.example/device/code') {
      return reply({ device_code: 'dev', user_code: 'ABCD-EFGH', verification_uri: 'https://id.example/device', expires_in: 600, interval: 5 });
    }
    if (url === 'https://id.example/token') {
      polls++;
      if (o.denied) { return reply({ error: 'access_denied' }, false, 400); }
      if (polls === 1) { return reply({ error: 'authorization_pending' }, false, 400); }
      if (polls === 2) { return reply({ error: 'slow_down' }, false, 400); }
      return reply({ access_token: 'the-pass', token_type: 'Bearer', expires_in: 21600 });
    }
    throw new Error('unexpected ' + url);
  };
  return { fetch, log, clock, sleeps: [] };
}

test('the device sign-in asks Tuvima ID for a code with scope rooms only and polls until the person approves, slowing down when told', async () => {
  const id = idServer();
  const pass = C.createPass({ config: { idBase: 'https://id.example', clientId: 'library-tv' }, fetch: id.fetch, now: () => id.clock.ms, sleep: async (ms) => { id.sleeps.push(ms); id.clock.ms += ms; } });
  const begin = await pass.begin();
  assert.strictEqual(begin.code.userCode, 'ABCD-EFGH');
  const request = id.log.find((l) => l.url === 'https://id.example/device/code');
  assert.strictEqual(request.init.body, 'client_id=library-tv&scope=rooms');
  assert.strictEqual(await pass.wait(begin.code), 'approved');
  assert.deepStrictEqual(id.sleeps, [5000, 5000, 10000]);
  assert.strictEqual(pass.held(), 'the-pass');
  assert.strictEqual(pass.hadPass(), true);
  id.clock.ms += 6 * 60 * 60 * 1000 + 1000;
  assert.strictEqual(pass.held(), null, 'the six hours are up');
  assert.strictEqual(pass.hadPass(), true, 'so the quiet "Sign in again" line can be shown');
});

test('the device sign-in is unavailable without Tuvima ID details, and refuses endpoints on another site', async () => {
  const none = C.createPass({ config: null, fetch: async () => { throw new Error('must not be called'); } });
  assert.deepStrictEqual(await none.begin(), { unavailable: true });
  const id = idServer({ deviceEndpoint: 'https://evil.example/device/code' });
  const other = C.createPass({ config: { idBase: 'https://id.example', clientId: 'library-tv' }, fetch: id.fetch });
  assert.deepStrictEqual(await other.begin(), { unavailable: true });
});

test('the address of Tuvima ID from the chat status is handed to the sign-in, and a status without it keeps the last one', async () => {
  const pass = new FakePass(null);
  const h = build({ pass });
  h.engine.status = Object.assign({}, h.engine.status, { tuvimaIdAddress: 'https://id.example/', tuvimaIdClientId: 'library-tv' });
  h.chat.follow('s1');
  await flush();
  assert.deepStrictEqual(pass.learned, [{ address: 'https://id.example/', clientId: 'library-tv' }]);
  h.engine.status = Object.assign({}, h.engine.status, { tuvimaIdAddress: null, tuvimaIdClientId: null });
  await h.chat.refresh();
  assert.strictEqual(pass.learned.length, 1, 'nothing new learned, nothing forgotten');
});

test('a sign-in told where Tuvima ID is by the chat status asks it for a code; only an https address is taken', async () => {
  const id = idServer();
  const pass = C.createPass({ config: null, fetch: id.fetch, now: () => id.clock.ms, sleep: async (ms) => { id.clock.ms += ms; } });
  assert.deepStrictEqual(await pass.begin(), { unavailable: true });
  pass.learn('http://id.example/', 'library-tv');
  pass.learn('https://id.example', '');
  assert.deepStrictEqual(await pass.begin(), { unavailable: true }, 'a plain-http address or a missing client id is not taken');
  pass.learn('https://id.example/', 'library-tv');
  const begin = await pass.begin();
  assert.strictEqual(begin.code.userCode, 'ABCD-EFGH');
  assert.ok(String(id.log.find((e) => e.url === 'https://id.example/device/code').init.body).indexOf('client_id=library-tv') >= 0);
});

test('a code that is denied gives no pass', async () => {
  const id = idServer({ denied: true });
  const pass = C.createPass({ config: { idBase: 'https://id.example', clientId: 'library-tv' }, fetch: id.fetch, now: () => id.clock.ms, sleep: async (ms) => { id.clock.ms += ms; } });
  const begin = await pass.begin();
  assert.strictEqual(await pass.wait(begin.code), 'denied');
  assert.strictEqual(pass.held(), null);
});

/* ---- the player's tool row ---- */

test('the Chat tool joins the tool row only when chat can be drawn, and opens the chat panel', () => {
  const logic = globalThis.TV.playerLogic || globalThis.TV.logic || Object.values(globalThis.TV).find((v) => v && typeof v.toolsFor === 'function');
  assert.ok(logic, 'player-logic is loaded');
  const without = logic.toolsFor('episode', { hasEpisodes: true, canBookmark: true }).map((t) => t.key);
  assert.ok(!without.includes('chat'));
  const withChat = logic.toolsFor('episode', { hasEpisodes: true, canBookmark: true, canChat: true });
  assert.deepStrictEqual(withChat.map((t) => t.key), ['episodes', 'audio-subtitles', 'bookmarks', 'chat', 'playback-settings']);
  assert.strictEqual(withChat.find((t) => t.key === 'chat').label, 'Chat');
  assert.strictEqual(logic.PANEL_OF_TOOL.chat, 'chat');
});

(async () => {
  let failed = 0;
  for (const [name, fn] of tests) {
    try { await fn(); console.log('ok   - ' + name); } catch (e) { failed++; console.error('FAIL ' + name + '\n  ' + (e && e.stack)); }
  }
  if (failed) { process.exit(1); }
  console.log(tests.length + ' passed');
  process.exit(0);
})().catch((e) => { console.error(e); process.exit(1); });
