// Run against the standalone fixture. Keep the paired Social window closed for this local-only check.
const { chromium } = require('playwright-core');
const assert = require('node:assert/strict');

async function check(browser, width, height) {
  const page = await browser.newPage({ viewport: { width, height } });
  page.setDefaultTimeout(5000);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => {
    if (new URL(request.url()).origin !== 'http://127.0.0.1:5197') errors.push('Contact before consent');
  });
  async function inspect(name) {
    const fits = await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth &&
      (!document.querySelector('dialog').open || document.querySelector('dialog').scrollWidth <= document.querySelector('dialog').clientWidth));
    assert.ok(fits, name);
    if (process.env.CAPTURE_DIR)
      await page.screenshot({ path: process.env.CAPTURE_DIR + '/' + width + '-' + name + '.png' });
  }
  await page.goto('http://127.0.0.1:5197/');
  await page.locator('#collection button').first().waitFor();
  await inspect('library');
  for (const [index, label, finish] of [[0, 'book', 'Finished Reading'], [2, 'film', 'Finished Watching']]) {
    await page.locator('#collection button').nth(index).press('Enter');
    await page.locator('#add').waitFor();
    await inspect(label);
    await page.locator('#play').press('Enter');
    await inspect(label + '-session');
    await page.locator('#play').press('Enter');
    assert.equal(await page.locator('h1').innerText(), finish);
    await inspect(label + '-finished');
    await page.locator('#add').press('Enter');
    await page.locator('dialog').waitFor();
    assert.equal(await page.locator(':focus').getAttribute('id'), 'cancel');
    await inspect(label + '-consent');
    await page.keyboard.press('Escape');
    assert.equal(await page.locator(':focus').getAttribute('id'), 'add');
    await page.locator('#back').press('Enter');
  }
  assert.deepEqual(errors, []);
  await page.close();
  console.log(width + ' × ' + height + ' passed');
}

// Hold an authorized adult lookup until a different viewer has taken over.
async function switchDuringLookup(browser) {
  const page = await browser.newPage();
  page.setDefaultTimeout(5000);
  await page.goto('http://127.0.0.1:5197/');
  const ready = Promise.withResolvers();
  const release = Promise.withResolvers();
  await page.route('**/action', async route => {
    if (route.request().postDataJSON().action !== 'open') return route.continue();
    const response = await route.fetch();
    ready.resolve();
    await release.promise;
    await route.fulfill({ response });
  });
  try {
    await page.locator('#collection button').first().click();
    await ready.promise;
    await page.selectOption('#profile', 'Child');
    await page.getByText('Ebook · French · 354 pages').waitFor();
    const delivered = page.waitForResponse(response => response.request().postDataJSON()?.action === 'open');
    release.resolve();
    await (await delivered).finished();
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.equal(await page.locator('article').isVisible(), false);
    assert.equal(await page.locator('#collection button').count(), 1);
  } finally {
    release.resolve();
    await page.selectOption('#profile', 'Adult');
    await page.getByText('Hardback · English · 320 pages').first().waitFor();
    await page.close();
  }
}

(async () => {
  const browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge',
    args: ['--disable-gpu', '--renderer-process-limit=2'] });
  try {
    await check(browser, 1920, 1080);
    await check(browser, 390, 844);
    await switchDuringLookup(browser);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
