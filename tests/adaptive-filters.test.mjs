import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

function row(widths, available) {
    class Box {
        constructor(width) {
            this.clientWidth = width;
            this.attributes = new Set();
        }
        getBoundingClientRect() { return { width: this.clientWidth }; }
        hasAttribute(key) { return this.attributes.has(key); }
        setAttribute(key) { this.attributes.add(key); }
        removeAttribute(key) { this.attributes.delete(key); }
        toggleAttribute(key, show) { if (show) this.setAttribute(key); else this.removeAttribute(key); }
        matches() { return false; }
        contains(active) { return active === this; }
    }

    let Filters;
    const document = { activeElement: null };
    runInNewContext(readFileSync(new URL('../src/MediaEngine.Web/wwwroot/js/adaptive-filters.js', import.meta.url), 'utf8'), {
        HTMLElement: Box, document, getComputedStyle: () => ({ columnGap: '8px' }),
        customElements: { define(name, ctor) { Filters = ctor; } }
    });
    const filters = new Filters(available);
    const controls = widths.map(width => new Box(width));
    const more = new Box(110);
    const button = new Box(110);
    more.querySelector = () => button;
    filters.querySelector = () => more;
    filters.children = [...controls, more];
    return { filters, controls, document, hidden: () => controls.filter(c => c.hasAttribute('data-overflow')).length };
}

test('an exact fit needs no overflow button and a narrower row reserves the full trigger width', () => {
    const { filters, hidden } = row([100, 100, 100], 316);
    filters.layout();
    assert.equal(filters.hasAttribute('data-more'), false);
    assert.equal(hidden(), 0);
    filters.clientWidth = 315;
    filters.layout();
    assert.equal(filters.hasAttribute('data-more'), true);
    assert.equal(hidden(), 2);
    filters.clientWidth = 100;
    filters.layout();
    assert.equal(hidden(), 3);
});

test('a longer translation keeps the focused selector available and widening removes overflow', () => {
    const { filters, controls, document, hidden } = row([100, 100, 100], 350);
    filters.layout();
    document.activeElement = controls[2];
    controls[1].clientWidth = 210;
    filters.layout();
    assert.equal(hidden(), 2);
    assert.equal(filters.hasAttribute('data-expanded'), true);
    filters.clientWidth = 500;
    filters.layout();
    assert.equal(hidden(), 0);
    assert.equal(filters.hasAttribute('data-expanded'), false);
    assert.equal(filters.hasAttribute('data-more'), false);
});
