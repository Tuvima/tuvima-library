/*
 * Tuvima TV web client - remote rules and device settings logic.
 *
 * Plain functions with no DOM, so Node can test them (spec tv-speed-and-remote-navigation, D4 to D6): what Back does on each
 * screen, wrapping of long rows, PIN entry from number keys and a keyboard, the row density choices, and the Reduce animation
 * default from a quick speed probe. app.js and nav.js draw and act on the answers. Classic script so a packaged app can load
 * it from file://.
 */
(function (global) {
  'use strict';

  var TV = (global.TV = global.TV || {});

  /* ---- Back (D5: always up one level; leaves the app only from Home, after a confirmation) ---- */

  var NO_EXIT_SCREENS = { start: true, connect: true, pair: true };

  /**
   * What Back does. state: { screen, isMain, historyDepth, focusInTopBar }.
   *   'go-back'       show the screen before this one
   *   'go-home'       a tab or a page with nothing before it goes up to Home
   *   'focus-top-bar' Home with the focus in its rows: first back to the top bar
   *   'confirm-exit'  Home with the focus in the top bar: ask, then leave
   *   'ignore'        start, connect and pair screens: Back never closes the app from there
   */
  function backAction(state) {
    var s = state || {};
    if (s.historyDepth > 0) { return 'go-back'; }
    if (NO_EXIT_SCREENS[s.screen]) { return 'ignore'; }
    if (s.screen === 'home') { return s.focusInTopBar ? 'confirm-exit' : 'focus-top-bar'; }
    return 'go-home';
  }

  /* ---- long rows (D5: wrap, so the far end is one press away) ---- */

  var WRAP_MIN_TILES = 10;

  /**
   * Where Left or Right goes when it would run off the end of a row of `count` tiles, from the tile at `index`.
   * Returns the index to focus, or -1 when the row is short or the key is not at an end.
   */
  function wrapTarget(index, count, direction, minCount) {
    if (!(count >= (minCount || WRAP_MIN_TILES))) { return -1; }
    if (direction === 'left' && index === 0) { return count - 1; }
    if (direction === 'right' && index === count - 1) { return 0; }
    return -1;
  }

  /* ---- Home row paging (D7: a few cards per row first, the rest as the person nears the end) ---- */

  var HOME_ROW_LIMIT = 12;       // cards per Home row on first paint, and per page after that
  var ROW_PREFETCH_TILES = 4;    // the next page is read when the focus is this close to the last loaded card

  /**
   * True when the focus on card `index` of a row holding `count` loaded cards is near enough to the end to read the next page:
   * the Engine said the row has more (`hasMore`) and no page is already coming (`busy`).
   */
  function shouldLoadMore(index, count, hasMore, busy) {
    if (!hasMore || busy || !(count > 0) || !(index >= 0)) { return false; }
    return count - 1 - index <= ROW_PREFETCH_TILES;
  }

  /* ---- PIN entry (D5: number keys and a keyboard) ---- */

  /** '0' to '9' for a digit key (top row, number pad or a remote's number keys), else null. */
  function digitOf(event) {
    var e = event || {};
    if (typeof e.key === 'string' && /^[0-9]$/.test(e.key)) { return e.key; }
    var code = e.keyCode;
    if (code >= 48 && code <= 57) { return String(code - 48); }
    if (code >= 96 && code <= 105) { return String(code - 96); }
    return null;
  }

  function isDeleteKey(event) {
    var e = event || {};
    return e.key === 'Backspace' || e.key === 'Delete' || e.keyCode === 8 || e.keyCode === 46;
  }

  /**
   * Applies one key to the PIN being typed. state: { pin, typed } (typed: a number or Delete key was used, so Enter means
   * "done" rather than "press the focused button"). Returns { used, pin, typed, submit }.
   */
  function pinKey(state, event, action, maxLength) {
    var pin = (state && state.pin) || '';
    var typed = !!(state && state.typed);
    var max = maxLength || 8;
    var digit = digitOf(event);
    if (digit !== null) {
      if (pin.length < max) { pin += digit; }
      return { used: true, pin: pin, typed: true, submit: false };
    }
    if (isDeleteKey(event)) {
      return { used: true, pin: pin.slice(0, -1), typed: true, submit: false };
    }
    if (action === 'enter' && typed && pin) {
      return { used: true, pin: pin, typed: typed, submit: true };
    }
    return { used: false, pin: pin, typed: typed, submit: false };
  }

  /* ---- Row density (D6) ---- */

  var DENSITIES = [
    { value: 'normal', label: 'Normal' },
    { value: 'compact', label: 'Compact' },
    { value: 'large', label: 'Large' }
  ];

  function densityOf(value) {
    for (var i = 0; i < DENSITIES.length; i++) {
      if (DENSITIES[i].value === value) { return DENSITIES[i]; }
    }
    return DENSITIES[0];
  }

  /** The choice after `current` in the cycle (Normal, Compact, Large, Normal...). */
  function nextDensity(current) {
    var at = DENSITIES.indexOf(densityOf(current));
    return DENSITIES[(at + 1) % DENSITIES.length];
  }

  /* ---- Reduce animation (D4) ---- */

  var SLOW_FRAME_MS = 28;     // a median frame slower than this (below about 36 frames a second) marks a slow device
  var PROBE_FRAMES = 30;
  var PROBE_SKIP = 3;         // the first frames include start-up work; they say nothing about the device

  function median(numbers) {
    var sorted = numbers.slice().sort(function (a, b) { return a - b; });
    var mid = Math.floor(sorted.length / 2);
    return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
  }

  /** True when the time between frames says the device is slow. Too few frames to judge counts as not slow. */
  function isSlowDevice(frameTimes) {
    var times = (frameTimes || []).slice(PROBE_SKIP);
    if (times.length < 8) { return false; }
    var gaps = [];
    for (var i = 1; i < times.length; i++) { gaps.push(times[i] - times[i - 1]); }
    return median(gaps) > SLOW_FRAME_MS;
  }

  /**
   * Samples frame times: requestFrame(callback) calls the callback with a timestamp in milliseconds on the next frame
   * (requestAnimationFrame in the app). Calls done(slow) once, after `frames` frames.
   */
  function probeSpeed(requestFrame, done, frames) {
    var wanted = frames || PROBE_FRAMES;
    var times = [];
    function step(timestamp) {
      times.push(timestamp);
      if (times.length >= wanted) { done(isSlowDevice(times)); return; }
      requestFrame(step);
    }
    requestFrame(step);
  }

  /** The setting a person made ('on' or 'off') wins; otherwise a slow device (from the probe) gets it on. */
  function reduceAnimationOn(saved, probeResult) {
    if (saved === 'on') { return true; }
    if (saved === 'off') { return false; }
    return probeResult === 'slow';
  }

  TV.rules = {
    backAction: backAction,
    wrapTarget: wrapTarget,
    WRAP_MIN_TILES: WRAP_MIN_TILES,
    HOME_ROW_LIMIT: HOME_ROW_LIMIT,
    ROW_PREFETCH_TILES: ROW_PREFETCH_TILES,
    shouldLoadMore: shouldLoadMore,
    digitOf: digitOf,
    pinKey: pinKey,
    DENSITIES: DENSITIES,
    densityOf: densityOf,
    nextDensity: nextDensity,
    SLOW_FRAME_MS: SLOW_FRAME_MS,
    isSlowDevice: isSlowDevice,
    probeSpeed: probeSpeed,
    reduceAnimationOn: reduceAnimationOn
  };
})(window);
