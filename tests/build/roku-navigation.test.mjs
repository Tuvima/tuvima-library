import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

// Structure check for the Roku remote rules and per-device settings (spec tv-speed-and-remote-navigation, WP2 and WP4). A Roku cannot
// run in CI, so this reads the BrightScript and XML and asserts what goes wrong silently on a device: a Back that leaves the app, a
// load that steals focus, a setting that is not stored, a function the scene calls that does not exist.

const roku = fileURLToPath(new URL('../../clients/roku/', import.meta.url));
const read = (path) => readFileSync(join(roku, path), 'utf8');
const nav = read('components/NavLogic.brs');
const scene = read('components/MainScene.brs');
const sceneXml = read('components/MainScene.xml');
const main = read('source/main.brs');

const body = (source, name) => {
    const match = new RegExp(`^\\s*(?:sub|function)\\s+${name}\\s*\\([\\s\\S]*?^\\s*end (?:sub|function)`, 'im').exec(source);
    assert.ok(match, `${name} is missing`);
    return match[0];
};
const defined = (source) => new Set([...source.matchAll(/^\s*(?:sub|function)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(/gim)].map((match) => match[1].toLowerCase()));

test('the navigation logic is in the package, included by the scene, and has no screen, scene state or network', () => {
    assert.match(sceneXml, /pkg:\/components\/NavLogic\.brs/);
    const code = nav.split(/\r?\n/).filter((line) => !line.trim().startsWith("'")).join('\n');
    for (const forbidden of [/\bm\./, /\bm\[/, /findNode/i, /roSGNode/i, /roUrlTransfer/i, /roRegistry/i, /roDeviceInfo/i, /setFocus/i, /\.visible\b/, /observeField/i]) {
        assert.doesNotMatch(code, forbidden, `NavLogic.brs must not use ${forbidden}`);
    }
});

test('BrightScript blocks are balanced in NavLogic and main, and every sub or function in the scene is closed', () => {
    // MainScene.brs has older one-line `for each ...: ...: end for` forms, so only its subs and functions are counted.
    const code = scene.split(/\r?\n/).filter((line) => !line.trim().startsWith("'")).join('\n');
    assert.equal((code.match(/^\s*(?:sub|function)\s/gim) ?? []).length, (code.match(/\bend\s+(?:sub|function)\b/gi) ?? []).length, 'MainScene.brs has an unclosed sub or function');
    for (const [name, source] of [['NavLogic', nav], ['main', main]]) {
        const stack = [];
        source.split(/\r?\n/).forEach((raw, index) => {
            const line = raw.replace(/"[^"]*"/g, '""').split("'")[0].trim().toLowerCase();
            const close = (kind) => assert.equal(stack.pop(), kind, `${name}.brs:${index + 1}: unexpected end ${kind}`);
            if (/^(sub|function)\s/.test(line)) stack.push('func');
            else if (/^end (sub|function)$/.test(line)) close('func');
            else if (/^if\b/.test(line) && (/\bthen$/.test(line) || !/\bthen\b/.test(line))) stack.push('if');
            else if (/^end if$/.test(line)) close('if');
            else if (/^for\b/.test(line)) stack.push('for');
            else if (/^end for$/.test(line)) close('for');
            else if (/^while\b/.test(line)) stack.push('while');
            else if (/^end while$/.test(line)) close('while');
        });
        assert.deepEqual(stack, [], `${name}.brs has an unclosed block`);
    }
});

test('every nav function the scene calls is defined, and the scene observers have handlers', () => {
    const navNames = defined(nav);
    for (const match of scene.matchAll(/\b(nav[A-Z][A-Za-z0-9]*)\(/g)) {
        assert.ok(navNames.has(match[1].toLowerCase()), `the scene calls ${match[1]}, which NavLogic.brs does not define`);
    }
    const handlers = new Set([...defined(scene), ...navNames]);
    for (const match of scene.matchAll(/observeField\("[^"]+",\s*"([^"]+)"\)/g)) {
        assert.ok(handlers.has(match[1].toLowerCase()), `observer handler ${match[1]} is not defined`);
    }
    assert.match(sceneXml, /\bonChange="onLaunchContent"/);
});

test('Back: one level up, and only Home (or the address screen) asks to leave', () => {
    const fn = body(nav, 'navBackAction');
    const answers = [...fn.matchAll(/return "([a-z-]+)"/g)].map((match) => match[1]);
    assert.deepEqual([...new Set(answers)].sort(), ['exit-confirm', 'home', 'pairing-to-server', 'show-library', 'show-search', 'universe-series']);
    // The last line is the only way to leave, so every other screen must have returned before it.
    assert.match(fn, /return "exit-confirm"\s*\r?\nend function/);
    assert.equal(answers.filter((answer) => answer === 'exit-confirm').length, 1, 'exit-confirm must have exactly one return');
    assert.match(fn, /if ctx\.screen = "pairing" then return "pairing-to-server"/);
    assert.match(fn, /if ctx\.screen = "settings" or ctx\.screen = "profiles" then return "show-library"/);
    assert.match(fn, /if ctx\.view = "search" then return "show-search"/);
    assert.match(fn, /if ctx\.view = "lane" or ctx\.view = "collection" or ctx\.view = "universe" then return "home"/);
    assert.match(fn, /if ctx\.fromUniverse = true then return "universe-series"/);

    // Every answer is handled by the scene, and the confirmation dialog is the fall-through.
    const goBack = body(scene, 'goBack');
    for (const action of ['pairing-to-server', 'show-library', 'show-search', 'home', 'universe-series']) {
        assert.ok(goBack.includes(`action = "${action}"`), `goBack does not handle ${action}`);
    }
    assert.match(goBack, /else\s*\r?\n\s*showExitDialog\(\)/);
});

test('Back is routed through goBack for every screen outside a playing video, and leaving the app needs the dialog', () => {
    const keys = body(scene, 'onKeyEvent');
    assert.match(keys, /if key = "back" and not m\.video\.visible\s*\r?\n\s*goBack\(\)\s*\r?\n\s*return true/);
    const exit = body(scene, 'onExitButton');
    assert.match(exit, /if index = 1 then m\.top\.exitRequested = true/);
    assert.match(body(scene, 'showExitDialog'), /dialog\.buttons = navExitButtons\(\)/);
    assert.match(nav, /return \["Stay", "Exit"\]/);
    assert.match(sceneXml, /<field id="exitRequested" type="boolean"/);
    assert.match(main, /observeField\("exitRequested", port\)/);
    assert.match(main, /getField\(\) = "exitRequested"/);
    // Nothing else in the scene closes the app.
    assert.doesNotMatch(scene, /\bexitChannel\b|screen\.close\(\)/i);
});

test('focus: a finished load never moves focus on its own screen and each list returns to its remembered spot', () => {
    const show = body(scene, 'showLibrary');
    assert.match(show, /keepFocus = m\.libraryGroup\.visible and m\.libraryGroup\.isInFocusChain\(\)/);
    assert.match(show, /if navFocusAfterLoad\(keepFocus\) = "rows" then m\.rows\.setFocus\(true\)/);
    assert.doesNotMatch(show, /^\s*m\.rows\.setFocus\(true\)\s*$/m, 'showLibrary must not take focus unconditionally');
    assert.match(show, /navSavedPosition\(m\.focusMemory, viewKey, counts\)/);
    assert.match(show, /m\.rows\.jumpToRowItem = restore/);
    assert.match(body(nav, 'navFocusAfterLoad'), /if focusOnScreen then return "stay"/);
    assert.match(body(scene, 'onItemFocused'), /m\.focusMemory\[m\.viewKey\] = \[location\[0\], location\[1\]\]/);
    // Every list that replaces another begins a load that can be undone, so Back during a failed load shows the old list again.
    for (const name of ['loadHome', 'loadLane']) assert.match(body(scene, name), /if not beginLoading\(/);
    assert.match(body(scene, 'onApiError'), /endLoading\(\)\s*\r?\n\s*m\.status\.text = error\.description/);
    assert.match(body(scene, 'showUniverseSeries'), /endLoading\(\)\s*\r?\n\s*m\.status\.text = "This Universe has no Series/);
});

test('long rows: Rewind and Fast-forward jump a page and wrap at the ends; a hint shows the place', () => {
    const jump = body(nav, 'navJumpColumn');
    assert.match(jump, /if count <= page then return col/);
    assert.match(jump, /if col >= count - 1 then return 0/);
    assert.match(jump, /if col <= 0 then return count - 1/);
    assert.match(nav, /function navJumpSize\(\) as Integer\s*\r?\n\s*return 10/);
    assert.match(body(nav, 'navRowHint'), /if count <= page then return ""/);
    const keys = body(scene, 'onKeyEvent');
    assert.match(keys, /else if key = "rev" or key = "fwd"\s*\r?\n\s*jumpAlongRow\(key\)/);
    assert.match(sceneXml, /<Label id="rowHint"/);
});

test('Play on a focused tile plays it; Select still opens collections, Universes and photos', () => {
    const keys = body(scene, 'onKeyEvent');
    assert.match(keys, /if key = "play"\s*\r?\n\s*playFocusedTile\(\)/);
    const play = body(scene, 'playFocusedTile');
    assert.match(play, /if not navPlayable\(item\.kind\) then return/);
    assert.match(play, /startItem\(item\)/);
    const select = body(scene, 'onItemSelected');
    assert.match(select, /else\s*\r?\n\s*startItem\(item\)/);
    const playable = body(nav, 'navPlayable');
    for (const kind of ['collection', 'universe', 'universeSeries', 'photo']) assert.ok(playable.includes(`"${kind}"`), `${kind} must not start with Play`);
});

test('PIN: number keys from a keyboard or the mobile app fill the PIN dialog, and nothing else is invented', () => {
    assert.match(body(nav, 'navDigitFromKey'), /Left\(key, 4\) = "lit_"/);
    assert.match(body(nav, 'navPinApply'), /if key = "backspace" and Len\(pin\) > 0/);
    const keys = body(scene, 'onKeyEvent');
    assert.match(keys, /if pinDialogOpen\(\)/);
    assert.match(keys, /m\.pinDialog\.pin = updated/);
    // The one PIN screen is Roku's own PinDialog; there is no custom PIN screen.
    assert.match(scene, /CreateObject\("roSGNode", "PinDialog"\)/);
    assert.doesNotMatch(sceneXml, /pinGroup|pinScreen/i);
});

test('player: Previous and Next stay in the transport row', () => {
    const logic = read('components/PlayerLogic.brs');
    const order = [...body(logic, 'plTransport').matchAll(/key: "([a-z-]+)"/g)].map((match) => match[1]);
    assert.deepEqual(order, ['previous', 'skip-back', 'play-pause', 'skip-forward', 'next']);
});

test('settings: Row density (normal, compact, large) and Reduce animation are stored on the device, animation defaults on for low-end', () => {
    assert.match(sceneXml, /<Button id="settingsButton" text="Settings"/);
    assert.match(sceneXml, /<LabelList id="settingsList"/);
    const rows = body(nav, 'navSettingsRows');
    assert.match(rows, /"Row density: "/);
    assert.match(rows, /"Reduce animation: "/);
    const density = body(nav, 'navDensity');
    for (const name of ['compact', 'large', 'normal']) assert.ok(density.includes(`"${name}"`), `navDensity has no ${name}`);
    const normal = /name: "normal", tile: \[(\d+), (\d+)\], rowH: (\d+), rows: (\d+)/.exec(density);
    const compact = /name: "compact", tile: \[(\d+), (\d+)\], rowH: (\d+), rows: (\d+)/.exec(density);
    const large = /name: "large", tile: \[(\d+), (\d+)\], rowH: (\d+), rows: (\d+)/.exec(density);
    assert.ok(Number(compact[1]) < Number(normal[1]) && Number(compact[4]) > Number(normal[4]), 'compact is smaller tiles and more rows');
    assert.ok(Number(large[1]) > Number(normal[1]), 'large is bigger tiles');
    // Nothing may run into the detail text at y = 900 (the list starts at y = 220).
    for (const shape of [normal, compact, large]) {
        assert.ok(220 + Number(shape[3]) * Number(shape[4]) <= 900, 'a density must fit above the detail text');
    }
    assert.match(body(nav, 'navNextDensity'), /return "normal"/);
    const settings = body(scene, 'loadSettings');
    assert.match(settings, /m\.registry\.Read\("row_density"\)/);
    assert.match(settings, /m\.registry\.Read\("reduce_animation"\)/);
    assert.match(settings, /CreateObject\("roDeviceInfo"\)/);
    assert.match(settings, /navLowEndDevice\(info\.GetGraphicsPlatform\(\), uiName\)/);
    const chosen = body(scene, 'onSettingSelected');
    assert.match(chosen, /m\.registry\.Write\("row_density", m\.density\)/);
    assert.match(chosen, /m\.registry\.Write\("reduce_animation", navStoredFlag\(m\.reduceAnimation\)\)/);
    assert.match(chosen, /m\.registry\.Flush\(\)/);
    const reduce = body(nav, 'navReduceAnimation');
    assert.match(reduce, /if stored = "on" then return true/);
    assert.match(reduce, /if stored = "off" then return false/);
    assert.match(reduce, /return lowEnd/);
    assert.match(body(scene, 'applyAnimation'), /if m\.reduceAnimation/);
});

test('placeholders: tile shapes stand in while a list loads and stop pulsing when animation is reduced', () => {
    assert.match(sceneXml, /<Group id="skeleton"/);
    assert.match(sceneXml, /<Animation id="skeletonPulse"[\s\S]*fieldToInterp="skeleton\.opacity"/);
    const begin = body(scene, 'beginLoading');
    assert.match(begin, /m\.skeleton\.visible = true/);
    assert.match(begin, /if not m\.reduceAnimation then m\.skeletonPulse\.control = "start"/);
    assert.match(begin, /if m\.api\.state = "RUN" then return false/);
    assert.match(body(scene, 'endLoading'), /m\.skeleton\.visible = false/);
    assert.match(body(scene, 'drawSkeleton'), /navSkeletonTiles\(m\.density\)/);
});
