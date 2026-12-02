/*
 * Tuvima TV web client - speed measurements against the TV speed budget.
 *
 * Spec tv-speed-and-remote-navigation, D2 and WP1. It times the numbers the budget names, on the device the app runs on:
 *   firstUsableHome  start of the page to Home drawn with the focus on it
 *   focusMove        a direction key to the focus ring painted
 *   titleOpenWarm    open a title page that was opened before in this session (artwork and the Engine's answer are warm)
 *   titleOpenCold    the first open of a title page (reported, not part of the budget)
 *   playbackStart    Play to the first frame playing
 * It is off unless the page was opened with ?perf=1 (kept on in this browser until ?perf=0). While on it logs each number to
 * the console as "[tv-perf]", keeps the report in localStorage ("tuvima.tv.perf.report") and shows a small line on screen.
 * `tools/measure.mjs` reads such a report and compares it with the budget. The logic has no DOM so Node can test it.
 * Classic script so a packaged app can load it from file://.
 */
(function (global) {
  'use strict';

  var TV = (global.TV = global.TV || {});

  var FLAG_KEY = 'tuvima.tv.perf';
  var REPORT_KEY = 'tuvima.tv.perf.report';

  // The starting numbers from the spec (D2), tuned after the first measurements.
  var BUDGET = {
    firstUsableHome: 4000,
    focusMove: 100,
    titleOpenWarm: 1000,
    playbackStart: 5000
  };

  var METRICS = ['firstUsableHome', 'focusMove', 'titleOpenWarm', 'titleOpenCold', 'playbackStart'];

  function percentile(sorted, p) {
    if (!sorted.length) { return 0; }
    var rank = Math.max(1, Math.ceil(p * sorted.length));
    return sorted[Math.min(sorted.length, rank) - 1];
  }

  function round(n) { return Math.round(n * 10) / 10; }

  /** { count, p50, p95, max } in milliseconds for a list of samples. */
  function summarize(samples) {
    var sorted = (samples || []).slice().sort(function (a, b) { return a - b; });
    return {
      count: sorted.length,
      p50: round(percentile(sorted, 0.5)),
      p95: round(percentile(sorted, 0.95)),
      max: round(sorted.length ? sorted[sorted.length - 1] : 0)
    };
  }

  /**
   * Compares a report with the budget. The number judged is the 95th percentile (the one sample of a single-sample metric).
   * Returns { rows: [{ metric, budgetMs, valueMs, count, status }], overall } where status is pass, fail or missing, and
   * overall is pass (every budget metric passes), fail (one fails) or incomplete (none fails but one was never measured).
   */
  function evaluate(report, budget) {
    var limits = budget || BUDGET;
    var metrics = (report && report.metrics) || {};
    var rows = [];
    var failed = false;
    var missing = false;
    Object.keys(limits).forEach(function (name) {
      var m = metrics[name];
      if (!m || !m.count) {
        rows.push({ metric: name, budgetMs: limits[name], valueMs: null, count: 0, status: 'missing' });
        missing = true;
        return;
      }
      var pass = m.p95 <= limits[name];
      if (!pass) { failed = true; }
      rows.push({ metric: name, budgetMs: limits[name], valueMs: m.p95, count: m.count, status: pass ? 'pass' : 'fail' });
    });
    return { rows: rows, overall: failed ? 'fail' : (missing ? 'incomplete' : 'pass') };
  }

  function platformOf(userAgent) {
    var ua = String(userAgent || '');
    if (/tizen|samsung/i.test(ua)) { return 'tizen'; }
    if (/web0s|webos|netcast/i.test(ua)) { return 'webos'; }
    return 'browser';
  }

  /**
   * A recorder. env: { now() -> ms, enabled, read(key), write(key, value), log(text), userAgent, frame(callback), info() }.
   * Everything but `now` is optional.
   */
  function create(env) {
    var e = env || {};
    var now = e.now;
    var samples = {};
    var started = {};
    var seenTitles = {};
    var homeDone = false;
    var lastSaved = -Infinity;
    METRICS.forEach(function (name) { samples[name] = []; });

    function enabled() { return typeof e.enabled === 'function' ? !!e.enabled() : !!e.enabled; }

    function report() {
      var metrics = {};
      METRICS.forEach(function (name) { metrics[name] = summarize(samples[name]); });
      var extra = typeof e.info === 'function' ? e.info() : {};
      return {
        version: 1,
        platform: platformOf(e.userAgent),
        userAgent: e.userAgent || '',
        screen: extra.screen || null,
        density: extra.density || null,
        reduceAnimation: extra.reduceAnimation === undefined ? null : extra.reduceAnimation,
        metrics: metrics
      };
    }

    function save(force) {
      var t = now();
      if (!force && t - lastSaved < 1000) { return; }
      lastSaved = t;
      if (typeof e.write === 'function') { e.write(REPORT_KEY, JSON.stringify(report())); }
    }

    function record(name, ms, quiet) {
      if (!enabled() || !samples[name]) { return; }
      samples[name].push(ms);
      if (!quiet && typeof e.log === 'function') { e.log('[tv-perf] ' + name + ' ' + round(ms) + ' ms'); }
      if (typeof e.show === 'function') {
        var s = summarize(samples[name]);
        e.show(name, round(ms), s);
      }
      save(!quiet);
    }

    return {
      BUDGET: BUDGET,
      enabled: enabled,
      record: record,
      report: report,

      /** Home is drawn and focused: the first call records the time since the page started. */
      homeUsable: function () {
        if (homeDone || !enabled()) { return; }
        homeDone = true;
        record('firstUsableHome', now() - (e.pageStart || 0));
      },

      /** A direction key came in at `startedAt`; records when the focus ring is on screen. */
      focusMove: function (startedAt) {
        if (!enabled()) { return; }
        function finish() { record('focusMove', now() - startedAt, true); }
        if (typeof e.frame === 'function') { e.frame(function () { e.frame(finish); }); } else { finish(); }
      },

      /** A title page was asked for. */
      titleOpen: function (id) {
        if (enabled()) { started['title:' + id] = now(); }
      },
      /** That title page is drawn and focused. */
      titleReady: function (id) {
        var key = 'title:' + id;
        if (!enabled() || started[key] === undefined) { return; }
        var ms = now() - started[key];
        delete started[key];
        record(seenTitles[id] ? 'titleOpenWarm' : 'titleOpenCold', ms);
        seenTitles[id] = true;
      },

      playbackBegin: function () { if (enabled()) { started.playback = now(); } },
      playbackStarted: function () {
        if (!enabled() || started.playback === undefined) { return; }
        var ms = now() - started.playback;
        delete started.playback;
        record('playbackStart', ms);
      }
    };
  }

  /* ---- the instance the app uses ---- */

  function readFlag() {
    var search = '';
    try { search = (global.location && global.location.search) || ''; } catch (err) { search = ''; }
    var stored = null;
    try { stored = global.localStorage.getItem(FLAG_KEY); } catch (err) { stored = null; }
    if (/[?&]perf=0\b/.test(search)) {
      try { global.localStorage.removeItem(FLAG_KEY); } catch (err) { /* storage can be blocked; the flag is simply off */ }
      return false;
    }
    if (/[?&]perf=1\b/.test(search)) {
      try { global.localStorage.setItem(FLAG_KEY, '1'); } catch (err) { /* storage can be blocked; on for this load only */ }
      return true;
    }
    return stored === '1';
  }

  var perfNow = function () {
    return global.performance && typeof global.performance.now === 'function' ? global.performance.now() : Date.now();
  };

  var screenLines = {};
  var appEnabled = readFlag();
  var recorder = create({
    now: perfNow,
    enabled: function () { return appEnabled; },
    pageStart: 0,
    userAgent: global.navigator ? global.navigator.userAgent : '',
    read: function (key) { try { return global.localStorage.getItem(key); } catch (err) { return null; } },
    write: function (key, value) { try { global.localStorage.setItem(key, value); } catch (err) { /* the console line still carries the number */ } },
    log: function (line) { if (global.console && global.console.log) { global.console.log(line); } },
    frame: function (callback) {
      if (typeof global.requestAnimationFrame === 'function') { global.requestAnimationFrame(function () { callback(); }); } else { callback(); }
    },
    info: function () {
      var body = global.document && global.document.body;
      return {
        screen: global.screen ? { width: global.screen.width, height: global.screen.height } : null,
        density: body ? (/density-(compact|large)/.exec(body.className) || [0, 'normal'])[1] : null,
        reduceAnimation: body ? /\breduce-motion\b/.test(body.className) : null
      };
    },
    show: function (name, ms, s) {
      var doc = global.document;
      if (!doc || !doc.body || typeof doc.createElement !== 'function') { return; }
      var node = doc.getElementById('perf');
      if (!node) {
        node = doc.createElement('div');
        node.id = 'perf';
        node.className = 'perf-line';
        doc.body.appendChild(node);
      }
      screenLines[name] = name + ' ' + ms + ' ms (p95 ' + s.p95 + ', n ' + s.count + ')';
      var parts = [];
      for (var key in screenLines) {
        if (Object.prototype.hasOwnProperty.call(screenLines, key)) { parts.push(screenLines[key]); }
      }
      node.textContent = parts.join('   ');
    }
  });

  TV.perf = {
    BUDGET: BUDGET,
    METRICS: METRICS,
    REPORT_KEY: REPORT_KEY,
    create: create,
    summarize: summarize,
    evaluate: evaluate,
    platformOf: platformOf,
    enabled: recorder.enabled,
    report: recorder.report,
    homeUsable: recorder.homeUsable,
    focusMove: recorder.focusMove,
    now: perfNow,
    titleOpen: recorder.titleOpen,
    titleReady: recorder.titleReady,
    playbackBegin: recorder.playbackBegin,
    playbackStarted: recorder.playbackStarted
  };
})(window);
