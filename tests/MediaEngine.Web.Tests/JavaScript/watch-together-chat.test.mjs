import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const modulePath = new URL('../../../src/MediaEngine.Web/wwwroot/js/watch-together-chat.js', import.meta.url);
const chat = await import(modulePath.href);
const { LIMITS } = chat;

// ---- Hand-written stand-ins: a socket, a clock with timers and a tiny document that refuses HTML ----------------------------

class FakeSocket {
    constructor(address) {
        this.address = address;
        this.sent = [];
        this.closed = false;
    }
    send(text) { this.sent.push(JSON.parse(text)); }
    close() { this.closed = true; }
    open() { this.onopen?.(); }
    receive(frame) { this.onmessage?.({ data: JSON.stringify(frame) }); }
    drop() { this.onclose?.(); }
}

function createClock() {
    let at = 1_000_000;
    let nextId = 1;
    const timers = new Map();
    return {
        now: () => at,
        advance(ms) { at += ms; },
        setTimer(fn, ms) { const id = nextId++; timers.set(id, { fn, due: at + ms, ms }); return id; },
        clearTimer(id) { timers.delete(id); },
        pending: () => [...timers.values()],
        async fireNext() {
            const [id, timer] = [...timers.entries()].sort((a, b) => a[1].due - b[1].due)[0];
            timers.delete(id);
            at = Math.max(at, timer.due);
            timer.fn();
            await Promise.resolve();
            await Promise.resolve();
        },
    };
}

class FakeElement {
    constructor(tag) {
        this.tag = tag;
        this.attributes = new Map();
        this.children = [];
        this.listeners = new Map();
        this.parent = null;
        this.textContent = '';
        this.scrollTop = 0;
        this.scrollHeight = 0;
        this.clientHeight = 0;
        // The rule under test: nothing is ever drawn as HTML.
        for (const name of ['innerHTML', 'outerHTML']) {
            Object.defineProperty(this, name, { set() { throw new Error(`${name} must never be used`); }, get() { return ''; } });
        }
    }
    setAttribute(name, value) { this.attributes.set(name, String(value)); }
    removeAttribute(name) { this.attributes.delete(name); }
    getAttribute(name) { return this.attributes.get(name) ?? null; }
    appendChild(child) { child.parent = this; this.children.push(child); return child; }
    remove() { if (this.parent) this.parent.children = this.parent.children.filter(child => child !== this); this.parent = null; }
    addEventListener(type, handler) { this.listeners.set(type, handler); }
    querySelector(tag) { return this.children.find(child => child.tag === tag) ?? null; }
    click() { this.listeners.get('click')?.(); }
}

const fakeDocument = { createElement: tag => new FakeElement(tag) };

const labels = { typing: 'is typing', joined: 'joined', left: 'left', reacted: 'reacted:', options: 'Message options', empty: 'No messages yet', reactions: { laugh: 'Laugh', wow: 'Wow', heart: 'Heart', sad: 'Sad' } };

function setup({ seatReplies, pass = 'the-pass', visible = true } = {}) {
    const clock = createClock();
    const list = new FakeElement('ul');
    const typing = new FakeElement('p');
    const menus = [];
    const view = chat.createRoomView(fakeDocument, { list, typing }, labels, menu => menus.push(menu));
    const events = [];
    const sockets = [];
    const seatQueue = [...(seatReplies ?? [])];
    let seatCalls = 0;
    const client = chat.createChatClient({
        fetchSeat: async () => {
            seatCalls++;
            return seatQueue.length > 1 ? seatQueue.shift() : seatQueue[0] ?? { ok: true, ticket: `ticket-${seatCalls}`, address: 'wss://social.example/v1/rooms', seat: 'me', heading: 'Faruqi Library' };
        },
        fetchPass: async () => pass,
        openSocket: address => { const socket = new FakeSocket(address); sockets.push(socket); return socket; },
        view,
        notify: (kind, value, count) => events.push({ kind, value, count }),
        now: clock.now,
        setTimer: clock.setTimer,
        clearTimer: clock.clearTimer,
        labels,
    });
    client.setVisible(visible);
    const flush = async () => { for (let i = 0; i < 6; i++) await Promise.resolve(); };
    return { client, clock, list, typing, view, events, sockets, menus, flush, seatCalls: () => seatCalls };
}

async function join(ctx, here = [{ seat: 'me', name: 'Me' }, { seat: 'maya', name: 'Maya' }]) {
    const connecting = ctx.client.connect();
    await ctx.flush();
    const socket = ctx.sockets.at(-1);
    socket.open();
    socket.receive({ t: 'joined', seat: 'me', room: 'r1', space: { name: 'Faruqi Library' }, here, caps: { people: 25, chars: 500 } });
    await connecting;
    return socket;
}

const rowsOf = ctx => ctx.list.children;

// ---- The join frame and the first answer -------------------------------------------------------------------------------------

test('The first frame on a new connection is a join carrying the seat ticket and the chat pass', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    assert.equal(socket.address, 'wss://social.example/v1/rooms');
    assert.deepEqual(socket.sent[0], { t: 'join', ticket: 'ticket-1', pass: 'the-pass' });
});

test('Joining tells the screen the server name from the room and how many are here, and a late joiner sees an empty room', async () => {
    const ctx = setup();
    await join(ctx);

    const joined = ctx.events.find(event => event.kind === 'joined');
    assert.deepEqual(joined, { kind: 'joined', value: 'Faruqi Library', count: 2 });
    assert.equal(rowsOf(ctx).length, 1, 'only the quiet empty line, no history');
    assert.equal(rowsOf(ctx)[0].textContent, 'No messages yet');
});

test('A connection without a chat pass stops with a sign-in note and never opens a socket', async () => {
    const ctx = setup({ pass: null });
    await ctx.client.connect();

    assert.equal(ctx.sockets.length, 0);
    assert.deepEqual(ctx.events.at(-1), { kind: 'stopped', value: 'needs_tuvima_id', count: 0 });
});

test('A refused seat stops quietly and an unreachable chat service is retried with a new ticket', async () => {
    const refused = setup({ seatReplies: [{ ok: false, code: 'chat_off' }] });
    await refused.client.connect();
    assert.deepEqual(refused.events.at(-1), { kind: 'stopped', value: 'chat_off', count: 0 });
    assert.equal(refused.clock.pending().length, 0);

    const busy = setup({ seatReplies: [{ ok: false, code: 'chat_unavailable' }] });
    await busy.client.connect();
    assert.equal(busy.events.at(-1).kind, 'retrying');
    assert.equal(busy.clock.pending().length, 1);
});

test('Only a web socket address is ever opened', async () => {
    assert.equal(chat.isSocketAddress('wss://social.example/v1/rooms'), true);
    assert.equal(chat.isSocketAddress('ws://localhost:5230/v1/rooms'), true);
    assert.equal(chat.isSocketAddress('https://evil.example/'), false);
    assert.equal(chat.isSocketAddress('javascript:alert(1)'), false);

    const ctx = setup({ seatReplies: [{ ok: true, ticket: 't', address: 'https://evil.example/', seat: 'me' }] });
    await ctx.client.connect();
    assert.equal(ctx.sockets.length, 0);
});

// ---- Frames from the room ----------------------------------------------------------------------------------------------------

test('A said frame is drawn as plain text and never as HTML or a link', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    socket.receive({ t: 'said', id: 'm1', seat: 'maya', name: 'Maya', text: '<img src=x onerror=alert(1)> https://example.test/a', at: 'now' });

    const row = rowsOf(ctx).at(-1);
    assert.equal(row.children[0].textContent, 'Maya');
    assert.equal(row.children[1].textContent, '<img src=x onerror=alert(1)> https://example.test/a');
    assert.equal(row.children.some(child => child.tag === 'a'), false, 'a link is only text');
});

test('Your own messages have no options button and other people\'s open the menu with ids and a name only', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    socket.receive({ t: 'said', id: 'm1', seat: 'me', name: 'Me', text: 'hello', at: 'now' });
    socket.receive({ t: 'said', id: 'm2', seat: 'maya', name: 'Maya', text: 'hi', at: 'now' });

    const own = rowsOf(ctx).at(-2);
    const theirs = rowsOf(ctx).at(-1);
    assert.equal(own.children.length, 2);
    const button = theirs.children[2];
    assert.equal(button.getAttribute('aria-label'), 'Message options');
    button.click();
    assert.deepEqual(ctx.menus, [{ id: 'm2', seat: 'maya', name: 'Maya' }]);
});

test('Chat text never reaches the screen\'s events, only that something happened', async () => {
    const ctx = setup({ visible: false });
    const socket = await join(ctx);

    socket.receive({ t: 'said', id: 'm1', seat: 'maya', name: 'Maya', text: 'a secret sentence', at: 'now' });

    assert.equal(JSON.stringify(ctx.events).includes('a secret sentence'), false);
    assert.equal(ctx.events.filter(event => event.kind === 'unread').length, 1);
    socket.receive({ t: 'said', id: 'm2', seat: 'maya', name: 'Maya', text: 'again', at: 'now' });
    assert.equal(ctx.events.filter(event => event.kind === 'unread').length, 1, 'told once until the panel is seen again');
});

test('Reactions, someone arriving and someone leaving are quiet lines with names from the room', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    socket.receive({ t: 'here', seat: 'sam', name: 'Sam', joined: 'now' });
    socket.receive({ t: 'reacted', seat: 'sam', r: 'heart', at: 'now' });
    socket.receive({ t: 'left', seat: 'sam' });

    const lines = rowsOf(ctx).map(row => row.textContent);
    assert.deepEqual(lines, ['Sam joined', 'Sam reacted: Heart', 'Sam left']);
    assert.deepEqual(ctx.events.filter(event => event.kind === 'presence').map(event => event.count), [3, 2]);
});

test('A typing frame shows the name for four seconds and then clears', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    socket.receive({ t: 'typing', seat: 'maya' });
    assert.equal(ctx.typing.textContent, 'Maya is typing');
    await ctx.clock.fireNext();
    assert.equal(ctx.typing.textContent, '');
});

test('Removed and closed end the room and tell the screen', async () => {
    const removed = setup();
    const removedSocket = await join(removed);
    removedSocket.receive({ t: 'removed' });
    assert.equal(removed.events.at(-1).kind, 'removed');
    assert.equal(removed.client.phase, 'ended');
    assert.equal(removedSocket.closed, true);

    const closed = setup();
    const closedSocket = await join(closed);
    closedSocket.receive({ t: 'closed' });
    assert.equal(closed.events.at(-1).kind, 'closed');
});

test('Error and ok frames are reported by their code and their name', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    socket.receive({ t: 'error', code: 'too_long' });
    socket.receive({ t: 'ok', for: 'report' });

    assert.deepEqual(ctx.events.slice(-2), [{ kind: 'error', value: 'too_long', count: 0 }, { kind: 'done', value: 'report', count: 0 }]);
});

test('A frame that is not JSON, has no type or is far too large is ignored', async () => {
    assert.equal(chat.parseFrame('not json'), null);
    assert.equal(chat.parseFrame('{"x":1}'), null);
    assert.equal(chat.parseFrame('[]'), null);
    assert.equal(chat.parseFrame('x'.repeat(LIMITS.frameBytes * 5)), null);
    assert.deepEqual(chat.parseFrame('{"t":"typing","seat":"a"}'), { t: 'typing', seat: 'a' });
});

// ---- unavailable: retry rule --------------------------------------------------------------------------------------------------

test('On try_later a new ticket is fetched and the room retried with a growing wait, three times at most', async () => {
    const ctx = setup();
    const connecting = ctx.client.connect();
    await ctx.flush();

    const delays = [];
    for (let round = 0; round < 3; round++) {
        ctx.sockets.at(-1).receive({ t: 'unavailable', reason: 'try_later' });
        delays.push(ctx.clock.pending()[0].ms);
        await ctx.clock.fireNext();
        await ctx.flush();
    }
    assert.deepEqual(delays, [1000, 2000, 4000]);
    assert.equal(ctx.seatCalls(), 4, 'one first ticket and a fresh ticket for each retry');
    assert.deepEqual(ctx.sockets.map(socket => socket.sent.length), [0, 0, 0, 0]);

    ctx.sockets.at(-1).receive({ t: 'unavailable', reason: 'try_later' });
    assert.equal(ctx.clock.pending().length, 0, 'no fourth retry');
    assert.deepEqual(ctx.events.at(-1), { kind: 'unavailable', value: 'try_later', count: 0 });
    void connecting;
});

test('server_off, full and not_allowed are quiet notes and never retried', async () => {
    for (const reason of ['server_off', 'full', 'not_allowed']) {
        const ctx = setup();
        await ctx.client.connect();
        await ctx.flush();
        ctx.sockets.at(-1).receive({ t: 'unavailable', reason });

        assert.deepEqual(ctx.events.at(-1), { kind: 'unavailable', value: reason, count: 0 });
        assert.equal(ctx.clock.pending().length, 0);
        assert.equal(ctx.client.phase, 'ended');
    }
    assert.deepEqual(chat.decideUnavailable('full', 0), { retry: false, kind: 'full' });
    assert.equal(chat.decideUnavailable('try_later', 3).retry, false);
    assert.equal(chat.retryDelay(5), LIMITS.retryMaxMs);
});

test('A connection that drops before or after joining is retried with a new ticket', async () => {
    const ctx = setup();
    const socket = await join(ctx);
    socket.drop();

    assert.equal(ctx.events.at(-1).kind, 'retrying');
    await ctx.clock.fireNext();
    await ctx.flush();
    assert.equal(ctx.sockets.length, 2);
    assert.equal(ctx.seatCalls(), 2);
});

// ---- Sending ----------------------------------------------------------------------------------------------------------------------

test('A message is trimmed, never empty, at most 500 characters and at most one a second', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    assert.equal(ctx.client.say('   '), 'empty');
    assert.equal(ctx.client.say('x'.repeat(501)), 'too_long');
    assert.equal(ctx.client.say('  hello  '), 'sent');
    assert.deepEqual(socket.sent.at(-1), { t: 'say', text: 'hello' });
    assert.equal(ctx.client.say('again'), 'slow_down');
    ctx.clock.advance(1000);
    assert.equal(ctx.client.say('x'.repeat(500)), 'sent');
    assert.equal(chat.checkSay('ok', -Infinity, 5).ok, true);
});

test('Nothing is sent before the room is joined', async () => {
    const ctx = setup();
    assert.equal(ctx.client.say('hello'), 'offline');
    assert.equal(ctx.client.react('laugh'), false);
});

test('Only the four reactions are sent', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    assert.equal(ctx.client.react('laugh'), true);
    ctx.clock.advance(300);
    assert.equal(ctx.client.react('party'), false);
    assert.equal(ctx.client.react('sad'), true);
    assert.deepEqual(socket.sent.slice(1), [{ t: 'react', r: 'laugh' }, { t: 'react', r: 'sad' }]);
    assert.deepEqual([...chat.REACTIONS], ['laugh', 'wow', 'heart', 'sad']);
});

test('Typing is sent at most every three seconds', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    assert.equal(ctx.client.typing(), true);
    ctx.clock.advance(2900);
    assert.equal(ctx.client.typing(), false);
    ctx.clock.advance(200);
    assert.equal(ctx.client.typing(), true);
    assert.equal(socket.sent.filter(frame => frame.t === 'typing').length, 2);
});

test('Mute and block hide that seat\'s earlier and later messages and unmute brings them back', async () => {
    const ctx = setup();
    const socket = await join(ctx);
    socket.receive({ t: 'said', id: 'm1', seat: 'maya', name: 'Maya', text: 'hi', at: 'now' });

    ctx.client.mute('maya');
    assert.equal(rowsOf(ctx).at(-1).getAttribute('hidden'), '');
    socket.receive({ t: 'said', id: 'm2', seat: 'maya', name: 'Maya', text: 'still here', at: 'now' });
    assert.equal(rowsOf(ctx).at(-1).getAttribute('data-id') === 'm2', false, 'a muted seat draws nothing new');

    ctx.client.unmute('maya');
    assert.equal(rowsOf(ctx).at(-1).getAttribute('hidden'), null);

    ctx.client.block('maya');
    ctx.client.unblock('maya');
    assert.deepEqual(socket.sent.slice(1).map(frame => frame.t), ['mute', 'unmute', 'block', 'unblock']);
    assert.deepEqual(socket.sent[1], { t: 'mute', who: 'maya' });
});

test('A report carries one of the four reasons and an optional note of at most 1000 characters', async () => {
    const ctx = setup();
    const socket = await join(ctx);

    assert.equal(ctx.client.report('m1', 'spam', ''), false);
    assert.equal(ctx.client.report('', 'illegal_content', ''), false);
    assert.equal(ctx.client.report('m1', 'threat_of_violence', ''), true);
    assert.equal(ctx.client.report('m1', 'child_safety', 'n'.repeat(1500)), true);

    const [first, second] = socket.sent.slice(1);
    assert.deepEqual(first, { t: 'report', messageId: 'm1', reason: 'threat_of_violence' });
    assert.equal(second.note.length, 1000);
    assert.deepEqual([...chat.REPORT_REASONS], ['threat_of_violence', 'danger_to_someone', 'illegal_content', 'child_safety']);
});

test('A report note of wide characters is cut until the frame fits in 4 KB', () => {
    const encoded = chat.buildReportFrame('m1', 'illegal_content', '\u{1F600}'.repeat(1000));
    assert.ok(chat.byteLength(encoded) <= LIMITS.frameBytes);
    assert.equal(JSON.parse(encoded).reason, 'illegal_content');
});

test('Leaving sends leave, closes the socket and empties the list', async () => {
    const ctx = setup();
    const socket = await join(ctx);
    socket.receive({ t: 'said', id: 'm1', seat: 'maya', name: 'Maya', text: 'hi', at: 'now' });

    ctx.client.leave();

    assert.deepEqual(socket.sent.at(-1), { t: 'leave' });
    assert.equal(socket.closed, true);
    assert.equal(rowsOf(ctx).length, 0);
});

test('The list keeps only the most recent two hundred rows', async () => {
    const ctx = setup();
    const socket = await join(ctx);
    for (let index = 0; index < LIMITS.maxRows + 20; index++) {
        socket.receive({ t: 'said', id: `m${index}`, seat: 'maya', name: 'Maya', text: `n${index}`, at: 'now' });
    }
    assert.equal(rowsOf(ctx).length, LIMITS.maxRows);
    assert.equal(rowsOf(ctx).at(-1).getAttribute('data-id'), `m${LIMITS.maxRows + 19}`);
});

test('The text boxes are made by the script inside an empty mount, once, with the limits set', () => {
    const mount = new FakeElement('div');
    const attributes = { type: 'text', maxlength: '500', 'aria-label': 'Write a message' };

    const first = chat.ensureBox(fakeDocument, mount, 'input', attributes);
    const second = chat.ensureBox(fakeDocument, mount, 'input', attributes);

    assert.equal(first, second, 'a second start reuses the box');
    assert.equal(mount.children.length, 1);
    assert.equal(first.getAttribute('maxlength'), '500');
    assert.equal(first.getAttribute('aria-label'), 'Write a message');
    assert.equal(chat.ensureBox(fakeDocument, null, 'input', attributes), null);
});

// ---- The chat pass routes ---------------------------------------------------------------------------------------------------

test('The pass is read from the Dashboard\'s own route without caching and is null when there is none', async () => {
    const calls = [];
    const fetcher = chat.createPassFetcher(async (url, options) => {
        calls.push({ url, options });
        return { status: 200, json: async () => ({ pass: 'abc', expiresAt: 'later' }) };
    });
    assert.equal(await fetcher(), 'abc');
    assert.equal(calls[0].url, '/api/chat/pass');
    assert.equal(calls[0].options.cache, 'no-store');
    assert.equal(calls[0].options.credentials, 'same-origin');

    const none = chat.createPassFetcher(async () => ({ status: 204, json: async () => null }));
    assert.equal(await none(), null);
});

test('The pass status says whether to offer the sign-in and falls back to offering nothing', async () => {
    assert.deepEqual(await chat.passStatus(async () => ({ status: 200, json: async () => ({ hasPass: false, canOffer: true }) })), { hasPass: false, canOffer: true });
    assert.deepEqual(await chat.passStatus(async () => ({ status: 401, json: async () => ({}) })), { hasPass: false, canOffer: false });
    assert.deepEqual(await chat.passStatus(async () => { throw new Error('offline'); }), { hasPass: false, canOffer: false });
});

// ---- Never stored, never logged, never HTML -------------------------------------------------------------------------------

test('The chat script uses no storage, no logging, no HTML insertion and opens no links', () => {
    const source = readFileSync(modulePath, 'utf8')
        .split('\n')
        .filter(line => !line.trim().startsWith('//'))
        .join('\n');
    for (const forbidden of ['localStorage', 'sessionStorage', 'indexedDB', 'caches.', 'document.cookie', 'console.', 'innerHTML', 'outerHTML', 'insertAdjacentHTML', 'window.open', 'location.', '.href', 'createElement(\'a\')']) {
        assert.equal(source.includes(forbidden), false, `${forbidden} must not appear in the chat script`);
    }
});
