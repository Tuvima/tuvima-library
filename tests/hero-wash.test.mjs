import test from 'node:test';
import assert from 'node:assert/strict';
import { embeddedTitle, sampleWash, titleLettering, titleVisible } from '../src/MediaEngine.Web/wwwroot/js/hero-wash.js';

test('only suppress a duplicate when the whole server region survives top-center cover cropping', () => {
    const hero = { naturalWidth: 1920, naturalHeight: 1080, clientWidth: 1280, clientHeight: 720 };
    const box = { x: .08, y: .7, width: .2, height: .18 };
    assert.ok(titleVisible(box, hero));
    assert.ok(!titleVisible(box, {...hero, clientHeight: 480}));
    const phone = {...hero, clientWidth: 390, clientHeight: 700};
    assert.ok(!titleVisible(box, phone));
    assert.ok(titleVisible({...box, x: .4}, phone));
    assert.ok(!titleVisible(box, {...hero, clientWidth: 0}));
});

const area = (n, ...rgb) => Array(n).fill([...rgb, 255]).flat();

function letteringSample({ dark = false, tilt = 0, bars = false, height = 30, letters = 7 } = {}) {
    const pixels = new Uint8ClampedArray(480 * 270 * 4).fill(dark ? 230 : 35);
    for (let i = 0; i < letters; i++) {
        const left = 80 + i * 22;
        const top = 70 + Math.round(tilt * i * 22);
        for (let y = 0; y < height; y++) for (let x = 0; x < 16; x++) {
            if (!bars && x >= 4 && x < 12 && Math.abs(y - height/2) > 2) continue;
            const offset = ((top+y)*480+left+x)*4;
            pixels.fill(dark ? 35 : 230, offset, offset+3);
        }
    }
    return pixels;
}

test('alternate title lettering is located without a matching logo template', () => {
    for (const options of [{}, {dark: true}, {tilt: .15}, {tilt: -.15}]) {
        const box = titleLettering(letteringSample(options));
        assert.equal(box.x, 80/480);
        assert.equal(box.width, 148/480);
        assert.equal(box.height, (options.tilt ? 50 : 30)/270);
    }
});

test('an emblem, tiny captions and repeated solid stripes do not replace a title', () => {
    for (const options of [{letters: 1}, {height: 8}, {bars: true}]) {
        assert.equal(titleLettering(letteringSample(options)), null);
    }
});

test('an even-width title with transparent margins is located for either ink polarity', () => {
    const w = 124, h = 60;
    const alpha = new Uint8Array(52 * 28);
    const pixels = new Uint8Array(w * h);
    for (let y = 0; y < 24; y++) for (let x = 0; x < 48; x++) {
        if (x % 9 < 3 || y === 11 || (x + y) % 13 < 4) {
            alpha[(y + 2) * 52 + x + 2] = 255;
            pixels[(y + 10) * w + x + 35] = 190;
        }
    }
    for (const scene of [pixels, pixels.map(v => 255 - v)]) {
        const match = embeddedTitle(scene, w, h, alpha, 52, 28);
        assert.ok(match.score >= .475);
        assert.equal(match.x, 35 / w);
        assert.equal(match.width, 48 / w);
    }
    assert.equal(embeddedTitle(new Uint8Array(w * h), w, h, alpha, 52, 28), null);
    assert.equal(embeddedTitle(pixels, w, h, new Uint8Array(52 * 28), 52, 28), null);
});

test('a small red accent cannot tint a neutral landscape', () => {
    assert.deepEqual(sampleWash([...area(92, 65, 65, 65), ...area(8, 191, 12, 12)]), [65, 65, 65]);
});

test('black margins do not erase the dominant cool subject', () => {
    const [r, g, b] = sampleWash([...area(24, 0, 0, 0), ...area(76, 20, 85, 104)]);
    assert.ok(b > g && g > r && g > 40);
});

test('dominant red stays warm and bright art stays dark enough for copy', () => {
    const [r, g, b] = sampleWash(area(100, 240, 32, 32));
    assert.ok(r > g && g === b && r < 170);
    assert.deepEqual(sampleWash(area(100, 255, 255, 255)), [72, 72, 72]);
    assert.equal(sampleWash([255, 0, 0, 0]), null);
});
