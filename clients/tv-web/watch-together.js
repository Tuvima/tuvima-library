/*
 * Tuvima TV web client - Watch Together (watch-together spec v1, v5 packet WT5-WP7).
 *
 * Two small, DOM-free pieces that Node can test, plus the words they show. No live channel: a TV reads the Engine's own
 * action routes under /api/v1/watch-together on a short timer (spec: "Apps that cannot hold the live channel poll").
 *
 *  - createInviteWatcher: reads the waiting invitations about every 2 seconds and says when a new one should be shown.
 *  - createFollower: keeps this player in step with the room. It reads the room about every 2 seconds, reports the player's
 *    place about every 2 seconds, does what the Engine's answer says (the Engine is the clock), tells the room when the
 *    person paused, played, jumped or changed the speed (anyone may unless the room is host-only), moves to the room's
 *    title when the room changes it, and leaves the room when asked.
 *
 * The advice mapping and the "was that the person or the room" rule are the Dashboard's (WatchTogetherAdvicePlan and
 * WatchTogetherLocalActionDetector), so a TV and a browser in one room agree. Video is never relayed: the player streams
 * from the Engine as it always does. Chat is a later wave and is not here. Classic script so a packaged app can load it
 * from file://.
 */
(function (global) {
  'use strict';

  var TV = (global.TV = global.TV || {});

  var POLL_MS = 2000;             // invitations and the room are read about every 2 seconds
  var REPORT_MS = 2000;           // the player's place goes to the Engine about every 2 seconds
  var TICK_MS = 500;              // how often the player lets the follower look at itself
  var ACTION_SHOWN_MS = 3000;     // "Alex paused" stays this long
  var JUMP_SECONDS = 2.5;         // a place this far from where playing would have taken it is a jump the person made
  var QUIET_MS = 2000;            // after the follower moves the player, its settling is not the person's doing
  var HOLD_SEEK_SECONDS = 0.5;    // a held player this close to the room's place stays where it is
  var RATE_TOLERANCE = 0.001;
  var LOCAL_RATE_TOLERANCE = 0.01;

  var PLAYING = 'playing';
  var ADVICE = { none: 'none', nudge: 'nudge', seek: 'seek', hold: 'hold' };
  var CONTROL = { play: 'play', pause: 'pause', seek: 'seek', speed: 'speed' };

  var WORDS = {
    invitedYou: '{0} invited you to watch together',
    someone: 'Someone',
    join: 'Join',
    notNow: 'Not now',
    joining: 'Joining…',
    couldNotJoin: 'Could not join. Try again.',
    joinUnconfirmed: 'This TV could not confirm you joined. Check the connection and select Join again.',
    inviteExpired: 'This invitation is no longer available. Ask the host for a new invitation.',
    incompatibleRoom: 'This TV could not read the session. Check for updates to Library and the TV app.',
    title: 'Watch together',
    together: 'Together',
    withPeople: 'With {0}',
    leave: 'Leave',
    catchingUp: 'Catching up',
    slowConnection: 'Your connection is slower than everyone else\'s, so the room is no longer waiting for you. A lower quality in Settings will help you keep up.',
    sessionEnded: 'The session ended.',
    close: 'Close',
    paused: '{0} paused',
    played: '{0} pressed play',
    jumped: '{0} jumped to another place',
    speed: '{0} changed the speed',
    otherTitle: '{0} chose something else to watch'
  };

  function text(value) { return value === undefined || value === null ? '' : String(value); }
  function number(value) { var n = Number(value); return isFinite(n) ? n : 0; }
  function list(value) { return Object.prototype.toString.call(value) === '[object Array]' ? value : []; }
  function fill(template, a) { return text(template).replace('{0}', text(a)); }
  function same(a, b) { return text(a).toLowerCase() === text(b).toLowerCase(); }

  // API v1 may gain optional fields. Only open a player for a file in the requested room.
  function matchesRoom(session, id) {
    return !!session && typeof session.sessionId === 'string' && same(session.sessionId, id)
      && typeof session.assetId === 'string' && !!session.assetId.trim();
  }

  /* ---- invitations ---- */

  /** "Alex invited you to watch together". */
  function inviteLine(invite) {
    var host = text(invite && invite.hostDisplayName).trim();
    return fill(WORDS.invitedYou, host || WORDS.someone);
  }

  /** The newest invitation not in `skipped` (an object keyed by session id), or null. */
  function pickInvite(invites, skipped) {
    var skip = skipped || {};
    var open = list(invites).filter(function (invite) { return invite && invite.sessionId && !skip[text(invite.sessionId).toLowerCase()]; });
    open.sort(function (a, b) { return Date.parse(text(b.invitedAtUtc)) - Date.parse(text(a.invitedAtUtc)) || 0; });
    return open[0] || null;
  }

  /**
   * Reads the waiting invitations and says when to show one.
   * deps: { invites() -> Promise<{invites:[]}>, canPrompt() -> bool, onInvite(invite), onGone(invite) }.
   * An invitation is shown once; "Not now" and Back both call handled(), so it is not shown again on the next read.
   */
  function createInviteWatcher(deps) {
    var skipped = {};
    var shown = null;
    var busy = false;
    var generation = 0;

    function keyOf(invite) { return text(invite.sessionId).toLowerCase(); }

    async function poll() {
      if (busy) { return; }
      busy = true;
      var started = generation;
      try {
        var answer;
        try {
          answer = await deps.invites();
        } catch (e) {
          return; // A read that failed is tried again on the next turn; nothing to tell the person.
        }
        if (started !== generation) { return; }
        var waiting = list(answer && answer.invites);
        var present = {};
        waiting.forEach(function (invite) { if (invite && invite.sessionId) { present[keyOf(invite)] = true; } });
        // Forget skips for invitations the Engine no longer lists, so the table stays small.
        Object.keys(skipped).forEach(function (key) { if (!present[key]) { delete skipped[key]; } });
        if (shown && !present[keyOf(shown)]) {
          var gone = shown;
          shown = null;
          if (deps.onGone) { deps.onGone(gone); }
        }
        if (shown) { return; }
        var next = pickInvite(waiting, skipped);
        if (next && (!deps.canPrompt || deps.canPrompt())) {
          shown = next;
          deps.onInvite(next);
        }
      } finally {
        if (started === generation) { busy = false; }
      }
    }

    return {
      poll: poll,
      // Switching profile or signing out discards the previous person's answers and any read in flight.
      reset: function () { generation++; busy = false; skipped = {}; shown = null; },
      /** The person answered or hid the invitation: it is not offered again. */
      handled: function (invite) {
        if (!invite) { return; }
        skipped[keyOf(invite)] = true;
        if (shown && keyOf(shown) === keyOf(invite)) { shown = null; }
      },
      /** The invitation that is on screen now, or null. */
      shown: function () { return shown; }
    };
  }

  /* ---- staying in step ---- */

  /**
   * What to do to the player, given the Engine's one-line advice and how the player is doing (the Dashboard's
   * WatchTogetherAdvicePlan). Returns steps like { kind: 'seek', value: 12.5 }, { kind: 'pause' }, { kind: 'play' },
   * { kind: 'rate', value: 1 }. A settled room returns none.
   */
  function adviceSteps(advice, player) {
    var steps = [];
    var a = advice || {};
    var p = player || {};
    function addPlay() { if (!p.isPlaying) { steps.push({ kind: 'play' }); } }
    function addRate(rate) {
      if (number(rate) > 0 && Math.abs(number(p.rate) - number(rate)) > RATE_TOLERANCE) { steps.push({ kind: 'rate', value: number(rate) }); }
    }
    var target = number(a.targetPositionSeconds);
    switch (a.action) {
      case ADVICE.hold:
        // The room is paused or waiting: stop where the room is.
        if (p.isPlaying) { steps.push({ kind: 'pause' }); }
        if (Math.abs(number(p.position) - target) > HOLD_SEEK_SECONDS) { steps.push({ kind: 'seek', value: target }); }
        addRate(a.rate);
        break;
      case ADVICE.seek:
        steps.push({ kind: 'seek', value: target });
        addPlay();
        addRate(a.rate);
        break;
      case ADVICE.nudge:
        addPlay();
        addRate(a.speedFactor);
        break;
      default:
        // In step. The only job left is the room's own speed again after a nudge.
        addPlay();
        addRate(a.rate);
        break;
    }
    return steps;
  }

  /**
   * Tells "the person paused, played, jumped or changed the speed" apart from "the player did that because the room told it
   * to" (the Dashboard's WatchTogetherLocalActionDetector). A sample is { isPlaying, position, rate, at } with `at` in
   * milliseconds. observe() returns { action, position, rate } or null; applied() is called after the follower moved the player.
   */
  function createLocalActionDetector() {
    var last = null;
    var quietUntil = -Infinity;
    return {
      reset: function () { last = null; quietUntil = -Infinity; },
      applied: function (sample) { last = sample; quietUntil = sample.at + QUIET_MS; },
      observe: function (sample) {
        var before = last;
        last = sample;
        if (!before || sample.at < quietUntil) { return null; }
        if (before.isPlaying !== sample.isPlaying) {
          return { action: sample.isPlaying ? CONTROL.play : CONTROL.pause, position: sample.position, rate: sample.rate };
        }
        var expected = before.position + (before.isPlaying ? (sample.at - before.at) / 1000 * before.rate : 0);
        if (Math.abs(sample.position - expected) > JUMP_SECONDS) {
          return { action: CONTROL.seek, position: sample.position, rate: sample.rate };
        }
        if (Math.abs(sample.rate - before.rate) > LOCAL_RATE_TOLERANCE) {
          return { action: CONTROL.speed, position: sample.position, rate: sample.rate };
        }
        return null;
      }
    };
  }

  /** "Alex paused" for 3 seconds after it happened, never for the person's own action; '' the rest of the time. */
  function actionLabel(lastAction, selfProfileId, nowMs) {
    if (!lastAction || !lastAction.action) { return ''; }
    if (selfProfileId && same(lastAction.profileId, selfProfileId)) { return ''; }
    var at = Date.parse(text(lastAction.atUtc));
    if (isFinite(at) && nowMs - at > ACTION_SHOWN_MS) { return ''; }
    var who = text(lastAction.displayName).trim() || WORDS.someone;
    var key = { pause: WORDS.paused, play: WORDS.played, seek: WORDS.jumped, speed: WORDS.speed, changeTitle: WORDS.otherTitle }[lastAction.action];
    return key ? fill(key, who) : '';
  }

  /** "With Alex, Sam": the other people in the room; '' when the person is alone. */
  function peopleLine(session, selfProfileId) {
    var names = list(session && session.members)
      .filter(function (m) { return m && !same(m.profileId, selfProfileId); })
      .map(function (m) { return text(m.displayName).trim(); })
      .filter(Boolean);
    return names.length ? fill(WORDS.withPeople, names.join(', ')) : '';
  }

  /**
   * Keeps one player in step with one room. One follower per player: when the room moves to another title the follower
   * stops and says so (onTitle), and the page opens the player again for the new title with a new follower.
   *
   * deps:
   *   api      { session(id), report(id, body), control(id, body), leave(id) }  (TV.api.watch… shaped; each returns a Promise)
   *   player   { assetId, ready(), isPlaying(), position(), rate(), isBuffering(), play(), pause(), seek(s), setRate(r) }
   *   session  the room as the Engine last sent it (join answer)
   *   selfProfileId  this person's profile id
   *   now()    milliseconds (default Date.now)
   *   onTitle(session)  the room is on another file
   *   onEnded(message)  the room is over for this person (it ended, or they were taken out)
   *   onChange(view)    something the strip shows changed: { people, action, catchingUp, slow, notice }
   */
  function createFollower(deps) {
    var now = deps.now || function () { return Date.now(); };
    var detector = createLocalActionDetector();
    var session = deps.session;
    var id = text(session.sessionId);
    var stopped = false;
    var busy = false;
    var armed = false;
    var lastReport = -Infinity;
    var lastRead = now();
    var catchingUp = false;
    var slow = false;
    var notice = '';
    var signature = '';

    function view() {
      return {
        people: peopleLine(session, deps.selfProfileId),
        action: actionLabel(session.lastAction, deps.selfProfileId, now()),
        catchingUp: catchingUp,
        slow: slow,
        notice: notice
      };
    }

    function announce() {
      var v = view();
      var sig = JSON.stringify(v);
      if (sig !== signature) {
        signature = sig;
        if (deps.onChange) { deps.onChange(v); }
      }
    }

    function stop() { stopped = true; }

    function end(message) {
      if (stopped) { return; }
      stopped = true;
      if (deps.onEnded) { deps.onEnded(message || WORDS.sessionEnded); }
    }

    // The room is gone for this person when the Engine says it does not exist or they are not in it. Any other refusal (a
    // host-only room says 403 'host-only') leaves them in the room.
    function isGone(error) {
      return !!error && error.name === 'ApiError' && (error.status === 404 || (error.status === 403 && error.code === 'not-member'));
    }

    // Takes a room read in, ignoring one older than what is held. Returns false when the follower stopped (title changed).
    function absorb(fresh) {
      if (stopped) { return false; }
      if (!matchesRoom(fresh, id) || number(fresh.version) < number(session.version)) { return true; }
      session = fresh;
      if (!same(session.assetId, deps.player.assetId)) {
        stopped = true;
        if (deps.onTitle) { deps.onTitle(session); }
        return false;
      }
      return true;
    }

    async function readRoom() {
      lastRead = now();
      try {
        return absorb(await deps.api.session(id));
      } catch (error) {
        if (isGone(error)) { end(WORDS.sessionEnded); return false; }
        return !stopped; // A read that failed is tried again while still following the room.
      }
    }

    async function apply(advice, sample) {
      var steps = adviceSteps(advice, sample);
      if (!steps.length) { return; }
      var playing = sample.isPlaying;
      var position = sample.position;
      var rate = sample.rate;
      steps.forEach(function (step) {
        if (step.kind === 'pause') { deps.player.pause(); playing = false; }
        else if (step.kind === 'play') { deps.player.play(); playing = true; }
        else if (step.kind === 'seek') { deps.player.seek(step.value); position = step.value; }
        else if (step.kind === 'rate') { deps.player.setRate(step.value); rate = step.value; }
      });
      // What the room made the player do is not the person's own doing: it is not sent back.
      detector.applied({ isPlaying: playing, position: position, rate: rate, at: now() });
    }

    function sampleNow() {
      return { isPlaying: !!deps.player.isPlaying(), position: number(deps.player.position()), rate: number(deps.player.rate()) || 1, at: now() };
    }

    async function step() {
      if (stopped || busy) { return; }
      busy = true;
      try {
        var t = now();
        if (t - lastRead >= POLL_MS) {
          if (!(await readRoom())) { return; }
        }
        announce();
        if (!deps.player.ready()) { return; }
        var sample = sampleNow();
        if (!armed) {
          // The first look: whatever the player is doing now is the follower's own start, not the person's doing.
          armed = true;
          detector.applied(sample);
          lastReport = -Infinity;
        }
        var local = detector.observe(sample);
        if (local) {
          lastReport = t;
          await tell(local);
          return;
        }
        if (t - lastReport < REPORT_MS) { return; }
        lastReport = t;
        var advice;
        try {
          advice = await deps.api.report(id, { positionSeconds: Math.max(0, sample.position), isBuffering: !!deps.player.isBuffering() });
        } catch (error) {
          if (isGone(error)) { end(WORDS.sessionEnded); }
          return;
        }
        if (stopped || !advice) { return; }
        if (number(advice.version) > number(session.version)) {
          if (!(await readRoom())) { return; }
        }
        // After reconnect the room may have advanced again, or the read for a new title may have failed.
        if (stopped || (advice.version != null && number(advice.version) !== number(session.version))) { return; }
        catchingUp = !!advice.showCatchingUp;
        slow = !!advice.suggestLowerQuality;
        await apply(advice, sample);
        announce();
      } finally {
        busy = false;
      }
    }

    // The person did something to their own player that the room should hear about.
    async function tell(local) {
      var body = { action: local.action };
      if (local.action === CONTROL.seek) { body.positionSeconds = local.position; }
      if (local.action === CONTROL.speed) { body.rate = local.rate; }
      try {
        var fresh = await deps.api.control(id, body);
        if (stopped || (fresh && !absorb(fresh))) { return; }
        notice = '';
      } catch (error) {
        if (stopped) { return; }
        if (isGone(error)) { end(WORDS.sessionEnded); return; }
        // A host-only room says so in its own words; the next report puts this player back in step.
        notice = text(error && error.message);
      }
      announce();
    }

    return {
      TICK_MS: TICK_MS,
      step: step,
      stop: stop,
      /** Leaves the room (best effort, whatever the Engine answers) and stops following it. */
      leave: async function () {
        stopped = true;
        try { await deps.api.leave(id); } catch (e) { /* A room that cannot be reached drops a silent member by itself. */ }
      },
      session: function () { return session; },
      view: view,
      clearNotice: function () { notice = ''; announce(); }
    };
  }

  TV.watchTogether = {
    WORDS: WORDS,
    POLL_MS: POLL_MS,
    REPORT_MS: REPORT_MS,
    TICK_MS: TICK_MS,
    matchesRoom: matchesRoom,
    inviteLine: inviteLine,
    pickInvite: pickInvite,
    createInviteWatcher: createInviteWatcher,
    adviceSteps: adviceSteps,
    createLocalActionDetector: createLocalActionDetector,
    actionLabel: actionLabel,
    peopleLine: peopleLine,
    createFollower: createFollower
  };
})(window);
