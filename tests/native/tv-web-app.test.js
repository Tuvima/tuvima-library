// Behaviour checks for clients/tv-web/app.js against a small fake page and a stubbed Engine: Back goes up one level and only
// asks to leave from Home; focus is not taken from a person who moved it while a screen loaded; the settings for row density
// and Reduce animation change the page and are kept on the TV only. Plain Node, no packages.
'use strict';

const assert = require('assert');
const path = require('path');

globalThis.window = globalThis;
const store = new Map();
globalThis.localStorage = {
  getItem: (k) => (store.has(k) ? store.get(k) : null),
  setItem: (k, v) => store.set(k, String(v)),
  removeItem: (k) => store.delete(k)
};

/* ---- a fake page: just enough of the DOM for the app to draw into and nav to move around in ---- */

function fakeElement(tag) {
  const classes = new Set();
  const node = {
    tagName: String(tag).toUpperCase(),
    children: [],
    parentNode: null,
    attrs: {},
    style: {},
    hidden: false,
    listeners: {},
    _text: '',
    classList: {
      add: (c) => classes.add(c),
      remove: (c) => classes.delete(c),
      contains: (c) => classes.has(c),
      toggle: (c, on) => { if (on) { classes.add(c); } else { classes.delete(c); } },
      has: (c) => classes.has(c)
    },
    set className(v) { classes.clear(); String(v).split(/\s+/).filter(Boolean).forEach((c) => classes.add(c)); },
    get className() { return Array.from(classes).join(' '); },
    set textContent(v) { node.children.forEach((c) => { c.parentNode = null; }); node.children = []; node._text = String(v); },
    get textContent() { return node._text + node.children.map((c) => c.textContent).join(''); },
    appendChild(child) { child.parentNode = node; node.children.push(child); return child; },
    get childNodes() { return node.children; },
    get firstChild() { return node.children[0]; },
    get lastChild() { return node.children[node.children.length - 1]; },
    replaceChild(child, old) { node.children[node.children.indexOf(old)] = child; child.parentNode = node; old.parentNode = null; },
    removeAttribute(k) { delete node.attrs[k]; },
    removeChild(child) { node.children = node.children.filter((c) => c !== child); child.parentNode = null; return child; },
    setAttribute(k, v) { node.attrs[k] = String(v); },
    getAttribute(k) { return k in node.attrs ? node.attrs[k] : null; },
    hasAttribute(k) { return k in node.attrs; },
    addEventListener(type, fn) { (node.listeners[type] = node.listeners[type] || []).push(fn); },
    click() { (node.listeners.click || []).forEach((fn) => fn({})); },
    focus() { globalThis.document.activeElement = node; },
    blur() {},
    scrollIntoView() {},
    getBoundingClientRect() { return node._rect || { left: 0, right: 100, top: 0, bottom: 50, width: 100, height: 50 }; },
    contains(other) { for (let n = other; n; n = n.parentNode) { if (n === node) { return true; } } return false; },
    all() { return node.children.reduce((list, c) => list.concat([c], c.all()), []); },
    querySelectorAll(selector) {
      const wanted = selector.replace(/^\./, '').split('.');
      return node.all().filter((n) => wanted.every((c) => n.classList.has(c)));
    },
    querySelector(selector) {
      const key = /^\[data-key="([^"]+)"\]$/.exec(selector);
      if (key) { return node.all().find((n) => n.getAttribute('data-key') === key[1]) || null; }
      return node.querySelectorAll(selector)[0] || null;
    }
  };
  return node;
}

const byId = {};
['topnav', 'screen', 'dialog', 'toast'].forEach((id) => { byId[id] = fakeElement(id === 'topnav' ? 'header' : 'div'); });
const bodyNode = fakeElement('body');
let keydown = null;
globalThis.document = {
  activeElement: null,
  body: bodyNode,
  getElementById: (id) => byId[id] || null,
  createElementNS: (_, tag) => fakeElement(tag),
  createElement: (tag) => tag === 'video'
    ? Object.assign(fakeElement(tag), { paused: true, pause() {}, load() {}, canPlayType: () => '' })
    : fakeElement(tag),
  addEventListener(type, fn) { if (type === 'keydown') { keydown = fn; } },
  querySelectorAll() { return []; },
  querySelector(selector) {
    if (selector !== '.focusable.focused') { return null; }
    const all = [byId.topnav, byId.screen, byId.dialog].reduce((l, n) => l.concat(n.all()), []);
    return all.find((n) => n.classList.has('focusable') && n.classList.has('focused')) || null;
  }
};
globalThis.getComputedStyle = () => ({ visibility: 'visible' });
globalThis.requestAnimationFrame = undefined;
// nav looks for focusables under document (no scope): give it the live tree.
const pageRoots = [byId.topnav, byId.screen, byId.dialog];
bodyNode.contains = (node) => pageRoots.some((root) => root === node || root.contains(node));
document.querySelectorAll = (selector) => pageRoots.reduce((l, n) => l.concat(n.querySelectorAll(selector)), []);

const filmCard = (n) => ({ id: '11111111-1111-1111-1111-' + String(100000000000 + n), title: 'Film ' + n, mediaType: 'Movie', artwork: {} });
const HOME = { shelves: [{ key: 'new', title: 'New', hasMore: true, items: Array.from({ length: 12 }, (_, n) => filmCard(n)) }] };
const SHELF_PAGE = { shelf: { key: 'new', title: 'New', items: [filmCard(12), filmCard(13)] }, nextCursor: null, offset: 12, limit: 12, hasMore: false };
const requested = [];
const pending = [];
globalThis.fetch = async (url) => {
  const u = String(url);
  requested.push(u);
  if (u.indexOf('/api/v1/display/shelves/') >= 0) {
    return { ok: true, status: 200, headers: { get: () => null }, text: async () => JSON.stringify(SHELF_PAGE), json: async () => SHELF_PAGE };
  }
  if (u.indexOf('.well-known/tuvima') >= 0) {
    return { ok: true, status: 200, headers: { get: () => null }, json: async () => ({ supported_api_versions: ['1'] }) };
  }
  if (u.indexOf('/api/v1/display/home') >= 0) {
    return new Promise((resolve) => pending.push(() => resolve({ ok: true, status: 200, headers: { get: () => null }, text: async () => JSON.stringify(HOME), json: async () => HOME })));
  }
  return { ok: true, status: 200, headers: { get: () => null }, text: async () => '{}', json: async () => ({}) };
};

// A paired TV on a server: the address and tokens are already stored when the scripts load.
store.set('tuvima.tv.server', 'http://nas.local');
store.set('tuvima.tv.tokens', JSON.stringify({ access: 'a', refresh: 'r', expiresAt: Date.now() + 600000, deviceId: 'd', profileId: 'p' }));

const client = path.join(__dirname, '..', '..', 'clients', 'tv-web');
require(path.join(client, 'api.js'));
require(path.join(client, 'tv-rules.js'));
require(path.join(client, 'perf.js'));
require(path.join(client, 'universe.js'));
require(path.join(client, 'nav.js'));
require(path.join(client, 'find-another.js'));
require(path.join(client, 'watch-together.js'));
require(path.join(client, 'watch-together-chat.js'));
require(path.join(client, 'player-logic.js'));
require(path.join(client, 'player.js'));

const tick = () => new Promise((resolve) => setImmediate(resolve));
function press(name, keyCode) {
  keydown({ key: name, keyCode, preventDefault() {} });
}
// The fake page has no layout: give the top bar items places side by side so Left and Right can tell them apart.
function layOutTopBar() {
  byId.topnav.all().filter((n) => n.classList.has('focusable')).forEach((n, i) => {
    n._rect = { left: i * 120, right: i * 120 + 100, top: 0, bottom: 50, width: 100, height: 50 };
  });
}
function navItem(key) { return byId.topnav.all().find((n) => n.getAttribute('data-key') === key); }

const tests = [];
function test(name, fn) { tests.push([name, fn]); }

(async () => {
  const exits = [];
  window.tizen = { application: { getCurrentApplication: () => ({ exit: () => exits.push('exit') }) } };

  require(path.join(client, 'app.js'));
  await tick(); await tick();
  const app = window.TV.app;

  test('Home draws quiet placeholder shapes while its rows load, never a blank screen', () => {
    assert.ok(byId.screen.querySelectorAll('.skeleton').length > 0, 'placeholder tiles are on screen');
    assert.strictEqual(byId.screen.querySelectorAll('.skeleton.focusable').length, 0, 'a placeholder cannot take focus');
  });

  test('focus stays where the person put it when content finishes loading', async () => {
    assert.ok(navItem('nav-home'), 'the top bar is drawn');
    layOutTopBar();
    window.TV.nav.focus(navItem('nav-home'));
    press('ArrowRight', 39);                       // the person moves to Watch while Home is still loading
    const where = document.activeElement.getAttribute('data-key');
    assert.notStrictEqual(where, 'nav-home');
    const release = pending.splice(0);
    release.forEach((fn) => fn());
    await tick(); await tick(); await tick();
    assert.strictEqual(byId.screen.querySelectorAll('.skeleton').length, 0, 'Home finished drawing');
    assert.ok(byId.screen.querySelectorAll('.tile.focusable').length > 0, 'Home has a tile the focus could have jumped to');
    assert.strictEqual(document.activeElement.getAttribute('data-key'), where, 'the focus did not jump into the content');
  });

  test('Home asks for 12 cards a row and reads the next page of a row when the focus nears its end', async () => {
    const home = requested.filter((u) => u.indexOf('/api/v1/display/home') >= 0)[0];
    assert.ok(home.indexOf('limit=12') >= 0, 'Home asked for a smaller first page: ' + home);
    const cards = () => byId.screen.querySelectorAll('.tile.focusable').filter((n) => String(n.getAttribute('data-key')).indexOf('card:') === 0);
    assert.strictEqual(cards().length, 12);
    window.TV.nav.focus(cards()[3]);
    await tick();
    assert.strictEqual(requested.filter((u) => u.indexOf('/display/shelves/') >= 0).length, 0, 'far from the end reads nothing');
    window.TV.nav.focus(cards()[8]);
    await tick(); await tick();
    const pages = requested.filter((u) => u.indexOf('/display/shelves/') >= 0);
    assert.strictEqual(pages.length, 1);
    assert.ok(pages[0].indexOf('/shelves/new?offset=12&limit=12') >= 0, pages[0]);
    assert.strictEqual(cards().length, 14, 'the next two cards joined the row');
    window.TV.nav.focus(cards()[12]);
    await tick(); await tick();
    assert.strictEqual(requested.filter((u) => u.indexOf('/display/shelves/') >= 0).length, 1, 'the Engine said there is no more');
  });

  test('Back on Watch goes up to Home; on Home it goes to the top bar; then it asks before leaving', async () => {
    navItem('nav-watch').click();
    await tick(); await tick();
    assert.ok(navItem('nav-watch').classList.contains('current'));
    window.TV.nav.focus(navItem('nav-watch'));
    press('Escape', 27);
    await tick(); await tick();
    pending.splice(0).forEach((fn) => fn());
    await tick(); await tick();
    assert.ok(navItem('nav-home').classList.contains('current'), 'Back went up to Home');
    assert.strictEqual(exits.length, 0, 'the app did not close');

    window.TV.nav.focus(navItem('nav-home'));
    press('Escape', 27);                           // from the top bar of Home: the question
    await tick();
    assert.strictEqual(byId.dialog.hidden, false, 'a confirmation is showing');
    assert.ok(byId.dialog.textContent.indexOf('Leave Library?') >= 0);
    assert.strictEqual(exits.length, 0, 'nothing closed yet');

    press('Escape', 27);                           // Back on the question says no
    await tick();
    assert.strictEqual(byId.dialog.hidden, true);
    assert.strictEqual(exits.length, 0);

    press('Escape', 27);
    await tick();
    const yes = byId.dialog.all().find((n) => n.getAttribute('data-key') === 'dialog-ok');
    yes.click();
    await tick();
    assert.strictEqual(exits.length, 1, 'only the confirmed Leave closes the app');
  });

  test('Row density and Reduce animation change the page and are kept on this TV', async () => {
    app.go('settings', {}, { root: true });
    await tick(); await tick();
    const density = byId.screen.all().find((n) => n.getAttribute('data-key') === 'density');
    const reduce = byId.screen.all().find((n) => n.getAttribute('data-key') === 'reduce-animation');
    assert.ok(density && reduce, 'both settings are listed');
    density.click();
    assert.strictEqual(store.get('tuvima.tv.density'), 'compact');
    assert.ok(bodyNode.classList.has('density-compact'));
    density.click();
    assert.ok(bodyNode.classList.has('density-large') && !bodyNode.classList.has('density-compact'));
    density.click();
    assert.ok(!bodyNode.classList.has('density-large'));
    reduce.click();
    assert.strictEqual(store.get('tuvima.tv.reduceAnimation'), 'on');
    assert.ok(bodyNode.classList.has('reduce-motion'));
    reduce.click();
    assert.strictEqual(store.get('tuvima.tv.reduceAnimation'), 'off');
    assert.ok(!bodyNode.classList.has('reduce-motion'));
  });

  test('a late empty episode list keeps focus on a surviving tool or returns it to Play', async () => {
    const { api, player, nav } = window.TV;
    const manifest = api.manifest;
    api.manifest = async () => ({ recommendedDelivery: 'hls', hlsStatus: 'ready', hlsUrl: '/sample.m3u8' });
    window.Hls = { isSupported: () => false };
    try {
      for (const [from, to, openBeforeLoad] of [
        ['tool-episodes', 'play-pause', false],
        ['tool-audio-subtitles', 'tool-audio-subtitles', false],
        ['tool-episodes', 'play-pause', true]
      ]) {
        let release;
        const episodes = new Promise((resolve) => { release = resolve; });
        const screen = player.open({ assetId: 'one', showId: 'show', restart: true, getEpisodes: () => episodes });
        try {
          await tick();
          const button = (key) => bodyNode.all().find((n) => n.getAttribute('data-key') === key);
          press('ArrowDown', 40); // Show the controls.
          assert.ok(nav.focus(button(from)));
          if (openBeforeLoad) { press('Enter', 13); }
          release({});
          await tick();
          assert.strictEqual(button('tool-episodes'), undefined);
          if (openBeforeLoad) {
            assert.strictEqual(nav.remember(), 'panel-close');
            press('ArrowLeft', 37);
            assert.strictEqual(nav.remember(), 'play-pause', 'the panel owner disappeared');
            continue;
          }
          assert.strictEqual(document.activeElement, button(to), 'focus must be on the live button');
          if (to === 'tool-audio-subtitles') {
            press('Enter', 13);
            const row = button('subs-off');
            assert.strictEqual(nav.remember(), 'subs-off');
            // The seek bar is closer to the panel than the tool which opened it.
            row._rect = { left: 900, right: 1200, top: 0, width: 300, height: 50 };
            button('seek')._rect = { left: 700, right: 800, top: 0, width: 100, height: 50 };
            button('panel-close')._rect = { left: 1250, right: 1350, top: 0, width: 100, height: 50 };
            press('ArrowRight', 39);
            assert.strictEqual(nav.remember(), 'panel-close');
            press('ArrowLeft', 37);
            assert.strictEqual(nav.remember(), 'subs-off', 'keep horizontal movement within the panel');
            press('ArrowLeft', 37);
            assert.strictEqual(nav.remember(), to);
            assert.ok(bodyNode.all().includes(row), 'Left keeps the panel open');
            press('Escape', 27);
            assert.strictEqual(nav.remember(), to);
            assert.strictEqual(button('subs-off'), undefined, 'Back closes the panel');
          }
        } finally { screen.close(); }
      }
    } finally {
      api.manifest = manifest;
      delete window.Hls;
    }
  });

  test('the visible and accessible finish time clear on pause and buffering, and update on rate changes', async () => {
    const { api, player } = window.TV;
    const manifest = api.manifest;
    const heartbeat = api.heartbeat;
    api.manifest = async () => ({ recommendedDelivery: 'hls', hlsStatus: 'ready', hlsUrl: '/sample.m3u8' });
    api.heartbeat = async () => {};
    window.Hls = { isSupported: () => false };
    const screen = player.open({ assetId: 'one', restart: true });
    try {
      await tick();
      const video = bodyNode.all().find((n) => n.tagName === 'VIDEO');
      const seek = bodyNode.all().find((n) => n.getAttribute('data-key') === 'seek');
      const right = bodyNode.querySelector('.player-time.right');
      const fire = (event) => video.listeners[event].forEach((fn) => fn({}));
      Object.assign(video, { currentTime: 60, duration: 3660, playbackRate: 1, paused: false });
      fire('playing');
      const normal = right.textContent;
      assert.match(normal, /Ends around/);
      assert.ok(seek.getAttribute('aria-label').includes(normal));
      video.playbackRate = 2;
      fire('ratechange');
      assert.notStrictEqual(right.textContent, normal);
      assert.match(right.textContent, /Ends around/);
      fire('waiting');
      assert.doesNotMatch(right.textContent, /Ends around/);
      fire('playing');
      assert.match(right.textContent, /Ends around/);
      video.paused = true;
      fire('pause');
      assert.doesNotMatch(seek.getAttribute('aria-label'), /Ends around/);
      assert.doesNotMatch(right.textContent, /Ends around/);
    } finally {
      screen.close();
      api.manifest = manifest;
      api.heartbeat = heartbeat;
      delete window.Hls;
    }
  });

  let failed = 0;
  const queue = tests.slice();
  // The tests above register inside this async block; run them in order now.
  for (const [name, fn] of queue) {
    try { await fn(); } catch (e) { failed++; console.error('FAIL ' + name + '\n  ' + (e && e.stack)); }
  }
  if (failed) { process.exit(1); }
  console.log('tv-web app checks passed (' + queue.length + ')');
  process.exit(0);
})().catch((e) => { console.error(e); process.exit(1); });
