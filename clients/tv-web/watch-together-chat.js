/*
 * Tuvima TV web client - Watch Together chat (watch-together spec v5, packet WT5-WP10).
 *
 * Read-only chat for a TV: the latest messages of the room, four reactions on the remote, and "Chat on your phone" to write. The
 * Dashboard's chat (src/MediaEngine.Web/wwwroot/js/watch-together-chat.js) is the reference, so the TV and the browser behave the same.
 *
 *  - The Engine says whether chat can be offered (GET /sessions/{id}/chat), keeps the first-use card's wording and this profile's
 *    answer (GET and PUT /chat/card) and signs a seat ticket (POST /sessions/{id}/chat/seat). It never sees a word anyone writes.
 *  - The words go straight to Tuvima Social over one WebSocket, with the seat ticket and the chat pass in the first frame. A TV that
 *    was not paired with Tuvima ID gets the status "hidden": nothing about chat is drawn, not even a sentence (spec D36).
 *  - Nothing is stored. The pass, the messages and the names live in memory and are dropped when the room is left. Messages are drawn
 *    as plain text only (textContent), links are never opened, nothing is logged.
 *  - A TV holding no chat pass signs in for chat itself with the device flow (contract 14.4, spec D38): a large code approved at
 *    Tuvima ID. Playback is never touched: every failure is a quiet note.
 *
 * Classic script so a packaged app can load it from file://. DOM-free, so Node can test it.
 */
(function (global) {
  'use strict';

  var TV = (global.TV = global.TV || {});

  var LIMITS = {
    frameBytes: 4096,
    reactIntervalMs: 200,
    typingShownMs: 4000,
    maxRetries: 3,
    retryBaseMs: 1000,
    retryMaxMs: 8000,
    maxRows: 200,
    refreshMs: 10000,
    stripLines: 3,
    panelLines: 6,
    passLifetimeSeconds: 6 * 60 * 60
  };

  var REACTIONS = [
    { code: 'laugh', label: 'Laugh' },
    { code: 'wow', label: 'Wow' },
    { code: 'heart', label: 'Heart' },
    { code: 'sad', label: 'Sad' }
  ];

  var REASONS = { notInPlan: 'not_in_plan', unavailable: 'unavailable', hidden: 'hidden', off: 'off' };
  var ERRORS = { notInPlan: 'chat_not_in_plan', unavailable: 'chat_unavailable', roomLimit: 'chat_room_limit', hidden: 'chat_hidden', chatOff: 'chat_off' };

  // Every sentence, in the Dashboard's words (WatchTogetherChatWording.cs). The first-use card's text is read from the Engine (D34).
  var WORDS = {
    offerLine: 'Chat in Watch Together rooms through Tuvima',
    chat: 'Chat',
    close: 'Close',
    lapseTitle: 'Chat is paused',
    lapseBody: 'The plan that covers chat has ended. Watching together carries on as before.',
    unavailable: 'Chat is unavailable',
    passEnded: 'Sign in again to keep chatting',
    connecting: 'Joining the chat',
    tryAgain: 'Try again',
    dismissNote: 'Close note',
    chatSwitch: 'Chat for this session',
    chatOff: 'Chat is off for this session.',
    empty: 'No messages yet. Messages are not kept for people who join later.',
    removed: 'You were removed from chat.',
    closed: 'The chat room has closed.',
    reactions: 'Reactions',
    joinedSuffix: 'joined',
    leftSuffix: 'left',
    reactedPrefix: 'reacted:',
    chatOnPhone: 'Chat on your phone',
    // The device sign-in (D38). Not in the Dashboard (it signs in through the server), so new wording to review.
    signInCode: 'Approve this code at Tuvima ID to chat',
    signInAddress: 'Open {0} on your phone or computer',
    roomsNote: 'This server can have {0} chat rooms open at once, and they are all in use.',
    seatsNote: 'A chat room has {0} seats, and all of them are taken.',
    serverOff: 'Chat is not switched on for this server right now.',
    notAllowed: 'Chat is not open to you in this room.',
    reportLimit: 'Too many reports for now. Try again later.'
  };

  function text(value) { return value === undefined || value === null ? '' : String(value); }
  function fill(template, a) { return text(template).replace('{0}', text(a)); }
  function list(value) { return Object.prototype.toString.call(value) === '[object Array]' ? value : []; }

  /* ---- pure rules ---- */

  /** One incoming text frame as an object with a string `t`, or null when it is not a frame this client understands. */
  function parseFrame(data) {
    if (typeof data !== 'string' || data.length === 0 || data.length > LIMITS.frameBytes * 4) { return null; }
    try {
      var frame = JSON.parse(data);
      return frame && typeof frame === 'object' && typeof frame.t === 'string' ? frame : null;
    } catch (e) {
      return null; // Not JSON: nothing in it can be used, and the connection carries on.
    }
  }

  function byteLength(value) {
    if (typeof global.TextEncoder === 'function') { return new global.TextEncoder().encode(value).length; }
    return unescape(encodeURIComponent(value)).length;
  }

  /** The text of one outgoing frame; null when it would not fit in the 4 KB the room accepts. */
  function encodeFrame(frame) {
    var out = JSON.stringify(frame);
    return byteLength(out) <= LIMITS.frameBytes ? out : null;
  }

  function retryDelay(attempt) {
    return Math.min(LIMITS.retryMaxMs, LIMITS.retryBaseMs * Math.pow(2, Math.max(0, attempt)));
  }

  /** `try_later` fetches a new ticket and retries (at most three times); the others are quiet notes that asking again does not change. */
  function decideUnavailable(reason, attempt) {
    if (reason === 'try_later') {
      return attempt < LIMITS.maxRetries ? { retry: true, delayMs: retryDelay(attempt), kind: 'try_later' } : { retry: false, kind: 'try_later' };
    }
    return { retry: false, kind: reason === 'server_off' || reason === 'full' || reason === 'not_allowed' ? reason : 'try_later' };
  }

  /** Only a web-socket address is ever opened. */
  function isSocketAddress(address) {
    return typeof address === 'string' && /^wss?:\/\/[^\s]+$/i.test(address);
  }

  function reactionLabel(code) {
    var found = REACTIONS.filter(function (r) { return r.code === code; })[0];
    return found ? found.label : '';
  }

  function noteForUnavailable(kind, caps) {
    if (kind === 'server_off') { return WORDS.serverOff; }
    if (kind === 'full') { return fill(WORDS.seatsNote, (caps && caps.people) || 25); }
    if (kind === 'not_allowed') { return WORDS.notAllowed; }
    return WORDS.unavailable;
  }

  /** The note for a refused action; '' when nothing is said (chat is never explained to someone it is not for). */
  function noteForRefusal(code, caps) {
    if (code === ERRORS.roomLimit) { return fill(WORDS.roomsNote, (caps && caps.rooms) || 3); }
    if (code === ERRORS.hidden || code === ERRORS.notInPlan) { return ''; }
    if (code === ERRORS.chatOff) { return WORDS.chatOff; }
    return WORDS.unavailable;
  }

  /**
   * What a screen draws of chat, once the Engine has answered: 'nothing' (not signed in with Tuvima ID, no plan, no answer, or chat
   * cannot be reached), 'paused' (the plan lapsed after the person agreed: the quiet card) or 'chat' (the Chat tool and panel).
   */
  function surfaceOf(status, agreed) {
    if (!status || status.reason === REASONS.hidden) { return 'nothing'; }
    if (status.available) { return 'chat'; }
    if (status.reason === REASONS.notInPlan && agreed) { return 'paused'; }
    return 'nothing';
  }

  /* ---- the chat of one room ---- */

  /**
   * deps:
   *   api   { chatStatus(id), setChat(id, on), chatSeat(id), chatCard(), setChatCard(agreed) }  (TV.api.watch shaped; Promises)
   *   pass  { held() -> string|null, hadPass() -> bool, begin() -> Promise<{code}|{unavailable:true}>, wait(code) -> Promise<outcome>, forget() }
   *   openSocket(address) -> a WebSocket-like object
   *   now(), setTimer(fn, ms), clearTimer(id)
   *   onChange(state)  something the screen shows changed
   * state(): { sessionId, status, card, agreed, surface, phase, panelOpen, started, note, canRetry, passEnded, peopleHere, heading,
   *            signIn, rows }
   */
  function createChat(deps) {
    var now = deps.now || function () { return Date.now(); };
    var setTimer = deps.setTimer || function (fn, ms) { return global.setTimeout(fn, ms); };
    var clearTimer = deps.clearTimer || function (id) { global.clearTimeout(id); };

    var sessionId = '';
    var follows = 0;
    var generation = 0;
    var attempt = 0;
    var s = fresh();
    var names = {};
    var ownSeat = null;
    var socket = null;
    var lastReact = -Infinity;
    var waitingForPanel = false;
    var timers = { retry: null, poll: null };
    var listeners = [];

    function fresh() {
      return { status: null, card: null, phase: 'idle', panelOpen: false, started: false, note: '', canRetry: false, passEnded: false, peopleHere: 0, roomHeading: '', signIn: null, rows: [] };
    }

    function agreed() { return !!(s.card && s.card.agreed); }
    function isOn() { return !!(s.status && s.status.available && s.status.on); }
    function caps() { return (s.status && s.status.caps) || { people: 25, chars: 500, rooms: 3 }; }

    function snapshot() {
      return {
        sessionId: sessionId,
        status: s.status,
        card: s.card,
        agreed: agreed(),
        isOn: isOn(),
        surface: surfaceOf(s.status, agreed()),
        phase: s.phase,
        panelOpen: s.panelOpen,
        started: s.started,
        note: s.note,
        canRetry: s.canRetry,
        passEnded: s.passEnded,
        peopleHere: s.peopleHere,
        heading: s.roomHeading || (s.status && s.status.heading) || WORDS.chat,
        signIn: s.signIn,
        rows: s.rows.slice()
      };
    }

    function changed() {
      var view = snapshot();
      if (deps.onChange) { deps.onChange(view); }
      listeners.slice().forEach(function (listener) { listener(view); });
    }

    function call(fn) {
      return Promise.resolve().then(fn).then(
        function (value) { return { ok: true, value: value }; },
        function (error) {
          var api = !!error && error.name === 'ApiError';
          // A busy chat service answers 503 (the Engine's chat_unavailable): a quiet refusal, not a broken Engine.
          var code = api ? (error.status === 503 ? ERRORS.unavailable : error.code) : '';
          return { ok: false, code: code, down: !api };
        });
    }

    function addRow(row) {
      s.rows.push(row);
      while (s.rows.length > LIMITS.maxRows) { s.rows.shift(); }
    }

    function closeSocket(goodbye) {
      generation++;
      var old = socket;
      socket = null;
      if (!old) { return; }
      old.onopen = old.onmessage = old.onclose = old.onerror = null;
      try {
        if (goodbye) { old.send(encodeFrame({ t: 'leave' })); }
        old.close();
      } catch (e) {
        // The socket was already closed; there is nothing left to release.
      }
    }

    function teardownConnection() {
      closeSocket(s.phase === 'joined');
      if (timers.retry !== null) { clearTimer(timers.retry); timers.retry = null; }
      s.rows = [];
      names = {};
      ownSeat = null;
      attempt = 0;
      waitingForPanel = false;
    }

    function stop(note, canRetry) {
      s.phase = 'stopped';
      s.note = note || '';
      s.canRetry = !!canRetry;
      changed();
    }

    function stopRoom() {
      teardownConnection();
      s.phase = 'idle';
      s.started = false;
      s.peopleHere = 0;
      s.signIn = null;
      changed();
    }

    function end(note) {
      teardownConnection();
      stop(note, false);
    }

    function retryOrEnd(reason) {
      var decision = decideUnavailable(reason, attempt);
      closeSocket(false);
      if (!decision.retry) {
        stop(noteForUnavailable(decision.kind, caps()), decision.kind === 'try_later');
        return;
      }
      attempt++;
      s.phase = 'connecting';
      changed();
      timers.retry = setTimer(function () { timers.retry = null; connect(); }, decision.delayMs);
    }

    function handle(frame) {
      switch (frame.t) {
        case 'joined': {
          s.phase = 'joined';
          attempt = 0;
          if (typeof frame.seat === 'string') { ownSeat = frame.seat; }
          names = {};
          list(frame.here).forEach(function (p) { if (p && typeof p.seat === 'string') { names[p.seat] = text(p.name); } });
          if (frame.space && typeof frame.space.name === 'string' && frame.space.name) { s.roomHeading = frame.space.name; }
          s.peopleHere = Object.keys(names).length;
          s.note = '';
          s.canRetry = false;
          s.signIn = null;
          break;
        }
        case 'said':
          if (typeof frame.seat !== 'string') { return; }
          addRow({ kind: 'said', seat: frame.seat, name: text(frame.name), text: text(frame.text), own: frame.seat === ownSeat });
          break;
        case 'reacted': {
          var label = reactionLabel(frame.r);
          if (typeof frame.seat !== 'string' || !label) { return; }
          addRow({ kind: 'reaction', seat: '', name: names[frame.seat] || '', text: ((names[frame.seat] || '') + ' ' + WORDS.reactedPrefix + ' ' + label).replace(/\s+/g, ' ').trim(), own: false });
          break;
        }
        case 'here':
          if (typeof frame.seat !== 'string') { return; }
          names[frame.seat] = text(frame.name);
          if (frame.seat !== ownSeat) { addRow({ kind: 'note', seat: frame.seat, name: '', text: (text(frame.name) + ' ' + WORDS.joinedSuffix).trim(), own: false }); }
          s.peopleHere = Object.keys(names).length;
          break;
        case 'left': {
          if (typeof frame.seat !== 'string') { return; }
          var name = names[frame.seat] || '';
          delete names[frame.seat];
          if (frame.seat !== ownSeat && name) { addRow({ kind: 'note', seat: frame.seat, name: '', text: name + ' ' + WORDS.leftSuffix, own: false }); }
          s.peopleHere = Object.keys(names).length;
          break;
        }
        case 'removed': end(WORDS.removed); return;
        case 'closed': end(WORDS.closed); return;
        case 'unavailable': retryOrEnd(typeof frame.reason === 'string' ? frame.reason : 'try_later'); return;
        case 'error':
          if (frame.code === 'report_limit') { s.note = WORDS.reportLimit; } else { return; }
          break;
        default:
          return;
      }
      changed();
    }

    async function signInForPass(mine, count) {
      var begin = await deps.pass.begin();
      if (mine !== generation || count !== follows) { return null; }
      if (!begin || begin.unavailable || !begin.code) { stop(WORDS.unavailable, true); return null; }
      s.signIn = begin.code;
      changed();
      var outcome = await deps.pass.wait(begin.code);
      if (mine !== generation || count !== follows) { return null; }
      s.signIn = null;
      if (outcome === 'approved') { return deps.pass.held(); }
      if (outcome === 'cancelled') { changed(); return null; }
      stop(WORDS.unavailable, true);
      return null;
    }

    async function connect() {
      if (!sessionId) { return; }
      var id = sessionId;
      var count = follows;
      generation++;
      var mine = generation;
      closeSocket(false);
      generation = mine; // closeSocket moved it on; this connection is the one that counts
      s.phase = 'connecting';
      s.signIn = null;
      changed();

      // 1. The chat pass, first: a sign-in can take longer than the two minutes a seat ticket lasts.
      var pass = deps.pass.held();
      if (!pass) {
        if (!s.panelOpen) {
          // Nobody is looking: the code is only started where it can be read. It starts when the panel is opened.
          waitingForPanel = true;
          s.phase = 'stopped';
          changed();
          return;
        }
        pass = await signInForPass(mine, count);
        if (mine !== generation || count !== follows || !pass) { return; }
        s.passEnded = false;
      }

      // 2. The seat ticket, from the Engine.
      var answer = await call(function () { return deps.api.chatSeat(id); });
      if (mine !== generation || count !== follows) { return; }
      if (!answer.ok) {
        if (answer.down || answer.code === ERRORS.unavailable) { retryOrEnd('try_later'); return; }
        stop(noteForRefusal(answer.code, caps()), false);
        // The plan changed, someone turned chat off, or the person is not signed in with Tuvima ID: read it again so the controls follow.
        refresh();
        return;
      }
      var seat = answer.value || {};
      if (!isSocketAddress(seat.address)) { stop(WORDS.unavailable, true); return; }

      // 3. The room.
      ownSeat = typeof seat.seat === 'string' && seat.seat ? seat.seat : null;
      var opened;
      try {
        opened = deps.openSocket(seat.address);
      } catch (e) {
        retryOrEnd('try_later'); // The browser refused the address: the same as a connection that cannot be made.
        return;
      }
      socket = opened;
      opened.onopen = function () {
        if (mine !== generation) { return; }
        var join = encodeFrame({ t: 'join', ticket: seat.ticket, pass: pass });
        if (join !== null) { opened.send(join); }
      };
      opened.onmessage = function (event) {
        if (mine !== generation) { return; }
        var frame = parseFrame(event.data);
        if (frame) { handle(frame); }
      };
      opened.onerror = function () { /* The close that follows decides what happens. */ };
      opened.onclose = function () {
        if (mine !== generation || s.phase === 'stopped') { return; }
        retryOrEnd('try_later');
      };
    }

    function startRoom() {
      attempt = 0;
      s.started = true;
      s.phase = 'connecting';
      s.note = '';
      s.canRetry = false;
      changed();
      connect();
    }

    /** The latest address of Tuvima ID the status gave is kept for the device sign-in; a status without one leaves the last in place. */
    function learnTuvimaId(status) {
      if (status && status.tuvimaIdAddress && status.tuvimaIdClientId && deps.pass.learn) { deps.pass.learn(status.tuvimaIdAddress, status.tuvimaIdClientId); }
    }

    async function refresh() {
      if (!sessionId) { return; }
      var count = follows;
      var id = sessionId;
      var answer = await call(function () { return deps.api.chatStatus(id); });
      // An answer that did not come (the Engine could not be reached, or refused) leaves chat as it was: playback is what matters.
      if (!answer.ok || count !== follows) { return; }
      var status = answer.value || {};
      s.status = status;
      learnTuvimaId(status);
      if (status.reason === REASONS.hidden) {
        // Not signed in with Tuvima ID: nothing about chat is drawn, and the Engine is not asked again.
        teardownConnection();
        s.card = null;
        s.phase = 'idle';
        s.started = false;
        s.panelOpen = false;
        if (timers.poll !== null) { clearTimer(timers.poll); timers.poll = null; }
        changed();
        return;
      }
      if ((status.available || status.reason === REASONS.notInPlan) && !s.card) {
        // Only a person chat is offered to (or whose plan lapsed) has a card to read; nobody else is asked anything.
        var card = await call(function () { return deps.api.chatCard(); });
        if (count !== follows) { return; }
        if (card.ok) { s.card = card.value; }
      }
      s.passEnded = !!(status.available && deps.pass.hadPass() && !deps.pass.held());
      if (s.started && !status.on) {
        stopRoom();
      } else if (status.available && status.on && s.panelOpen && agreed() && !s.started) {
        startRoom();
      }
      changed();
    }

    function startRefreshing() {
      if (deps.autoRefresh === false) { return; }
      if (timers.poll !== null) { clearTimer(timers.poll); }
      var tick = function () {
        timers.poll = setTimer(function () { refresh().then(function () { if (sessionId) { tick(); } }); }, LIMITS.refreshMs);
      };
      tick();
    }

    function teardown() {
      teardownConnection();
      if (timers.poll !== null) { clearTimer(timers.poll); timers.poll = null; }
    }

    return {
      state: snapshot,
      refresh: refresh,

      /** The player (or anything drawing chat) asks to hear about changes; returns the function that stops listening. */
      subscribe: function (listener) {
        listeners.push(listener);
        return function () { listeners = listeners.filter(function (l) { return l !== listener; }); };
      },

      /** Chat belongs to one Watch Together room. A different room (or none) drops everything of the old one. */
      follow: function (id) {
        var next = text(id).toLowerCase();
        if (next === sessionId) { return; }
        teardown();
        sessionId = next;
        follows++;
        s = fresh();
        if (!sessionId) { changed(); return; }
        refresh();
        startRefreshing();
      },

      /** The person signed out or switched profile: the room, the messages and the pass are let go of. */
      reset: function () {
        this.follow('');
        deps.pass.forget();
      },

      openPanel: function () {
        if (surfaceOf(s.status, agreed()) !== 'chat') { return; }
        s.panelOpen = true;
        if (agreed() && isOn()) {
          if (!s.started) { startRoom(); return; }
          if (waitingForPanel) { waitingForPanel = false; attempt = 0; s.note = ''; connect(); return; }
        }
        changed();
      },

      closePanel: function () { s.panelOpen = false; changed(); },

      /** "Chat" on the first-use card: the answer is kept on the Engine for this profile, so no other device asks again. */
      acceptCard: async function () {
        var count = follows;
        var answer = await call(function () { return deps.api.setChatCard(true); });
        if (count !== follows) { return; }
        if (!answer.ok) { s.note = WORDS.unavailable; changed(); return; }
        s.card = answer.value ? Object.assign({}, answer.value, { agreed: true }) : Object.assign({}, s.card, { agreed: true });
        s.note = '';
        if (s.panelOpen && isOn() && !s.started) { startRoom(); return; }
        changed();
      },

      /** Any member turns chat on or off for the session. Off closes the room on the chat service; playback is untouched. */
      setChat: async function (on) {
        if (!sessionId) { return; }
        var count = follows;
        var id = sessionId;
        var answer = await call(function () { return deps.api.setChat(id, !!on); });
        if (count !== follows) { return; }
        if (answer.ok) {
          s.status = answer.value;
          learnTuvimaId(answer.value);
          s.note = '';
          if (!(answer.value && answer.value.on)) { stopRoom(); return; }
          if (s.panelOpen && agreed() && !s.started) { startRoom(); return; }
        } else {
          s.note = answer.down ? WORDS.unavailable : (noteForRefusal(answer.code, caps()) || WORDS.unavailable);
          if (answer.code === ERRORS.notInPlan) { await refresh(); }
        }
        changed();
      },

      /** One of the four reactions, at most five a second. A television reacts; it never writes. */
      react: function (code) {
        if (!reactionLabel(code) || s.phase !== 'joined' || !socket) { return false; }
        var at = now();
        if (at - lastReact < LIMITS.reactIntervalMs) { return false; }
        lastReact = at;
        var frame = encodeFrame({ t: 'react', r: code });
        if (frame === null) { return false; }
        socket.send(frame);
        return true;
      },

      /** "Try again" after a note about a busy or unreachable chat service. */
      retry: function () {
        if (!s.started) { return; }
        attempt = 0;
        waitingForPanel = false;
        s.note = '';
        s.canRetry = false;
        connect();
      },

      clearNote: function () { if (s.note) { s.note = ''; s.canRetry = false; changed(); } },
      surface: function () { return surfaceOf(s.status, agreed()); }
    };
  }

  /* ---- the chat pass: held in memory only ---- */

  /**
   * The pass (contract 14.4; spec D37 and D38): 6 hours, no renewal, held in memory only and never stored. A TV holding none signs in for
   * chat itself with the device flow (RFC 8628): it asks Tuvima ID for a short code, the person approves it at Tuvima ID, and the token
   * that comes back is the pass (scope `rooms` only, so there is no ID token and the TV is signed in to no server).
   *
   * deps: { config: { idBase, clientId } | null, fetch(url, init) -> Promise<{ok,status,json()}>, now(), sleep(ms) -> Promise }
   * Where Tuvima ID is, and which client this app signs in as, come from the Engine's chat status (learn(address, clientId)): with no config the
   * sign-in is unavailable.
   */
  function createPass(deps) {
    var now = deps.now || function () { return Date.now(); };
    var sleep = deps.sleep || function (ms) { return new Promise(function (resolve) { global.setTimeout(resolve, ms); }); };
    var pass = null;
    var expiresAt = 0;
    var had = false;
    var endpoints = null;
    var cancelled = false;
    var config = deps.config || null;

    function form(fields) {
      return Object.keys(fields).sort().map(function (k) { return encodeURIComponent(k) + '=' + encodeURIComponent(fields[k]); }).join('&');
    }

    function sameHost(a, b) {
      var x = /^https?:\/\/([^\/?#]+)/i.exec(text(a));
      var y = /^https?:\/\/([^\/?#]+)/i.exec(text(b));
      return !!x && !!y && x[1].toLowerCase() === y[1].toLowerCase();
    }

    async function discover() {
      if (endpoints) { return endpoints; }
      if (!config || !config.idBase || !config.clientId) { return null; }
      try {
        var base = config.idBase.replace(/\/?$/, '/');
        var response = await deps.fetch(base + '.well-known/openid-configuration', { method: 'GET' });
        if (!response.ok) { return null; }
        var doc = await response.json();
        // The addresses must be on Tuvima ID's own site (contract 2: read from discovery, never hard-coded).
        if (!sameHost(doc.device_authorization_endpoint, base) || !sameHost(doc.token_endpoint, base)) { return null; }
        endpoints = { device: doc.device_authorization_endpoint, token: doc.token_endpoint };
        return endpoints;
      } catch (e) {
        return null; // Tuvima ID could not be asked: chat is unavailable, nothing else.
      }
    }

    function accept(value, seconds) {
      pass = value;
      had = true;
      expiresAt = now() + Math.max(1, seconds || LIMITS.passLifetimeSeconds) * 1000;
    }

    return {
      held: function () {
        if (pass && now() >= expiresAt) { pass = null; }
        return pass;
      },
      hadPass: function () { return had; },
      accept: accept,
      /** The latest address of Tuvima ID and client id the Engine's chat status gave. Only an https address is taken; a new one drops the discovered endpoints. */
      learn: function (address, clientId) {
        var base = text(address);
        var client = text(clientId);
        if (!/^https:\/\/[^\/?#\s]+/i.test(base) || !client) { return; }
        if (!config || config.idBase !== base || config.clientId !== client) { endpoints = null; }
        config = { idBase: base, clientId: client };
      },
      forget: function () { pass = null; had = false; expiresAt = 0; cancelled = true; },

      begin: async function () {
        cancelled = false;
        var found = await discover();
        if (!found) { return { unavailable: true }; }
        try {
          var response = await deps.fetch(found.device, {
            method: 'POST',
            headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
            body: form({ client_id: config.clientId, scope: 'rooms' })
          });
          if (!response.ok) { return { unavailable: true }; }
          var json = await response.json();
          if (!json || !json.device_code || !json.user_code || !json.verification_uri) { return { unavailable: true }; }
          return {
            code: {
              deviceCode: json.device_code,
              userCode: json.user_code,
              verificationUri: json.verification_uri,
              expiresIn: Number(json.expires_in) || 600,
              interval: Math.max(1, Number(json.interval) || 5)
            }
          };
        } catch (e) {
          return { unavailable: true };
        }
      },

      wait: async function (code) {
        var found = await discover();
        if (!found) { return 'unavailable'; }
        var deadline = now() + code.expiresIn * 1000;
        var interval = code.interval;
        while (now() < deadline) {
          await sleep(interval * 1000);
          if (cancelled) { return 'cancelled'; }
          var response;
          try {
            response = await deps.fetch(found.token, {
              method: 'POST',
              headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
              body: form({ grant_type: 'urn:ietf:params:oauth:grant-type:device_code', device_code: code.deviceCode, client_id: config.clientId })
            });
          } catch (e) {
            return 'unavailable';
          }
          var json = null;
          try { json = await response.json(); } catch (e) { json = null; /* No body to read: the status decides. */ }
          if (response.ok) {
            if (!json || !json.access_token) { return 'unavailable'; }
            accept(json.access_token, Number(json.expires_in));
            return 'approved';
          }
          var error = json && json.error;
          if (error === 'authorization_pending') { continue; }
          if (error === 'slow_down') { interval += 5; continue; }
          if (error === 'access_denied') { return 'denied'; }
          if (error === 'expired_token') { return 'expired'; }
          return 'unavailable';
        }
        return 'expired';
      }
    };
  }

  /* ---- what a screen draws ---- */

  function lineOf(row) { return row.kind === 'said' ? row.name + ': ' + row.text : row.text; }

  /**
   * The chat panel as data: items { type: 'heading'|'note'|'code'|'switch'|'row', key, text, on }. The player draws them with its own
   * rows; only 'switch' and 'row' items take focus. Nothing for a TV that cannot chat: the panel is only ever opened where it can.
   */
  function panelModel(state) {
    var items = [];
    var title = state.heading;
    if (state.surface === 'nothing') { return { title: WORDS.chat, items: items, focusKey: '' }; }
    if (state.surface === 'paused') {
      items.push({ type: 'heading', text: WORDS.lapseTitle });
      items.push({ type: 'note', text: WORDS.lapseBody });
      return { title: title, items: items, focusKey: '' };
    }
    var focus = '';
    if (!state.agreed) {
      if (state.card) {
        items.push({ type: 'heading', text: state.card.title });
        list(state.card.points).forEach(function (point) { items.push({ type: 'note', text: point }); });
        items.push({ type: 'note', text: WORDS.offerLine });
        items.push({ type: 'row', key: 'chat-accept', text: state.card.accept });
        items.push({ type: 'row', key: 'chat-decline', text: state.card.decline });
        focus = 'chat-accept';
      } else {
        items.push({ type: 'note', text: WORDS.connecting });
      }
      return { title: title, items: items, focusKey: focus };
    }
    items.push({ type: 'switch', key: 'chat-switch', text: WORDS.chatSwitch, on: state.isOn });
    focus = 'chat-switch';
    if (!state.isOn) {
      items.push({ type: 'note', text: WORDS.chatOff });
    } else if (state.signIn) {
      // The device sign-in (D38): large enough to read from the sofa.
      items.push({ type: 'heading', text: WORDS.signInCode });
      items.push({ type: 'code', text: state.signIn.userCode });
      items.push({ type: 'note', text: fill(WORDS.signInAddress, state.signIn.verificationUri) });
    } else if (state.phase === 'connecting') {
      items.push({ type: 'note', text: WORDS.connecting });
    } else if (state.phase === 'joined') {
      if (!state.rows.length) { items.push({ type: 'note', text: WORDS.empty }); }
      state.rows.slice(-LIMITS.panelLines).forEach(function (row) { items.push({ type: 'note', text: lineOf(row) }); });
    }
    if (state.passEnded) { items.push({ type: 'note', text: WORDS.passEnded }); }
    if (state.note) { items.push({ type: 'note', text: state.note }); }
    if (state.canRetry) { items.push({ type: 'row', key: 'chat-retry', text: WORDS.tryAgain }); }
    if (state.note) { items.push({ type: 'row', key: 'chat-dismiss', text: WORDS.dismissNote }); }
    if (state.isOn && state.phase === 'joined') {
      // Reactions on the remote, then where to write.
      REACTIONS.forEach(function (r) { items.push({ type: 'row', key: 'react:' + r.code, text: r.label }); });
      items.push({ type: 'note', text: WORDS.chatOnPhone });
      focus = 'react:' + REACTIONS[0].code;
    }
    return { title: title, items: items, focusKey: focus };
  }

  /** The latest few lines over the picture, read only; none until chat is joined. */
  function stripLines(state) {
    if (state.surface !== 'chat' || !state.agreed || state.phase !== 'joined') { return []; }
    return state.rows.slice(-LIMITS.stripLines).map(lineOf);
  }

  TV.watchTogetherChat = {
    LIMITS: LIMITS,
    WORDS: WORDS,
    REACTIONS: REACTIONS,
    parseFrame: parseFrame,
    encodeFrame: encodeFrame,
    decideUnavailable: decideUnavailable,
    retryDelay: retryDelay,
    isSocketAddress: isSocketAddress,
    surfaceOf: surfaceOf,
    noteForRefusal: noteForRefusal,
    noteForUnavailable: noteForUnavailable,
    createChat: createChat,
    createPass: createPass,
    panelModel: panelModel,
    stripLines: stripLines
  };
})(window);
