// Run from the repository root after the Web tests. See README.md for local setup.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright-core';

const fixtures = path.resolve(process.env.TUVIMA_SERIES_FIXTURES || '.tmp/series-browser');
const web = path.resolve('src/MediaEngine.Web');
const root = path.join(web, 'wwwroot');
const bundle = 'MediaEngine.Web.styles.css';
const scoped = path.join(web, 'obj/Debug/net10.0/scopedcss/bundle', bundle);
const styles = ['native-utilities.css', 'native-structure.css', 'native-fields.css', 'tuvima.tokens.css', 'app.css', bundle];
const sizes = {
    phone: [[320, 568], [375, 667], [390, 844], [430, 932], [720, 390]],
    tablet: [[768, 1024], [839, 720], [840, 720], [841, 720], [900, 650]],
    desktop: [[1024, 768], [1280, 544], [1280, 720], [1366, 650], [1440, 900], [1536, 864],
        [1920, 720], [1920, 1080], [2560, 1440], [3440, 1440]],
};

// Intercept every request. Only the styles, fonts and synthetic portrait artwork are needed.
async function serveFixture(route) {
    const { origin, pathname } = new URL(route.request().url());
    if (origin !== 'http://series.test') return route.abort();
    if (pathname === '/') {
        const links = styles.map(file => `<link rel="stylesheet" href="/${file}">`).join('');
        return route.fulfill({ contentType: 'text/html', body:
            `<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1">${links}<body></body>` });
    }
    if (pathname.startsWith('/engine-image/stream/artwork/')) {
        return route.fulfill({ contentType: 'image/svg+xml', body:
            '<svg xmlns="http://www.w3.org/2000/svg" width="400" height="600"><rect width="400" height="600" fill="#155c63"/></svg>' });
    }
    if (pathname === '/' + bundle) return route.fulfill({ path: scoped });
    const file = path.resolve(root, '.' + pathname);
    if (file.startsWith(root + path.sep) && /\.(css|woff2?|ttf)$/.test(file)) return route.fulfill({ path: file });
    return route.abort();
}

async function measure() {
    const dialog = document.querySelector('dialog');
    const title = dialog.querySelector('.tl-detail-hero h1');
    const artwork = dialog.querySelector('.group-hero-covers');
    const images = [...artwork.querySelectorAll('img')];
    await Promise.all(images.map(img => img.decode()));
    await document.fonts.ready;
    const scroller = dialog.querySelector('.tl-details-overlay__scroller');
    const panel = scroller.getBoundingClientRect();
    const range = document.createRange();
    range.selectNodeContents(title);
    const text = range.getBoundingClientRect();
    const path = dialog.querySelector('.tl-detail-hero__path').getBoundingClientRect();
    const covers = [...images, artwork.querySelector('.group-hero-covers__more')].map(el => el.getBoundingClientRect());
    const count = dialog.querySelector('.tl-series-detail__missing .tl-detail-owned-line');
    const toggle = dialog.querySelector('.tl-series-detail__missing button');
    const row = count.getBoundingClientRect();
    const button = toggle.getBoundingClientRect();
    const stacked = innerWidth < 840;
    const gap = stacked
        ? Math.min(path.top, text.top) - Math.max(...covers.map(box => box.bottom))
        : Math.min(...covers.map(box => box.left)) - Math.max(path.right, text.right);
    const hero = title.closest('.tl-detail-hero').getBoundingClientRect();
    return {
        gap, count: images.length,
        aligned: row.height <= 26 && row.right <= button.left && Math.abs((row.top + row.bottom - button.top - button.bottom) / 2) < 2
            && getComputedStyle(count).fontSize === getComputedStyle(toggle).fontSize
            && getComputedStyle(count).fontFamily === getComputedStyle(toggle).fontFamily,
        focalHeight: covers[0].height,
        minimumHeight: stacked ? Math.min(innerWidth * .52, innerHeight * .26, 210)
            : Math.min(innerWidth * .27, innerHeight * .55, 620),
        visible: title.innerText.trim().length > 0 && [text, path, ...covers].every(box =>
            box.width > 0 && box.height > 0 && box.left >= panel.left - 1 && box.right <= panel.right + 1 &&
            box.top >= hero.top - 1 && box.bottom <= hero.bottom + 1),
        overflow: scroller.scrollWidth - scroller.clientWidth,
    };
}

const channel = process.env.SERIES_BROWSER || (process.platform === 'win32' ? 'msedge' : 'chrome');
const browser = await chromium.launch({ channel, headless: true });
let checked = 0;
try {
    for (const [form, viewports] of Object.entries(sizes)) {
        const phone = form === 'phone';
        const page = await browser.newPage({ isMobile: phone, hasTouch: form !== 'desktop',
            deviceScaleFactor: phone ? 3 : 1, reducedMotion: 'reduce' });
        await page.route('**/*', serveFixture);
        await page.goto('http://series.test/');
        assert.equal(await page.evaluate(() => document.styleSheets.length), styles.length, 'Missing Dashboard CSS');
        for (const key of ['percy', 'expanse', 'long']) {
            const markup = readFileSync(path.join(fixtures, `${key}-${form}.html`), 'utf8');
            await page.evaluate(({ form, markup }) => {
                document.documentElement.dataset.formFactor = form;
                document.body.innerHTML = markup;
                document.querySelector('dialog').show();
            }, { form, markup });
            for (const [width, height] of viewports) {
                await page.setViewportSize({ width, height });
                const result = await page.evaluate(measure);
                const label = `${key}-${form}-${width}x${height}`;
                const pass = result.visible && result.aligned && result.focalHeight >= result.minimumHeight && result.count === 7 && result.gap > 0 && result.overflow <= 1;
                if (!pass || process.env.SERIES_SCREENSHOTS === '1') {
                    await page.screenshot({ path: path.join(fixtures, label + '.png'), scale: 'css' });
                }
                assert.ok(pass, `${label} failed: ${JSON.stringify(result)}`);
                checked++;
            }
        }
        await page.close();
    }
    console.log(`Passed ${checked} Series title and cover layout checks in ${channel}.`);
} finally {
    await browser.close();
}
