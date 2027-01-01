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

(async () => {
  const browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL || 'msedge',
    args: ['--disable-gpu', '--renderer-process-limit=2'] });
  try {
    await check(browser, 1920, 1080);
    await check(browser, 390, 844);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
