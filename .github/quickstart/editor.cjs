// Quick start step 4, scripted: open the editor, check what the README says the
// reader will see, fire three times, and save screenshots for the README.
//
// Run from the repository root after `npm --prefix src/Shoebox.Spa ci`, with the
// API on 5168 and the dev server on 4200. Playwright comes from the editor's own
// devDependencies, so its version is the one package-lock.json pins.
'use strict';

const path = require('path');
const fs = require('fs');
const { createRequire } = require('module');

const spaRequire = createRequire(path.resolve('src/Shoebox.Spa/package.json'));
const { chromium } = spaRequire('playwright');

const BASE = process.env.EDITOR_URL || 'http://localhost:4200';
const OUT = process.env.SCREENSHOT_DIR || 'quickstart-screenshots';
const TIMEOUT = 60_000;

function fail(step, message) {
  console.error(`README quick start, ${step}: ${message}`);
  process.exit(1);
}

(async () => {
  fs.mkdirSync(OUT, { recursive: true });
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 } });
  page.setDefaultTimeout(TIMEOUT);

  // The check must never reach Immersive Fusion production. Block any request to
  // a deepcube.ai host and fail the run if the page tries one.
  const production = [];
  await page.route(/^https?:\/\/([^/]+\.)?deepcube\.ai(:\d+)?(\/|$)/, route => {
    production.push(route.request().url());
    return route.abort();
  });

  try {
    await page.goto(BASE, { waitUntil: 'domcontentloaded' });

    // "The example Fails one run in five is already loaded."
    const chip = page.getByRole('button', { name: 'Fails one run in five', exact: true });
    try {
      await chip.waitFor({ state: 'visible' });
    } catch {
      fail('step 4', 'the example "Fails one run in five" is not on the page');
    }
    if ((await chip.getAttribute('aria-pressed')) !== 'true') {
      fail('step 4', 'the example "Fails one run in five" is not the one loaded');
    }

    // The rendered diagram is Mermaid's SVG inside the viewer pane. Wait for it,
    // rather than a fixed sleep, so the screenshot shows the drawn system.
    try {
      await page.locator('div.render svg').first().waitFor({ state: 'visible' });
    } catch {
      fail('step 4', 'the diagram never rendered');
    }

    // "Next to the play button you will see No OTLP endpoint configured."
    try {
      await page.getByText('No OTLP endpoint configured.').waitFor({ state: 'visible' });
    } catch {
      fail('step 4', '"No OTLP endpoint configured." is not shown next to the play button');
    }

    // The page mints a shoebox on load and writes it into the address. Wait for it,
    // so every run below lands in the same shoebox.
    await page.waitForURL(/[?&]shoeboxId=[0-9a-f]+/);

    await page.screenshot({ path: path.join(OUT, '01-example-loaded.png') });

    // "Press the play button three times. Runs 1 and 2 show failed 0; run 3 shows failed 1."
    const play = page.locator('section.panel.controls button[aria-label="Fire one request"]');
    const result = page.locator('section.panel.result');
    const expected = { 1: '0', 2: '0', 3: '1' };

    for (const run of [1, 2, 3]) {
      await play.click();
      try {
        await result.getByRole('heading', { name: `Run ${run}`, exact: true }).waitFor({ state: 'visible' });
      } catch {
        fail('step 4', `no Run ${run} panel appeared after pressing the play button`);
      }
      const failed = (await result.locator('li', { hasText: 'failed' }).locator('strong').innerText()).trim();
      const spans = (await result.locator('li', { hasText: 'spans' }).locator('strong').innerText()).trim();
      const trace = (await result.locator('li', { hasText: 'trace' }).locator('code').innerText()).trim();
      console.log(`Run ${run}: spans ${spans}, failed ${failed}, trace ${trace}`);
      if (failed !== expected[run]) {
        fail('step 4', `run ${run} shows failed ${failed}, the README says ${expected[run]}`);
      }
      if (!/^[0-9a-f]{32}$/.test(trace)) {
        fail('step 4', `run ${run} shows no trace id (got "${trace}")`);
      }
    }

    await page.screenshot({ path: path.join(OUT, '02-after-fire.png') });

    if (production.length) {
      fail('step 4', `the editor requested a deepcube.ai host: ${production.join(', ')}`);
    }
    console.log('README quick start, step 4: OK');
  } finally {
    await browser.close();
  }
})().catch(err => {
  console.error(`README quick start, step 4: ${err && err.stack ? err.stack : err}`);
  process.exit(1);
});
