import test from 'node:test';
import assert from 'node:assert/strict';
import { embeddedTitle, sampleWash } from '../src/MediaEngine.Web/wwwroot/js/hero-wash.js';

const area = (n, ...rgb) => Array(n).fill([...rgb, 255]).flat();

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
