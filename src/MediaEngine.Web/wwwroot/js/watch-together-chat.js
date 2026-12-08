// Watch Together chat: this browser's one live connection to the chat service (spec watch-together-v4, WT-WP9 and WT-WP12; contract 14.5).
//
// What this module never does, by design:
//  - Chat text never reaches the Library's server. Messages are drawn here with textContent (plain text, never HTML, links never clickable),
//    and .NET is told only what the screen needs (joined, someone came or left, a refusal, the room closing), never a word anyone wrote.
//  - Nothing is kept. There is no storage of any kind and nothing is logged; closing the page or leaving the room drops every message.
//  - A late joiner sees an empty room: there is no history to ask for.

export const LIMITS = Object.freeze({
    sayChars: 500,
    reportNoteChars: 1000,
    frameBytes: 4096,
    sayIntervalMs: 1000,
    reactIntervalMs: 200,
    typingIntervalMs: 3000,
    typingShownMs: 4000,
    maxRetries: 3,
    retryBaseMs: 1000,
    retryMaxMs: 8000,
    maxRows: 200,
});

export const REACTIONS = Object.freeze(['laugh', 'wow', 'heart', 'sad']);
export const REPORT_REASONS = Object.freeze(['threat_of_violence', 'danger_to_someone', 'illegal_content', 'child_safety']);

// ---- Pure rules (no browser needed) ---------------------------------------------------------------------------------------

/** One incoming text frame as an object with a string `t`, or null when it is not a frame this client understands. */
export function parseFrame(data) {
    if (typeof data !== 'string' || data.length === 0 || data.length > LIMITS.frameBytes * 4) return null;
    try {
        const frame = JSON.parse(data);
        return frame && typeof frame === 'object' && typeof frame.t === 'string' ? frame : null;
    } catch {
        // Not JSON: nothing in it can be used, and the connection carries on.
        return null;
    }
}

export function byteLength(text) {
    return new TextEncoder().encode(text).length;
}

/** The text of one outgoing frame; null when it would not fit in the 4 KB the room accepts. */
export function encodeFrame(frame) {
    const text = JSON.stringify(frame);
    return byteLength(text) <= LIMITS.frameBytes ? text : null;
}

/** A say frame's text: trimmed, never empty, never over 500 characters, never faster than one a second. */
export function checkSay(text, lastSentAt, now) {
    const trimmed = typeof text === 'string' ? text.trim() : '';
    if (trimmed.length === 0) return { ok: false, reason: 'empty' };
    if (trimmed.length > LIMITS.sayChars) return { ok: false, reason: 'too_long' };
    if (now - lastSentAt < LIMITS.sayIntervalMs) return { ok: false, reason: 'slow_down' };
    return { ok: true, text: trimmed };
}

/** A gate that lets one call through every `intervalMs`. */
export function createThrottle(intervalMs, now) {
    let last = -Infinity;
    return () => {
        const at = now();
        if (at - last < intervalMs) return false;
        last = at;
        return true;
    };
}

/** How long to wait before retry number `attempt` (0 is the first retry): 1 s, 2 s, 4 s, never more than 8 s. */
export function retryDelay(attempt) {
    return Math.min(LIMITS.retryMaxMs, LIMITS.retryBaseMs * 2 ** Math.max(0, attempt));
}

/**
 * What to do with an `unavailable` answer. `try_later` fetches a new ticket and retries (at most three times); the others are quiet notes
 * and are never retried: `server_off`, `full` and `not_allowed` do not change by asking again.
 */
export function decideUnavailable(reason, attempt) {
    if (reason === 'try_later') {
        return attempt < LIMITS.maxRetries
            ? { retry: true, delayMs: retryDelay(attempt), kind: 'try_later' }
            : { retry: false, kind: 'try_later' };
    }
    return { retry: false, kind: reason === 'server_off' || reason === 'full' || reason === 'not_allowed' ? reason : 'try_later' };
}

/** The report frame, with the optional note cut until the whole frame fits in 4 KB; null for a reason or message the room would refuse. */
export function buildReportFrame(messageId, reason, note) {
    if (typeof messageId !== 'string' || messageId.length === 0 || !REPORT_REASONS.includes(reason)) return null;
    let text = typeof note === 'string' ? note.trim().slice(0, LIMITS.reportNoteChars) : '';
    for (;;) {
        const frame = { t: 'report', messageId, reason };
        if (text.length > 0) frame.note = text;
        const encoded = encodeFrame(frame);
        if (encoded !== null) return encoded;
        if (text.length === 0) return null;
        text = text.slice(0, Math.floor(text.length * 0.8));
    }
}

/** Only a web-socket address is ever opened. */
export function isSocketAddress(address) {
    return typeof address === 'string' && /^wss?:\/\/[^\s]+$/i.test(address);
}

// ---- The room's list, drawn with textContent only --------------------------------------------------------------------------

export function createRoomView(doc, parts, labels, onMenu) {
    const { list, typing } = parts;
    const rows = [];
    let placeholder = null;
    let typingTimer = null;

    function nearBottom() {
        return list.scrollHeight - list.scrollTop - list.clientHeight < 48;
    }

    function element(tag, className, text) {
        const node = doc.createElement(tag);
        if (className) node.setAttribute('class', className);
        if (text !== undefined) node.textContent = text;
        return node;
    }

    function clearPlaceholder() {
        if (placeholder) {
            placeholder.remove();
            placeholder = null;
        }
    }

    function append(row, seat) {
        const stick = nearBottom();
        clearPlaceholder();
        list.appendChild(row);
        rows.push({ seat, row });
        while (rows.length > LIMITS.maxRows) rows.shift().row.remove();
        if (stick) list.scrollTop = list.scrollHeight;
    }

    function showEmpty() {
        if (placeholder || rows.length > 0) return;
        placeholder = element('li', 'wtc-note wtc-note--empty', labels.empty ?? '');
        list.appendChild(placeholder);
    }

    return {
        showEmpty,

        addSaid(message, own) {
            const row = element('li', own ? 'wtc-msg wtc-msg--own' : 'wtc-msg');
            row.setAttribute('data-id', String(message.id ?? ''));
            row.setAttribute('data-seat', String(message.seat ?? ''));
            row.appendChild(element('span', 'wtc-msg__name', String(message.name ?? '')));
            row.appendChild(element('span', 'wtc-msg__text', String(message.text ?? '')));
            if (!own && onMenu) {
                const more = element('button', 'wtc-msg__more', '...');
                more.setAttribute('type', 'button');
                more.setAttribute('aria-label', labels.options ?? '');
                more.addEventListener('click', () => onMenu({ id: String(message.id ?? ''), seat: String(message.seat ?? ''), name: String(message.name ?? '') }));
                row.appendChild(more);
            }
            append(row, String(message.seat ?? ''));
        },

        addNote(text, seat) {
            append(element('li', 'wtc-note', text), seat ?? '');
        },

        addReaction(name, code) {
            const word = labels.reactions?.[code];
            if (!word) return;
            append(element('li', 'wtc-note wtc-note--reaction', `${name} ${labels.reacted ?? ''} ${word}`.replace(/\s+/g, ' ').trim()), '');
        },

        /** Hides (or shows again) every message already drawn from one seat. */
        setSeatHidden(seat, hidden) {
            for (const entry of rows) {
                if (entry.seat !== seat) continue;
                if (hidden) entry.row.setAttribute('hidden', '');
                else entry.row.removeAttribute('hidden');
            }
        },

        showTyping(name, setTimer, clearTimer) {
            if (!typing) return;
            typing.textContent = `${name} ${labels.typing ?? ''}`.trim();
            if (typingTimer !== null) clearTimer(typingTimer);
            typingTimer = setTimer(() => {
                typing.textContent = '';
                typingTimer = null;
            }, LIMITS.typingShownMs);
        },

        clear(clearTimer) {
            if (typingTimer !== null && clearTimer) clearTimer(typingTimer);
            typingTimer = null;
            if (typing) typing.textContent = '';
            while (rows.length > 0) rows.pop().row.remove();
            clearPlaceholder();
        },
    };
}

// ---- The room connection ---------------------------------------------------------------------------------------------------

/**
 * One chat client. Everything outside the browser is handed in, so the frame handling, the throttles and the retry rule can be tested without
 * one: `fetchSeat()` answers { ok, code, ticket, address, seat, heading }, `fetchPass()` the chat pass or null, `openSocket(address)` a socket,
 * `view` draws the list, and `notify(kind, value, count)` tells the screen something it should show.
 */
export function createChatClient(deps) {
    const { fetchSeat, fetchPass, openSocket, view, notify } = deps;
    const now = deps.now ?? (() => Date.now());
    const setTimer = deps.setTimer ?? ((fn, ms) => setTimeout(fn, ms));
    const clearTimer = deps.clearTimer ?? (id => clearTimeout(id));

    const names = new Map();
    const muted = new Set();
    const blocked = new Set();
    const typingGate = createThrottle(LIMITS.typingIntervalMs, now);
    const reactGate = createThrottle(LIMITS.reactIntervalMs, now);

    let socket = null;
    let phase = 'idle'; // idle, connecting, joined, ended
    let attempt = 0;
    let ownSeat = null;
    let lastSay = -Infinity;
    let visible = true;
    let unreadTold = false;
    let retryTimer = null;
    let disposed = false;
    let generation = 0;

    function closeSocket() {
        generation++;
        const old = socket;
        socket = null;
        if (!old) return;
        old.onopen = old.onmessage = old.onclose = old.onerror = null;
        try {
            old.close();
        } catch {
            // The socket was already closed; there is nothing left to release.
        }
    }

    function end(kind, value) {
        phase = 'ended';
        closeSocket();
        notify(kind, value ?? null, 0);
    }

    function retryOrEnd(reason) {
        const decision = decideUnavailable(reason, attempt);
        closeSocket();
        if (!decision.retry) {
            phase = 'ended';
            notify('unavailable', decision.kind, 0);
            return;
        }
        phase = 'connecting';
        const delay = decision.delayMs;
        attempt++;
        notify('retrying', null, attempt);
        retryTimer = setTimer(() => {
            retryTimer = null;
            void connect();
        }, delay);
    }

    function hidden(seat) {
        return muted.has(seat) || blocked.has(seat);
    }

    function handle(frame) {
        switch (frame.t) {
            case 'joined': {
                phase = 'joined';
                attempt = 0;
                ownSeat = typeof frame.seat === 'string' ? frame.seat : ownSeat;
                names.clear();
                for (const person of Array.isArray(frame.here) ? frame.here : []) {
                    if (person && typeof person.seat === 'string') names.set(person.seat, String(person.name ?? ''));
                }
                view.showEmpty();
                notify('joined', typeof frame.space?.name === 'string' ? frame.space.name : null, names.size);
                break;
            }
            case 'said': {
                if (typeof frame.seat !== 'string' || hidden(frame.seat)) break;
                view.addSaid(frame, frame.seat === ownSeat);
                if (!visible && !unreadTold) {
                    unreadTold = true;
                    notify('unread', null, 0);
                }
                break;
            }
            case 'reacted': {
                if (typeof frame.seat !== 'string' || hidden(frame.seat)) break;
                view.addReaction(names.get(frame.seat) ?? '', frame.r);
                break;
            }
            case 'typing': {
                if (typeof frame.seat !== 'string' || frame.seat === ownSeat || hidden(frame.seat)) break;
                view.showTyping(names.get(frame.seat) ?? '', setTimer, clearTimer);
                break;
            }
            case 'here': {
                if (typeof frame.seat !== 'string') break;
                names.set(frame.seat, String(frame.name ?? ''));
                if (frame.seat !== ownSeat && !hidden(frame.seat)) view.addNote(`${frame.name ?? ''} ${deps.labels?.joined ?? ''}`.trim(), frame.seat);
                notify('presence', null, names.size);
                break;
            }
            case 'left': {
                if (typeof frame.seat !== 'string') break;
                const name = names.get(frame.seat) ?? '';
                names.delete(frame.seat);
                if (frame.seat !== ownSeat && !hidden(frame.seat) && name) view.addNote(`${name} ${deps.labels?.left ?? ''}`.trim(), frame.seat);
                notify('presence', null, names.size);
                break;
            }
            case 'removed':
                end('removed');
                break;
            case 'closed':
                end('closed');
                break;
            case 'unavailable':
                retryOrEnd(typeof frame.reason === 'string' ? frame.reason : 'try_later');
                break;
            case 'error':
                notify('error', typeof frame.code === 'string' ? frame.code : null, 0);
                break;
            case 'ok':
                notify('done', typeof frame.for === 'string' ? frame.for : null, 0);
                break;
            default:
                break;
        }
    }

    async function connect() {
        if (disposed) return;
        phase = 'connecting';
        notify('connecting', null, 0);

        let seat;
        try {
            seat = await fetchSeat();
        } catch {
            // The screen's own connection to the Library dropped: say chat is unavailable and let the person try again later.
            if (!disposed) retryOrEnd('try_later');
            return;
        }
        if (disposed) return;
        if (!seat || seat.ok !== true) {
            // The Library refused or could not make a seat ticket; it has already said why on the screen. A busy chat service is the one case worth asking again.
            if (seat?.code === 'chat_unavailable') retryOrEnd('try_later');
            else end('stopped', seat?.code ?? null);
            return;
        }
        if (!isSocketAddress(seat.address)) {
            end('unavailable', 'try_later');
            return;
        }

        let pass = null;
        try {
            pass = await fetchPass();
        } catch {
            // The pass could not be read this time; treated as "no pass" so the screen offers the sign-in note.
            pass = null;
        }
        if (disposed) return;
        if (!pass) {
            end('stopped', 'needs_tuvima_id');
            return;
        }

        ownSeat = typeof seat.seat === 'string' ? seat.seat : null;
        closeSocket();
        const mine = generation;
        let opened;
        try {
            opened = openSocket(seat.address);
        } catch {
            // The browser refused the address (a blocked or malformed connection): the same as a connection that cannot be made.
            retryOrEnd('try_later');
            return;
        }
        socket = opened;
        opened.onopen = () => {
            if (mine !== generation) return;
            const join = encodeFrame({ t: 'join', ticket: seat.ticket, pass });
            if (join !== null) opened.send(join);
        };
        opened.onmessage = event => {
            if (mine !== generation) return;
            const frame = parseFrame(event.data);
            if (frame) handle(frame);
        };
        opened.onerror = () => {
            // The close that follows decides what happens.
        };
        opened.onclose = () => {
            if (mine !== generation || disposed || phase === 'ended') return;
            retryOrEnd('try_later');
        };
    }

    function send(frame) {
        if (phase !== 'joined' || !socket) return false;
        const text = encodeFrame(frame);
        if (text === null) return false;
        socket.send(text);
        return true;
    }

    return {
        connect,

        /** 'sent', or why not: 'empty', 'too_long', 'slow_down', 'offline'. */
        say(text) {
            const checked = checkSay(text, lastSay, now());
            if (!checked.ok) return checked.reason;
            if (!send({ t: 'say', text: checked.text })) return 'offline';
            lastSay = now();
            return 'sent';
        },

        react(code) {
            if (!REACTIONS.includes(code) || !reactGate()) return false;
            return send({ t: 'react', r: code });
        },

        typing() {
            return typingGate() ? send({ t: 'typing' }) : false;
        },

        mute(seat) {
            muted.add(seat);
            view.setSeatHidden(seat, true);
            return send({ t: 'mute', who: seat });
        },

        unmute(seat) {
            muted.delete(seat);
            if (!blocked.has(seat)) view.setSeatHidden(seat, false);
            return send({ t: 'unmute', who: seat });
        },

        block(seat) {
            blocked.add(seat);
            view.setSeatHidden(seat, true);
            return send({ t: 'block', who: seat });
        },

        unblock(seat) {
            blocked.delete(seat);
            if (!muted.has(seat)) view.setSeatHidden(seat, false);
            return send({ t: 'unblock', who: seat });
        },

        report(messageId, reason, note) {
            const text = buildReportFrame(messageId, reason, note);
            if (text === null || phase !== 'joined' || !socket) return false;
            socket.send(text);
            return true;
        },

        setVisible(value) {
            visible = value;
            if (value) unreadTold = false;
        },

        leave() {
            if (phase === 'joined') send({ t: 'leave' });
            phase = 'ended';
            closeSocket();
            if (retryTimer !== null) clearTimer(retryTimer);
            retryTimer = null;
            view.clear(clearTimer);
        },

        dispose() {
            disposed = true;
            if (retryTimer !== null) clearTimer(retryTimer);
            retryTimer = null;
            closeSocket();
            view.clear(clearTimer);
        },

        get phase() {
            return phase;
        },
    };
}

// ---- The chat pass, fetched from this Dashboard's own two small routes ----------------------------------------------------

/** The pass, or null when there is none. It is a secret: it is sent to the room's first frame and nowhere else, never stored, never logged. */
export function createPassFetcher(fetchImpl) {
    return async () => {
        const response = await fetchImpl('/api/chat/pass', { credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' } });
        if (response.status !== 200) return null;
        const body = await response.json();
        return typeof body?.pass === 'string' && body.pass.length > 0 ? body.pass : null;
    };
}

/** Whether this browser holds a pass, and whether "Sign in with Tuvima ID to chat" could be offered. Carries no secret. */
export async function passStatus(fetchImpl = globalThis.fetch) {
    try {
        const response = await fetchImpl('/api/chat/pass/status', { credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' } });
        if (response.status !== 200) return { hasPass: false, canOffer: false };
        const body = await response.json();
        return { hasPass: body?.hasPass === true, canOffer: body?.canOffer === true };
    } catch {
        // The Dashboard could not be asked: no pass is assumed and nothing is offered.
        return { hasPass: false, canOffer: false };
    }
}

/**
 * The page holds an empty box (a "mount") where a text box goes, and the text boxes are made here, so what a person types is never wired to the
 * page's server-side code: it is read in the browser, when Send is pressed, and goes only to the room.
 */
export function ensureBox(doc, mount, tag, attributes) {
    if (!mount) return null;
    let box = mount.querySelector(tag);
    if (!box) {
        box = doc.createElement(tag);
        for (const [name, value] of Object.entries(attributes)) box.setAttribute(name, value);
        mount.appendChild(box);
    }
    return box;
}

// ---- The browser entry points .NET calls -----------------------------------------------------------------------------------

let active = null;

function swallow(promise) {
    // The page or the circuit went away while the room was still talking; nothing is waiting for the answer.
    Promise.resolve(promise).catch(() => {});
}

export function stop() {
    if (!active) return;
    const current = active;
    active = null;
    current.client.dispose();
    for (const [target, type, handler] of current.listeners) target.removeEventListener(type, handler);
}

/** Starts the room for the panel `root`, which holds [data-wtc-list], [data-wtc-typing], [data-wtc-input] and [data-wtc-send]. */
export function start(root, dotNetRef, options) {
    stop();
    const labels = options?.labels ?? {};
    const list = root.querySelector('[data-wtc-list]');
    const typing = root.querySelector('[data-wtc-typing]');
    const input = ensureBox(document, root.querySelector('[data-wtc-input-mount]'), 'input', {
        type: 'text',
        class: 'tl-input wtc__input',
        maxlength: String(LIMITS.sayChars),
        autocomplete: 'off',
        'aria-label': labels.composer ?? '',
        placeholder: labels.composer ?? '',
        'data-wtc-input': '',
    });
    const noteBox = ensureBox(document, root.querySelector('[data-wtc-note-mount]'), 'textarea', {
        class: 'tl-input wtc__note-box',
        maxlength: String(LIMITS.reportNoteChars),
        rows: '3',
        'aria-label': labels.note ?? '',
        placeholder: labels.note ?? '',
        'data-wtc-note': '',
    });
    const sendButton = root.querySelector('[data-wtc-send]');
    if (!list) return;

    const tell = (kind, value, count) => swallow(dotNetRef.invokeMethodAsync('OnChatEventAsync', kind, value ?? null, count ?? 0));
    const view = createRoomView(document, { list, typing }, labels, menu => swallow(dotNetRef.invokeMethodAsync('OnMessageMenuAsync', menu.id, menu.seat, menu.name)));
    const client = createChatClient({
        fetchSeat: () => dotNetRef.invokeMethodAsync('RequestSeatAsync'),
        fetchPass: createPassFetcher(globalThis.fetch.bind(globalThis)),
        openSocket: address => new WebSocket(address),
        view,
        notify: tell,
        labels,
    });

    const listeners = [];
    const listen = (target, type, handler) => {
        if (!target) return;
        target.addEventListener(type, handler);
        listeners.push([target, type, handler]);
    };

    const submit = () => {
        if (!input) return;
        const result = client.say(input.value);
        if (result === 'sent') input.value = '';
        else if (result === 'too_long') tell('error', 'too_long', 0);
    };
    listen(sendButton, 'click', submit);
    listen(input, 'keydown', event => {
        if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
            event.preventDefault();
            submit();
        }
    });
    let charsTold = false;
    listen(input, 'input', () => {
        if (!input.value) {
            charsTold = false;
            return;
        }
        const atLimit = input.value.length >= LIMITS.sayChars;
        if (atLimit && !charsTold) tell('chars', null, 0);
        charsTold = atLimit;
        client.typing();
    });

    active = { client, listeners, noteBox };
    void client.connect();
}

export function setVisible(value) {
    active?.client.setVisible(value === true);
}

export function react(code) {
    active?.client.react(code);
}

export function mute(seat) {
    active?.client.mute(seat);
}

export function unmute(seat) {
    active?.client.unmute(seat);
}

export function block(seat) {
    active?.client.block(seat);
}

export function unblock(seat) {
    active?.client.unblock(seat);
}

/** The note's text is read from the box here, so it never travels through the server. */
export function report(messageId, reason) {
    if (!active) return false;
    const sent = active.client.report(messageId, reason, active.noteBox?.value ?? '');
    if (sent && active.noteBox) active.noteBox.value = '';
    return sent;
}

export function leave() {
    if (!active) return;
    active.client.leave();
    stop();
}
