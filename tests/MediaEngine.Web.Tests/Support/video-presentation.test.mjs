import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

class Surface {
    constructor() {
        this.listeners = new Map(); this.children = []; this.dataset = {}; this.style = { setProperty() {}, removeProperty() {} };
        this.attributes = {}; this._connected = true; this.clientHeight = 100;
        const values = new Set(); this.classList = { contains: key => values.has(key), toggle: (key, on) => on ? values.add(key) : values.delete(key), remove: key => values.delete(key) };
    }
    addEventListener(name, callback) { if (!this.listeners.has(name)) this.listeners.set(name, new Set()); this.listeners.get(name).add(callback); }
    removeEventListener(name, callback) { this.listeners.get(name)?.delete(callback); }
    emit(name, properties = {}) { for (const callback of this.listeners.get(name) || []) callback({ target: this, ...properties }); }
    querySelector() { return null; }
    querySelectorAll() { return this.children; }
    contains(value) { return this === value || this.children.includes(value); }
    countListeners() { return [...this.listeners.values()].reduce((total, set) => total + set.size, 0); }
    get isConnected() { return this.parentNode ? this.parentNode.isConnected : this._connected; }
    setAttribute(name, value) { this.attributes[name] = value; }
    focus() { this.focusCount = (this.focusCount || 0) + 1; }
    getBoundingClientRect() { return { top: 400, right: 300, width: 280, height: 200 }; }
    append(...nodes) { for (const node of nodes) { node.remove(); this.children.push(node); node.parentNode = this; node._connected = true; } }
    before(node) { const parent = this.parentNode; node.remove(); parent.children.splice(parent.children.indexOf(this), 0, node); node.parentNode = parent; node._connected = true; }
    remove() { if (this.parentNode) this.parentNode.children.splice(this.parentNode.children.indexOf(this), 1); this.parentNode = null; this._connected = false; }
    replaceWith(node) { const parent = this.parentNode; node.remove(); parent.children.splice(parent.children.indexOf(this), 1, node); node.parentNode = parent; node._connected = true; this.parentNode = null; this._connected = false; }
}
function runtime(file) {
    let milliseconds = 0;
    const intervals = new Map(), timeouts = new Map(); let id = 0;
    const document = new Surface(), window = new Surface(); document.body = new Surface(); document.documentElement = new Surface(); document.hidden = false;
    const observers = [];
    document.createComment = () => new Surface();
    const sandbox = { WeakMap, Map, Set, Number, Math, String, Object, document, window,
        performance: { now: () => milliseconds }, queueMicrotask: callback => callback(),
        innerWidth: 320, innerHeight: 720, requestAnimationFrame: callback => callback(),
        matchMedia: () => Object.assign(new Surface(), { matches: true }),
        ResizeObserver: class { observe() {} disconnect() {} }, MutationObserver: class { constructor(callback) { observers.push(callback); } observe() {} disconnect() {} },
        setInterval: callback => { intervals.set(++id, callback); return id; }, clearInterval: key => intervals.delete(key),
        setTimeout: (callback, delay) => { timeouts.set(++id, { callback, delay }); return id; }, clearTimeout: key => timeouts.delete(key) };
    const source = readFileSync(new URL(`../../../src/MediaEngine.Web/wwwroot/js/${file}`, import.meta.url), 'utf8').replaceAll('export function ', 'function ').replaceAll('export const ', 'const ');
    vm.runInNewContext(`${source}\nglobalThis.exports = { attach, update, detach, ${file === 'video-presentation.js' ? 'bindSource' : file === 'playback-chrome.js' ? 'setHold, reveal, currentCaption' : ''} };`, sandbox);
    return { api: sandbox.exports, document, window, intervals, timeouts, observers,
        setViewport: bounds => { window.visualViewport = sandbox.visualViewport = Object.assign(new Surface(), bounds); },
        advance: seconds => { milliseconds += seconds * 1000; for (const callback of intervals.values()) callback(); },
        idle: () => { for (const [key, timer] of [...timeouts]) { timeouts.delete(key); timer.callback(); } } };
}
function media() {
    const video = new Surface(); Object.assign(video, { currentTime:0, paused: false, ended: false, readyState: 4, error: null, currentSrc: 'source-a', src: 'source-a' });
    Object.assign(video.dataset, { playbackAssetId: 'asset-a', playbackRequestVersion: '1', playbackSource: 'source-a' }); return video;
}

function captionRuntime() {
    const source = readFileSync(new URL('../../../src/MediaEngine.Web/wwwroot/js/playback-core.js', import.meta.url), 'utf8');
    const inventory = source.slice(source.indexOf('    function readCaptionTrackChoices('), source.indexOf('    function currentCaptionBinding('));
    const selection = source.slice(source.indexOf('    function currentCaptionBinding('), source.indexOf('    function audioObserverFor('));
    const sandbox = {};
    vm.runInNewContext(`${inventory}\n${selection}\nglobalThis.api = { synchronizeCaptionSelection, selectCaptionTrack, readCaptionTrackChoices };`, sandbox);
    return sandbox.api;
}
function captionMedia() {
    const video = media();
    const embedded = { kind: 'subtitles', mode: 'showing', label: 'Subtitles (EN)', language: 'en' };
    const managed = { kind: 'subtitles', mode: 'showing', label: 'EN', language: 'en' };
    const nodes = [{ track: embedded, default: true, dataset: { playbackTrackKey: 'manifest:0' } },
        { track: managed, default: false, dataset: { playbackTrackKey: 'managed:preferred', playbackPreferred: 'true' } }];
    video.textTracks = [embedded, managed]; video.querySelectorAll = () => nodes;
    video._tuvimaVideoBinding = { profile: 'profile-a', asset: 'asset-a', request: 1 };
    return { video, embedded, managed, nodes };
}

test('Lens reads only the current visible subtitle, withholding hidden, stale or ambiguous tracks', () => {
    const { currentCaption } = runtime('playback-chrome.js').api;
    const cue = (startTime, endTime, textContent) => ({startTime, endTime, getCueAsHTML: () => ({textContent})});
    const track = {kind: 'captions', mode: 'showing', activeCues: [cue(1, 2, 'Old'), cue(2, 3, 'Now'), cue(3, 4, 'Later')]};
    const video = {currentTime: 2, textTracks: [track]};
    assert.equal(currentCaption(video), 'Now');
    video.textTracks.push({...track});
    assert.equal(currentCaption(video), null);
    video.textTracks = [{...track, mode: 'hidden'}];
    assert.equal(currentCaption(video), null);
});

test('fresh/default captions and same-item metadata rebind select preferred managed exclusively', () => {
    const api = captionRuntime(), { video, embedded, managed } = captionMedia();
    api.synchronizeCaptionSelection(video);
    assert.equal(embedded.mode, 'disabled'); assert.equal(managed.mode, 'showing');
    assert.equal(api.readCaptionTrackChoices(video).filter(choice => choice.selected).length, 1);
    // Browser metadata can activate defaults again when the mounted media is rebound.
    video.dataset.playbackRequestVersion = '2'; video._tuvimaVideoBinding.request = 2; embedded.mode = 'showing';
    api.synchronizeCaptionSelection(video);
    assert.equal(embedded.mode, 'disabled'); assert.equal(managed.mode, 'showing');
    video.dataset.playbackAssetId = 'asset-b'; video._tuvimaVideoBinding.asset = 'asset-b'; embedded.mode = 'showing';
    api.synchronizeCaptionSelection(video);
    assert.equal(embedded.mode, 'disabled'); assert.equal(managed.mode, 'showing');
});

test('explicit caption Off or embedded choice survives metadata/reopen and stale selection is rejected', () => {
    const api = captionRuntime(), { video, embedded, managed } = captionMedia();
    api.synchronizeCaptionSelection(video);
    assert.equal(api.selectCaptionTrack(video, null, 'asset-a', 1, 'profile-a'), true);
    embedded.mode = 'showing'; managed.mode = 'showing'; api.synchronizeCaptionSelection(video);
    assert.equal(embedded.mode, 'disabled'); assert.equal(managed.mode, 'disabled');
    video.dataset.playbackRequestVersion = '2'; video._tuvimaVideoBinding.request = 2;
    embedded.mode = 'showing'; api.synchronizeCaptionSelection(video); assert.equal(embedded.mode, 'disabled');
    assert.equal(api.selectCaptionTrack(video, 'manifest:0', 'asset-a', 2, 'profile-a'), true);
    managed.mode = 'showing'; api.synchronizeCaptionSelection(video);
    assert.equal(embedded.mode, 'showing'); assert.equal(managed.mode, 'disabled');
    assert.equal(api.selectCaptionTrack(video, 'managed:preferred', 'asset-a', 1, 'profile-a'), false);
    assert.equal(api.selectCaptionTrack(video, 'managed:preferred', 'asset-a', 2, 'profile-b'), false);
    assert.equal(embedded.mode, 'showing'); assert.equal(managed.mode, 'disabled');
});

test('end-card clock advances only during actual visible, unstalled playback and carries source identity', () => {
    const r = runtime('video-presentation.js'), host = new Surface(), video = media(), calls = [];
    r.api.attach(host, video, { invokeMethodAsync: (...args) => { calls.push(args); return Promise.resolve(); } });
    r.api.bindSource(host, 'profile-a', 'work-a', 'asset-a', 1); r.api.update(host, true);
    r.advance(1); assert.deepEqual(calls[0], ['HandleEndCardTick', 'profile-a', 'work-a', 'asset-a', 1, 1]);
    video.paused = true; r.advance(5); video.paused = false;
    video.emit('waiting'); r.advance(5); video.emit('playing');
    r.document.hidden = true; r.advance(5); r.document.hidden = false; r.document.emit('visibilitychange');
    assert.equal(calls.length, 1);
    r.advance(1); assert.equal(calls.length, 2); assert.equal(calls[1].at(-1), 1);
    r.api.detach(host); assert.equal(r.intervals.size, 0); assert.equal(video.countListeners(), 0); assert.equal(r.document.countListeners(), 0);
});

test('native-ended rejects mismatched and unfinished sources and captures immutable identity for queued callbacks', () => {
    const r = runtime('video-presentation.js'), host = new Surface(), video = media(), calls = [];
    r.api.attach(host, video, { invokeMethodAsync: (...args) => { calls.push(args); return Promise.resolve(); } });
    r.api.bindSource(host, 'profile-a', 'work-a', 'asset-a', 1);
    video.emit('ended'); assert.equal(calls.length, 0);
    video.ended = true; video.dataset.playbackRequestVersion = '2'; video.emit('ended'); assert.equal(calls.length, 0);
    video.dataset.playbackRequestVersion = '1'; video.emit('ended');
    assert.deepEqual(calls[0], ['HandleNativeVideoEnded', 'profile-a', 'work-a', 'asset-a', 1]);
    video.dataset.playbackSource = 'source-b'; video.dataset.playbackAssetId = 'asset-b'; video.dataset.playbackRequestVersion = '2';
    r.api.bindSource(host, 'profile-b', 'work-b', 'asset-b', 2);
    assert.equal(calls[0][3], 'asset-a'); assert.equal(calls[0][4], 1);
    r.api.detach(host);
});

test('phone sheet restores before conditional removal and stale renders or observers cannot resurrect a portal', () => {
    const r = runtime('playback-popover.js'), root = new Surface(), trigger = new Surface(), panel = new Surface();
    r.document.body.append(root); root.append(trigger, panel); panel.id = 'chapters';
    panel.classList.toggle('playback-panel--sheet', true);
    root.querySelector = () => trigger;
    r.api.attach(root, null, { invokeMethodAsync: () => Promise.resolve() });
    r.api.update(root, panel, true);
    assert.equal(panel.parentNode, r.document.body);
    r.api.update(root, null, false, true);
    assert.equal(panel.parentNode, root); assert.equal(trigger.focusCount, 1);
    panel.remove(); // Blazor's conditional removal, after the awaited release.
    for (const callback of r.observers) callback();
    r.api.update(root, panel, true); // An obsolete render cannot reattach a detached element.
    assert.equal(panel.isConnected, false); assert.equal(r.document.body.children.includes(panel), false);
    const replacement = new Surface(); root.append(replacement); replacement.id = 'chapters-next'; replacement.classList.toggle('playback-panel--sheet', true);
    r.api.update(root, replacement, true);
    root.remove(); r.api.detach(root); // Disposal after the marker's owner left also removes the orphan.
    assert.equal(replacement.isConnected, false); assert.equal(replacement.parentNode, null);
    assert.equal(trigger.countListeners(), 0); assert.equal(r.document.countListeners(), 0); assert.equal(r.window.countListeners(), 0);
});

test('audio dock popovers leave seek clear while non-dock anchoring and viewport limits stay intact', () => {
    for (const { dockTop, triggerTop, expectedBottom } of [
        { dockTop: 856, triggerTop: 886, expectedBottom: 848 },
        { dockTop: 200, triggerTop: 230, expectedBottom: 192 },
        { dockTop: null, triggerTop: 886, expectedBottom: 878 }
    ]) {
        const r = runtime('playback-popover.js'), root = new Surface(), trigger = new Surface(), panel = new Surface();
        r.setViewport({ width: 835, height: 1112, offsetLeft: 0, offsetTop: 0 });
        r.document.body.append(root); root.append(trigger, panel); panel.id = 'queue';
        root.querySelector = () => trigger;
        trigger.closest = selector => selector === '.listen-player' && dockTop !== null
            ? { getBoundingClientRect: () => ({ top: dockTop }) } : null;
        trigger.getBoundingClientRect = () => ({ top: triggerTop, right: 820, width: 44, height: 44 });
        panel.getBoundingClientRect = () => ({ width: 400,
            height: Math.min(300, Number.parseFloat(panel.style.maxHeight || '300')) });
        r.api.attach(root, null, { invokeMethodAsync: () => Promise.resolve() });
        r.api.update(root, panel, true);
        const box = panel.getBoundingClientRect();
        assert.equal(Number.parseFloat(panel.style.top) + box.height, expectedBottom);
        assert.equal(Number.parseFloat(panel.style.left), 420, 'horizontal trigger anchoring stays unchanged');
        assert.ok(Number.parseFloat(panel.style.top) >= 12, 'panel remains 12px inside the viewport');
        if (dockTop === 200) assert.equal(Number.parseFloat(panel.style.maxHeight), 180);
        r.api.detach(root);
    }
});

test('video chrome waits three seconds and holds for pause, tool and loading, with complete disposal', () => {
    const r = runtime('playback-chrome.js'), host = new Surface(), video = media(), control = new Surface();
    control.inert = false; host.children.push(control);
    r.api.attach(host, video); assert.equal([...r.timeouts.values()][0].delay, 3000);
    r.idle(); assert.equal(host.classList.contains('playback-chrome-hidden'), true); assert.equal(control.inert, true);
    r.api.setHold(host, 'tool', true); assert.equal(control.inert, false); assert.equal(r.timeouts.size, 0);
    r.api.setHold(host, 'tool', false); assert.equal(r.timeouts.size, 1);
    video.emit('waiting'); assert.equal(r.timeouts.size, 0);
    video.emit('playing'); assert.equal(r.timeouts.size, 1);
    video.paused = true; video.emit('pause'); assert.equal(r.timeouts.size, 0); assert.equal(control.inert, false);
    r.api.detach(host); assert.equal(r.timeouts.size, 0); assert.equal(video.countListeners(), 0); assert.equal(host.countListeners(), 0); assert.equal(r.document.countListeners(), 0);
});

test('advancing media clears a stalled hold, stationary stage hides, controls hover holds, and a touch tap reveals but never hides', () => {
    const r=runtime('playback-chrome.js'),host=new Surface(),video=media();
    let controlsHovered=false;
    host.querySelector=selector=>selector==='[data-chrome-hold]:hover' && controlsHovered ? new Surface() : null;
    r.api.attach(host,video);
    video.emit('stalled'); assert.equal(r.timeouts.size,0);
    video.currentTime=1; video.emit('timeupdate'); assert.equal(r.timeouts.size,1);
    r.idle(); assert.equal(host.classList.contains('playback-chrome-hidden'),true);
    host.emit('pointermove'); assert.equal(host.classList.contains('playback-chrome-hidden'),false);
    controlsHovered=true; host.emit('pointermove'); assert.equal(r.timeouts.size,0);
    controlsHovered=false; host.emit('pointermove');
    // Unified player v2 D25: a touch tap shows the controls and restarts the three second timer; a tap never hides them.
    const target={closest:()=>null}; r.idle(); assert.equal(host.classList.contains('playback-chrome-hidden'),true);
    host.emit('pointerdown',{pointerType:'touch',target});
    assert.equal(host.classList.contains('playback-chrome-hidden'),false); assert.equal(r.timeouts.size,1);
    host.emit('pointerdown',{pointerType:'touch',target});
    assert.equal(host.classList.contains('playback-chrome-hidden'),false);
    r.api.detach(host);
});

test('controls do not auto-hide while a panel is open or a control has focus, and fade three seconds after both end (D25)', () => {
    const r=runtime('playback-chrome.js'),host=new Surface(),video=media();
    let focused=false;
    host.querySelector=selector=>selector==='[data-playback-chrome] :focus-visible' && focused ? new Surface() : null;
    r.api.attach(host,video);
    r.api.setHold(host,'tool',true); assert.equal(r.timeouts.size,0); assert.equal(host.classList.contains('playback-chrome-hidden'),false);
    r.api.setHold(host,'tool',false); assert.equal(r.timeouts.size,1); assert.equal([...r.timeouts.values()][0].delay,3000);
    focused=true; host.emit('pointermove'); assert.equal(r.timeouts.size,0);
    focused=false; host.emit('pointermove'); assert.equal(r.timeouts.size,1);
    r.idle(); assert.equal(host.classList.contains('playback-chrome-hidden'),true);
    r.api.detach(host);
});

test('shared chrome insets active cues on hide and restores authored settings on exit or detach', () => {
    const r = runtime('playback-chrome.js'), host = new Surface(), video = media();
    const rail = new Surface(); rail.getBoundingClientRect = () => ({ top: 580, width: 280, height: 10 });
    host.querySelector = selector => selector === '[data-playback-seek-rail]' ? rail : null;
    const track = new Surface(), first = { line: 'auto', snapToLines: true, lineAlign: 'start' };
    track.mode = 'showing'; track.activeCues = [first]; video.textTracks = [track];
    r.api.attach(host,video);
    assert.equal(first.snapToLines,false); assert.equal(first.lineAlign,'end'); assert.equal(first.line,84);
    const next = { line: -1, snapToLines: true, lineAlign: 'center' };
    track.activeCues = [next]; track.emit('cuechange');
    assert.equal(next.snapToLines,false);
    r.idle(); assert.equal(first.line,'auto');
    // Once the rail disappears the active cue uses the picture's 6.5% inset and the 12px margin.
    assert.equal(next.line,87.5); assert.equal(next.lineAlign,'end'); assert.equal(next.snapToLines,false);
    r.api.reveal(host); assert.equal(next.snapToLines,false);
    r.api.detach(host); assert.equal(next.line,-1); assert.equal(next.lineAlign,'center'); assert.equal(next.snapToLines,true); assert.equal(track.countListeners(),0);
});

test('letterboxed cues use the native video viewport and update while chrome is already visible', () => {
    const r = runtime('playback-chrome.js'), host = new Surface(), video = media();
    video.videoWidth = 1920; video.videoHeight = 1080;
    video.getBoundingClientRect = () => ({ top: 0, left: 0, width: 1000, height: 1000 });
    const rail = new Surface(); rail.getBoundingClientRect = () => ({ top: 700, width: 280, height: 10 });
    host.querySelector = selector => selector === '[data-playback-seek-rail]' ? rail : null;
    const track = new Surface(), cue = { line: 'auto', snapToLines: true, lineAlign: 'start' };
    track.mode = 'showing'; track.activeCues = []; video.textTracks = [track];
    r.api.attach(host, video);
    track.activeCues = [cue]; track.emit('cuechange');
    assert.ok(Math.abs(cue.line - (700 - 12) / 1000 * 100) < .01);
    r.idle();
    assert.ok(Math.abs(cue.line - (781.25 - 562.5 * .065 - 12) / 1000 * 100) < .01);
    r.api.detach(host); assert.equal(cue.line, 'auto'); assert.equal(cue.snapToLines, true);
});

test('native PiP callbacks follow the current binding and detach all listeners', () => {
    const r = runtime('video-presentation.js'), host = new Surface(), video = media(), calls = [];
    r.api.attach(host, video, { invokeMethodAsync: (...args) => { calls.push(args); return Promise.resolve(); } });
    r.api.bindSource(host, 'profile-a', 'work-a', 'asset-a', 1, 'source-a');
    video.emit('enterpictureinpicture'); video.emit('leavepictureinpicture');
    const pip = calls.filter(call => call[0] === 'HandlePictureInPictureChanged');
    assert.deepEqual(pip.map(call => call.at(-1)), [true, false]);
    video.dataset.playbackRequestVersion = '2'; video.emit('leavepictureinpicture');
    assert.equal(calls.filter(call => call[0] === 'HandlePictureInPictureChanged').length, 2);
    r.api.detach(host); assert.equal(video.countListeners(), 0);
});

test('browsers without native lineAlign reserve the native cue line box and preserve the authored cue', () => {
    const r = runtime('playback-chrome.js'), host = new Surface(), video = media();
    const rail = new Surface(); rail.getBoundingClientRect = () => ({ top: 550, width: 280, height: 10 });
    host.querySelector = selector => selector === '[data-playback-seek-rail]' ? rail : null;
    const track = new Surface(), cue = { line: 'auto', snapToLines: true };
    track.mode = 'showing'; track.activeCues = [cue]; video.textTracks = [track];
    r.api.attach(host, video);
    assert.equal(cue.snapToLines, false); assert.ok(Math.abs(cue.line - 57.3) < .01);
    assert.equal(cue.lineAlign, undefined);
    r.api.detach(host); assert.equal(cue.line, 'auto');
});

test('late multiline phone cues reserve each native line and the measured viewer header is refreshed', () => {
    const r = runtime('playback-chrome.js'), host = new Surface(), video = media();
    const values = new Map(); host.style.setProperty = (key, value) => values.set(key, value);
    let headerHeight = 111;
    const header = new Surface(); header.getBoundingClientRect = () => ({ height: headerHeight });
    const rail = new Surface(); rail.getBoundingClientRect = () => ({ top: 654, width: 280, height: 10 });
    host.querySelector = selector => selector === '[data-playback-seek-rail]' ? rail
        : selector === '[data-playback-chrome-header]' ? header : null;
    video.videoWidth = 1920; video.videoHeight = 1080;
    video.getBoundingClientRect = () => ({ top: 0, left: 0, width: 390, height: 844 });
    const track = new Surface(), cue = { line: 'auto', snapToLines: true, text: 'First line\nSecond line' };
    track.mode = 'showing'; track.activeCues = []; video.textTracks = [track];
    r.api.attach(host, video);
    assert.equal(values.get('--playback-chrome-header-height'), '111px');
    track.activeCues = [cue]; video.emit('timeupdate');
    assert.ok(Math.abs(cue.line - ((844 + 390 * 9 / 16) / 2 - 12 - 2 * 844 * .05 * 1.3) / 844 * 100) < .01);
    headerHeight = 126; r.observers.forEach(callback => callback());
    assert.equal(values.get('--playback-chrome-header-height'), '126px');
    r.api.detach(host); assert.equal(cue.line, 'auto'); assert.equal(cue.snapToLines, true);
});
